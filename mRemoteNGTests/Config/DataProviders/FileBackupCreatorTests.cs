using System.IO;
using mRemoteNG.Config.DataProviders;
using mRemoteNGTests.TestHelpers;
using NUnit.Framework;
using System;

namespace mRemoteNGTests.Config.DataProviders;

public class FileBackupCreatorTests
{
    private FileBackupCreator _fileBackupCreator;
    private string _testFilePath;
    private string _testFilePathBackup;
    private string _testFileDirectory;
    private string _testFileRollingBackup;

    [SetUp]
    public void Setup()
    {
        _testFilePath = FileTestHelpers.NewTempFilePath();
        _testFileDirectory = Path.GetDirectoryName(_testFilePath);
        _testFileRollingBackup = Path.GetFileName(_testFilePath) + ".*-*.backup";
        _testFilePathBackup = _testFilePath + ".backup";
        _fileBackupCreator = new FileBackupCreator();
    }

    [TearDown]
    public void Teardown()
    {
        if (Directory.Exists(_testFileDirectory))
            Directory.Delete(_testFileDirectory, true);
    }

    [Test]
    public void BackupCreatedWhenFileAlreadyExists()
    {
        File.WriteAllText(_testFilePath, "");
        _fileBackupCreator.CreateBackupFile(_testFilePath);
        var rollingBackupFiles = Directory.GetFiles(_testFileDirectory, _testFileRollingBackup);
        Assert.That(rollingBackupFiles.Length, Is.EqualTo(1));
    }

    [Test]
    public void BackupNotCreatedIfFileDidntAlreadyExist()
    {
        _fileBackupCreator.CreateBackupFile(_testFilePath);
        var backupFileExists = File.Exists(_testFilePathBackup);
        Assert.That(backupFileExists, Is.False);
    }

    [TestCase("..\\")]
    [TestCase("../")]
    public void BackupNormalizesDotSegments(string parentSegment)
    {
        File.WriteAllText(_testFilePath, "backup contents");
        string path = Path.Combine(_testFileDirectory, "child", parentSegment, Path.GetFileName(_testFilePath));
        _fileBackupCreator.CreateBackupFile(path);
        var backups = Directory.GetFiles(_testFileDirectory, _testFileRollingBackup);
        Assert.That(backups, Has.Length.EqualTo(1));
        Assert.That(File.ReadAllText(backups[0]), Is.EqualTo("backup contents"));
    }

    [Test]
    public void MissingFileWithDotSegmentsDoesNotNeedBackup()
    {
        var path = Path.Combine(_testFileDirectory, "child", "..", Path.GetFileName(_testFilePath));
        Assert.That(() => _fileBackupCreator.CreateBackupFile(path), Throws.Nothing);
        Assert.That(File.Exists(_testFilePath), Is.False);
    }

    [Test]
    public void DisabledBackupsAcceptNormalizablePath()
    {
        int previous = mRemoteNG.Properties.OptionsBackupPage.Default.BackupFileKeepCount;
        try
        {
            mRemoteNG.Properties.OptionsBackupPage.Default.BackupFileKeepCount = 0;
            File.WriteAllText(_testFilePath, "contents");
            _fileBackupCreator.CreateBackupFile(Path.Combine(_testFileDirectory, "child", "..", Path.GetFileName(_testFilePath)));
            Assert.That(Directory.GetFiles(_testFileDirectory, _testFileRollingBackup), Is.Empty);
        }
        finally { mRemoteNG.Properties.OptionsBackupPage.Default.BackupFileKeepCount = previous; }
    }
}
