using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Xml.Linq;
using mRemoteNG.Config.Connections;
using mRemoteNG.Config.DataProviders;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Xml;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol.SSH;
using mRemoteNG.Security;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Connections;

public class ShutdownPersistenceTests
{
    [TestCase(false, true)]
    [TestCase(true, false)]
    public void XmlShutdownSaveCanRecordDisconnectedStateWithoutClosingLiveSession(
        bool forceDisconnected, bool expectedConnected)
    {
        var connection = new ConnectionInfo { Name = "synthetic" };
        connection.OpenConnections.Add(new ProtocolSSH2());
        var filter = new SaveFilter(true) { ForceDisconnected = forceDisconnected };
        var serializer = new XmlConnectionNodeSerializer28(
            new AeadCryptographyProvider(), new SecureString(), filter);

        XElement xml = serializer.Serialize(connection);

        Assert.Multiple(() =>
        {
            Assert.That((bool)xml.Attribute("Connected")!, Is.EqualTo(expectedConnected));
            Assert.That(connection.OpenConnections.Count, Is.EqualTo(1));
        });
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public void SqlLocalShutdownSaveCanRecordDisconnectedStateWithoutClosingLiveSession(
        bool forceDisconnected, bool expectedConnected)
    {
        var connection = new ConnectionInfo { Name = "synthetic" };
        connection.OpenConnections.Add(new ProtocolSSH2());
        var root = new RootNodeInfo(RootNodeType.Connection);
        root.AddChild(connection);
        var tree = new ConnectionTreeModel();
        tree.AddRootNode(root);
        var provider = new RecordingProvider();
        var saver = new SqlConnectionsSaver(
            new SaveFilter(true) { ForceDisconnected = forceDisconnected },
            new LocalConnectionPropertiesXmlSerializer(), provider);

        SqlConnectionsSaveOutcome outcome = saver.SaveWithOutcome(
            tree, nameof(ConnectionInfo.OpenConnections));
        bool persistedConnected = bool.Parse(XDocument.Parse(provider.Content)
            .Descendants().First(e => e.Attribute("Connected") != null)
            .Attribute("Connected")!.Value);

        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(SqlConnectionsSaveOutcome.LocalPropertiesSaved));
            Assert.That(persistedConnected, Is.EqualTo(expectedConnected));
            Assert.That(connection.OpenConnections.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public void XmlSaverPropagatesDestinationWriteFailureAndRemovesTemporaryFile()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"mremote-shutdown-save-{Guid.NewGuid():N}");
        string destination = Path.Combine(directory, "destination-is-a-directory.xml");
        Directory.CreateDirectory(destination);
        try
        {
            var tree = new ConnectionTreeModel();
            tree.AddRootNode(new RootNodeInfo(RootNodeType.Connection));

            Assert.That(() => new XmlConnectionsSaver(destination, new SaveFilter(true)).Save(tree),
                Throws.InstanceOf<IOException>());
            Assert.Multiple(() =>
            {
                Assert.That(Directory.Exists(destination), Is.True);
                Assert.That(Directory.GetFiles(directory, "*.tmp"), Is.Empty);
            });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public void FailedReplacementPreservesExistingXmlDocument()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"mremote-shutdown-replace-{Guid.NewGuid():N}");
        string destination = Path.Combine(directory, "connections.xml");
        Directory.CreateDirectory(directory);
        File.WriteAllText(destination, "<existing>keep me</existing>");
        try
        {
            // Backup reads are allowed, but a replacement cannot delete the open
            // destination. This exercises the failure after the temporary write.
            using (var held = new FileStream(destination, FileMode.Open,
                       FileAccess.Read, FileShare.Read))
            {
                Assert.That(() => new FileDataProviderWithRollingBackup(destination)
                    .Save("<replacement />"), Throws.InstanceOf<IOException>());
                Assert.That(File.ReadAllText(destination),
                    Is.EqualTo("<existing>keep me</existing>"));
            }
            Assert.That(Directory.GetFiles(directory, "*.tmp"), Is.Empty);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public void SqlLocalPropertyWriteFailureIsNotReportedAsSaved()
    {
        var tree = new ConnectionTreeModel();
        tree.AddRootNode(new RootNodeInfo(RootNodeType.Connection));
        var saver = new SqlConnectionsSaver(new SaveFilter(true),
            new LocalConnectionPropertiesXmlSerializer(), new ThrowingProvider());

        Assert.That(() => saver.SaveWithOutcome(tree, nameof(ConnectionInfo.OpenConnections)),
            Throws.TypeOf<IOException>());
    }

    private sealed class RecordingProvider : IDataProvider<string>
    {
        public string Content { get; private set; } = string.Empty;

        public string Load() => Content;

        public void Save(string content) => Content = content;
    }

    private sealed class ThrowingProvider : IDataProvider<string>
    {
        public string Load() => string.Empty;
        public void Save(string content) => throw new IOException("Synthetic local-property write failure");
    }
}
