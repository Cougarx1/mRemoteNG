using mRemoteNG.Config.Connections;
using mRemoteNG.Connection;
using mRemoteNG.Container;
using mRemoteNG.Tree.Root;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Connections;

public class SqlConnectionsSaverAliasPortTests
{
    [TestCase(false, false)]
    [TestCase(true, true)]
    public void ExplicitAliasPortRequiresSqlMigration(bool overrideAliasPort, bool expectedGate)
    {
        var root = new RootNodeInfo(RootNodeType.Connection);
        var folder = new ContainerInfo();
        var connection = new ConnectionInfo
        {
            Port = 22,
            OverrideAliasPort = overrideAliasPort
        };
        root.AddChild(folder);
        folder.AddChild(connection);

        Assert.That(SqlConnectionsSaver.HasUnsupportedAliasPortChoice(root), Is.EqualTo(expectedGate));
    }
}
