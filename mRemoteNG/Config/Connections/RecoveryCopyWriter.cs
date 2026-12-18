using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace mRemoteNG.Config.Connections
{
    /// <summary>
    /// Publishes a recovery copy at a new path only. File.Move without overwrite
    /// prevents a path alias to the loaded source from replacing that source.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static class RecoveryCopyWriter
    {
        internal static void WriteNew(string destination, Action<string> writeTemporary)
        {
            if (string.IsNullOrWhiteSpace(destination))
                throw new ArgumentException("A recovery destination is required.", nameof(destination));
            ArgumentNullException.ThrowIfNull(writeTemporary);

            string target = Path.GetFullPath(destination);
            string directory = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(directory);
            // The XML saver creates a second sibling file. Restrict both files from creation.
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new UnauthorizedAccessException("Missing Windows identity.");
            var permissions = new DirectorySecurity();
            permissions.SetAccessRuleProtection(true, false);
            permissions.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            var staging = new DirectoryInfo(Path.Combine(directory, $".mrng-{Guid.NewGuid():N}"));
            staging.Create(permissions);
            string temporary = Path.Combine(staging.FullName, "recovery.xml");
            try
            {
                if (!staging.GetAccessControl().AreAccessRulesProtected)
                    throw new UnauthorizedAccessException("Recovery requires a destination with Windows access controls.");
                writeTemporary(temporary);
                var file = new FileInfo(temporary);
                var access = new FileSecurity();
                access.SetAccessRuleProtection(true, false);
                access.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
                file.SetAccessControl(access);
                if (!file.GetAccessControl().AreAccessRulesProtected)
                    throw new UnauthorizedAccessException("Recovery permissions could not be verified.");
                // The default File.Move overload fails when the target exists,
                // including a junction, short-name, or hard-link alias.
                File.Move(temporary, target);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
                staging.Delete();
            }
        }
    }
}
