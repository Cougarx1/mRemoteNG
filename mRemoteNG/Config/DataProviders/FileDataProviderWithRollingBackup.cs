using System.Runtime.Versioning;

using System;
using System.IO;
using System.Text;
using mRemoteNG.App;

namespace mRemoteNG.Config.DataProviders
{
    [SupportedOSPlatform("windows")]
    public class FileDataProviderWithRollingBackup(string filePath) : FileDataProvider(filePath)
    {
        private readonly FileBackupCreator _fileBackupCreator = new FileBackupCreator();

        public override void Save(string content)
        {
            _fileBackupCreator.CreateBackupFile(FilePath);
            // Complete a replacement file beside the destination first, so a
            // failed write cannot truncate the previous connections document.
            string fullPath = Path.GetFullPath(FilePath);
            string directory = Path.GetDirectoryName(fullPath)!;
            Directory.CreateDirectory(directory);
            string temporaryPath = Path.Combine(directory,
                $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                // Flush the completed sibling file before replacing the source.
                // A failed flush leaves the previous document in place.
                using (FileStream stream = new(temporaryPath, FileMode.CreateNew,
                           FileAccess.Write, FileShare.None))
                using (StreamWriter writer = new(stream, new UTF8Encoding(false)))
                {
                    writer.Write(content);
                    writer.Flush();
                    stream.Flush(true);
                }
                if (File.Exists(fullPath))
                    File.Replace(temporaryPath, fullPath, null);
                else
                    File.Move(temporaryPath, fullPath);
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector?.AddExceptionStackTrace($"Failed to save file {FilePath}", ex);
                throw;
            }
            finally
            {
                try
                {
                    if (File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                }
                catch (Exception ex)
                {
                    Runtime.MessageCollector?.AddExceptionStackTrace($"Failed to remove temporary save file {temporaryPath}", ex);
                }
            }
        }
    }
}
