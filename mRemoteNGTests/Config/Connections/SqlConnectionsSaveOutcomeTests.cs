using System;
using System.Linq;
using System.Runtime.CompilerServices;
using mRemoteNG.App;
using mRemoteNG.Config;
using mRemoteNG.Config.Connections;
using mRemoteNG.Config.DataProviders;
using mRemoteNG.Config.Putty;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;
using mRemoteNG.Connection;
using mRemoteNG.Container;
using mRemoteNG.Messages;
using mRemoteNG.Security;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Connections;

public class SqlConnectionsSaveOutcomeTests
{
    [Test]
    public void ExplicitAliasPortRefusalCannotBecomeServiceSuccess()
    {
        var puttyManager = (PuttySessionsManager)RuntimeHelpers.GetUninitializedObject(typeof(PuttySessionsManager));
        var service = new ConnectionsService(puttyManager)
        {
            IsConnectionsFileLoaded = true,
            LastSqlUpdate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var model = CreateTree(overrideAliasPort: true);
        typeof(ConnectionsService).GetProperty(nameof(ConnectionsService.ConnectionFileName))!
            .SetValue(service, "unused-sql-profile");
        typeof(ConnectionsService).GetProperty(nameof(ConnectionsService.ConnectionTreeModel))!
            .SetValue(service, model);
        typeof(ConnectionsService).GetProperty(nameof(ConnectionsService.UsingDatabase))!
            .SetValue(service, true);
        var beforeMessages = Runtime.MessageCollector.Messages.Count();
        var beforeUpdate = service.LastSqlUpdate;
        var savedEvents = 0;
        service.ConnectionsSaved += (_, _) => savedEvents++;

        bool saved = service.SaveConnections();

        Assert.Multiple(() =>
        {
            Assert.That(saved, Is.False);
            Assert.That(savedEvents, Is.Zero);
            Assert.That(service.LastSqlUpdate, Is.EqualTo(beforeUpdate));
            Assert.That(service.ConnectionTreeModel, Is.SameAs(model));
            Assert.That(service.UsingDatabase, Is.True);
            Assert.That(Runtime.MessageCollector.Messages.Skip(beforeMessages)
                .Any(message => message.Text == "Successfully saved connections"), Is.False);
            Assert.That(Runtime.MessageCollector.Messages.Skip(beforeMessages)
                .Any(message => message.Class == MessageClass.ErrorMsg && !message.OnlyLog), Is.True);
        });
    }

    [Test]
    public void LocalOnlySqlSaveHasDistinctSuccessfulOutcomeWithoutDatabaseConnection()
    {
        var provider = new RecordingProvider();
        var saver = new SqlConnectionsSaver(new SaveFilter(),
            new LocalConnectionPropertiesXmlSerializer(), provider);

        SqlConnectionsSaveOutcome outcome = saver.SaveWithOutcome(
            CreateTree(overrideAliasPort: false), nameof(ContainerInfo.Favorite));

        Assert.Multiple(() =>
        {
            Assert.That(outcome, Is.EqualTo(SqlConnectionsSaveOutcome.LocalPropertiesSaved));
            Assert.That(provider.Saves, Is.EqualTo(1));
            Assert.That(provider.Contents, Does.Contain("LocalConnections"));
        });
    }

    [Test]
    public void LegacySaverInterfaceThrowsOnRefusal()
    {
        ISaver<ConnectionTreeModel> saver = new SqlConnectionsSaver(new SaveFilter(),
            new LocalConnectionPropertiesXmlSerializer(), new RecordingProvider());

        Assert.That(() => saver.Save(CreateTree(overrideAliasPort: true)),
            Throws.TypeOf<InvalidOperationException>());
    }

    private static ConnectionTreeModel CreateTree(bool overrideAliasPort)
    {
        var model = new ConnectionTreeModel();
        var root = new RootNodeInfo(RootNodeType.Connection);
        root.AddChild(new ConnectionInfo { Port = 22, OverrideAliasPort = overrideAliasPort });
        model.AddRootNode(root);
        return model;
    }

    private sealed class RecordingProvider : IDataProvider<string>
    {
        public string Contents { get; private set; } = string.Empty;
        public int Saves { get; private set; }

        public string Load() => Contents;

        public void Save(string contents)
        {
            Contents = contents;
            Saves++;
        }
    }
}
