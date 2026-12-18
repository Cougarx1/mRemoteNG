using mRemoteNG.Config.Putty;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.UI.Controls;
using NUnit.Framework;

namespace mRemoteNGTests.Connection;

public class ConnectionsServiceQuickConnectTests
{
    [TestCase("alias", false)]
    [TestCase("alias:22", true)]
    public void TerminalExplicitPort22ChoiceComesFromTypedPort(string address, bool expectedOverride)
    {
        var service = new ConnectionsService(PuttySessionsManager.Instance);

        var connection = service.CreateQuickConnect(address, ProtocolType.Terminal);

        Assert.Multiple(() =>
        {
            Assert.That(connection, Is.Not.Null);
            Assert.That(connection.Port, Is.EqualTo(22));
            Assert.That(connection.OverrideAliasPort, Is.EqualTo(expectedOverride));
        });
    }

    [Test]
    public void HistoryKeepsExplicitPort22DistinctAndReusable()
    {
        var service = new ConnectionsService(PuttySessionsManager.Instance);
        var legacy = service.CreateQuickConnect("alias", ProtocolType.Terminal)!;
        var explicit22 = service.CreateQuickConnect("alias:22", ProtocolType.Terminal)!;
        var legacyEntry = new QuickConnectComboBox.HistoryItem { ConnectionInfo = legacy };
        var explicitEntry = new QuickConnectComboBox.HistoryItem { ConnectionInfo = explicit22 };

        Assert.Multiple(() =>
        {
            Assert.That(legacyEntry.Equals(explicitEntry), Is.False);
            Assert.That(legacyEntry.ToString(), Is.EqualTo("alias"));
            Assert.That(explicitEntry.ToString(), Is.EqualTo("alias:22"));
            Assert.That(explicitEntry.ToString(true), Is.EqualTo("alias:22 (Terminal)"));
        });

        var reused = service.CreateQuickConnect(explicitEntry.ToString(), ProtocolType.Terminal);
        Assert.Multiple(() =>
        {
            Assert.That(reused, Is.Not.Null);
            Assert.That(reused!.Port, Is.EqualTo(22));
            Assert.That(reused.OverrideAliasPort, Is.True);
        });
    }
}
