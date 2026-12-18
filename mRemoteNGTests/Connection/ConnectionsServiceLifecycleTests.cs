using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using mRemoteNG.Config.Connections;
using mRemoteNG.Config.Putty;
using mRemoteNG.Connection;
using mRemoteNG.Security;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;
using NUnit.Framework;

namespace mRemoteNGTests.Connection;

public class ConnectionsServiceLifecycleTests
{
    [Test]
    public void SavingAnUnloadedNewModelDoesNotRedirectTheCurrentSource()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            string currentPath = Path.Combine(directory, "current.xml");
            string newPath = Path.Combine(directory, "new.xml");
            File.WriteAllText(currentPath, "current-source-sentinel");
            ConnectionTreeModel currentModel = CreateTree();
            ConnectionTreeModel newModel = CreateTree();
            var service = NewService(currentModel, currentPath);

            bool saved = service.SaveConnections(newModel, false, new SaveFilter(),
                newPath, forceSave: true);

            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.True);
                Assert.That(File.Exists(newPath), Is.True);
                Assert.That(File.ReadAllText(currentPath), Is.EqualTo("current-source-sentinel"));
                Assert.That(service.ConnectionTreeModel, Is.SameAs(currentModel));
                Assert.That(service.ConnectionFileName, Is.EqualTo(currentPath));
                Assert.That(service.UsingDatabase, Is.False);
            });
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public void ConnectionsLoadedEventRunsAfterSaveLockIsReleased()
    {
        string directory = CreateTemporaryDirectory();
        string path = Path.Combine(directory, "loaded.xml");
        bool previousCustom = mRemoteNG.Properties.OptionsBackupPage.Default.LoadConsFromCustomLocation;
        string previousBackup = mRemoteNG.Properties.OptionsBackupPage.Default.BackupLocation;
        string previousPath = mRemoteNG.Properties.OptionsConnectionsPage.Default.ConnectionFilePath;
        try
        {
            new XmlConnectionsSaver(path, new SaveFilter()).Save(CreateTree());
            var service = new ConnectionsService((PuttySessionsManager)
                RuntimeHelpers.GetUninitializedObject(typeof(PuttySessionsManager)));
            object saveLock = typeof(ConnectionsService)
                .GetField("SaveLock", BindingFlags.NonPublic | BindingFlags.Static)!
                .GetValue(null)!;
            bool? wasLockHeld = null;
            service.ConnectionsLoaded += (_, _) => wasLockHeld = Monitor.IsEntered(saveLock);

            service.LoadConnections(useDatabase: false, import: true,
                connectionFileName: path);

            Assert.Multiple(() =>
            {
                Assert.That(wasLockHeld, Is.False);
                Assert.That(service.IsConnectionsFileLoaded, Is.True);
            });
        }
        finally
        {
            mRemoteNG.Properties.OptionsBackupPage.Default.LoadConsFromCustomLocation = previousCustom;
            mRemoteNG.Properties.OptionsBackupPage.Default.BackupLocation = previousBackup;
            mRemoteNG.Properties.OptionsConnectionsPage.Default.ConnectionFilePath = previousPath;
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestCase(true, false, false, true)]
    [TestCase(true, true, false, false)]
    [TestCase(true, false, true, false)]
    [TestCase(false, false, false, false)]
    public void CleanSqlExitUsesLocalWriteOnlyWhenNoDurableOrConnectedStateNeedsCorrection(
        bool usingDatabase, bool durableDirty, bool persistedConnected, bool expectedLocalOnly)
    {
        Assert.That(ConnectionsService.CanUseLocalSqlExitSave(usingDatabase,
            durableDirty, persistedConnected), Is.EqualTo(expectedLocalOnly));
    }

    private static ConnectionsService NewService(ConnectionTreeModel model, string path)
    {
        var service = new ConnectionsService((PuttySessionsManager)
            RuntimeHelpers.GetUninitializedObject(typeof(PuttySessionsManager)))
        {
            IsConnectionsFileLoaded = true
        };
        typeof(ConnectionsService).GetProperty(nameof(ConnectionsService.ConnectionTreeModel))!
            .SetValue(service, model);
        typeof(ConnectionsService).GetProperty(nameof(ConnectionsService.ConnectionFileName))!
            .SetValue(service, path);
        return service;
    }

    private static ConnectionTreeModel CreateTree()
    {
        var model = new ConnectionTreeModel();
        model.AddRootNode(new RootNodeInfo(RootNodeType.Connection));
        return model;
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(),
            $"mremote-source-lifecycle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
