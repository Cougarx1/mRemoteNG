using System.Linq;
using System.Net;
using mRemoteNG.Config.Serializers.MiscSerializers;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Tools;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Serializers.MiscSerializers;

public class PortScanDeserializerTests
{
    private PortScanDeserializer _deserializer;
    private ConnectionInfo _importedConnectionInfo;
    private const string ExpectedHostName = "server1.domain.com";
    private const string ExpectedDisplayName = "server1";
    private const ProtocolType ExpectedProtocolType = ProtocolType.SSH2;


    [OneTimeSetUp]
    public void OnetimeSetup()
    {
        var host = new ScanHost("10.20.30.40")
        {
            HostName = "server1.domain.com",
            Ssh = true
        };
        host.RecordForwardVerifiedReverseName(new[] { IPAddress.Parse("10.20.30.40") });
        _deserializer = new PortScanDeserializer(ProtocolType.SSH2);
        var connectionTreeModel = _deserializer.Deserialize(new[] { host });
        var root = connectionTreeModel.RootNodes.First();
        _importedConnectionInfo = root.Children.First();
    }

    [OneTimeTearDown]
    public void OnetimeTeardown()
    {
        _deserializer = null;
        _importedConnectionInfo = null;
    }

    [Test]
    public void DisplayNameImported()
    {
        Assert.That(_importedConnectionInfo.Name, Is.EqualTo(ExpectedDisplayName));
    }

    [Test]
    public void HostNameImported()
    {
        Assert.That(_importedConnectionInfo.Hostname, Is.EqualTo(ExpectedHostName));
    }

    [Test]
    public void ProtocolImported()
    {
        Assert.That(_importedConnectionInfo.Protocol, Is.EqualTo(ExpectedProtocolType));
    }

    [TestCase(ProtocolType.SSH2)]
    [TestCase(ProtocolType.Telnet)]
    [TestCase(ProtocolType.HTTP)]
    [TestCase(ProtocolType.HTTPS)]
    [TestCase(ProtocolType.Rlogin)]
    [TestCase(ProtocolType.RDP)]
    [TestCase(ProtocolType.VNC)]
    [TestCase(ProtocolType.ARD)]
    public void UndetectedProtocolDoesNotImportHost(ProtocolType selectedProtocol)
    {
        var host = new ScanHost("192.0.2.10") { HostName = "host.example.test" };

        var root = new PortScanDeserializer(selectedProtocol).Deserialize(new[] { host }).RootNodes.Single();

        Assert.That(root.Children, Is.Empty);
    }

    [Test]
    public void MixedDetectionImportsOnlyMatchingProtocol()
    {
        var sshHost = new ScanHost("192.0.2.10") { HostName = "ssh.example.test", Ssh = true };
        var rdpHost = new ScanHost("192.0.2.11") { HostName = "rdp.example.test", Rdp = true };
        sshHost.RecordForwardVerifiedReverseName(new[] { IPAddress.Parse("192.0.2.10") });

        var root = new PortScanDeserializer(ProtocolType.SSH2)
            .Deserialize(new[] { sshHost, rdpHost }).RootNodes.Single();
        var imported = root.Children.ToArray();

        Assert.That(imported, Has.Length.EqualTo(1));
        Assert.That(imported[0].Hostname, Is.EqualTo("ssh.example.test"));
        Assert.That(imported[0].Protocol, Is.EqualTo(ProtocolType.SSH2));
        Assert.That(imported[0].Port, Is.EqualTo(22));
    }

    [TestCase(ProtocolType.SSH2, 22)]
    [TestCase(ProtocolType.Telnet, 23)]
    [TestCase(ProtocolType.HTTP, 80)]
    [TestCase(ProtocolType.HTTPS, 443)]
    [TestCase(ProtocolType.Rlogin, 513)]
    [TestCase(ProtocolType.RDP, 3389)]
    [TestCase(ProtocolType.VNC, 5900)]
    [TestCase(ProtocolType.ARD, 5900)]
    public void DetectedProtocolRetainsHostnameAndDefaultPort(ProtocolType selectedProtocol, int expectedPort)
    {
        var host = new ScanHost("192.0.2.10") { HostName = "host.example.test" };
        switch (selectedProtocol)
        {
            case ProtocolType.SSH2: host.Ssh = true; break;
            case ProtocolType.Telnet: host.Telnet = true; break;
            case ProtocolType.HTTP: host.Http = true; break;
            case ProtocolType.HTTPS: host.Https = true; break;
            case ProtocolType.Rlogin: host.Rlogin = true; break;
            case ProtocolType.RDP: host.Rdp = true; break;
            case ProtocolType.VNC:
            case ProtocolType.ARD: host.Vnc = true; break;
        }
        host.RecordForwardVerifiedReverseName(new[] { IPAddress.Parse("192.0.2.10") });

        var root = new PortScanDeserializer(selectedProtocol).Deserialize(new[] { host }).RootNodes.Single();
        var imported = root.Children.ToArray();

        Assert.That(imported, Has.Length.EqualTo(1));
        Assert.That(imported[0].Hostname, Is.EqualTo("host.example.test"));
        Assert.That(imported[0].Protocol, Is.EqualTo(selectedProtocol));
        Assert.That(imported[0].Port, Is.EqualTo(expectedPort));
    }

    [Test]
    public void UnsupportedProtocolDoesNotImportHost()
    {
        var host = new ScanHost("192.0.2.10") { HostName = "host.example.test" };
        host.SetAllProtocols(true);

        var root = new PortScanDeserializer((ProtocolType)999)
            .Deserialize(new[] { host }).RootNodes.Single();

        Assert.That(root.Children, Is.Empty);
    }

    [Test]
    public void ReverseNameWithoutMatchingForwardAddressUsesScannedIp()
    {
        var host = new ScanHost("192.0.2.10") { HostName = "wrong.example.test", Ssh = true };
        host.RecordForwardVerifiedReverseName(new[] { IPAddress.Parse("192.0.2.11") });

        var root = new PortScanDeserializer(ProtocolType.SSH2).Deserialize(new[] { host }).RootNodes.Single();

        Assert.That(root.Children.Single().Hostname, Is.EqualTo("192.0.2.10"));
        Assert.That(root.Children.Single().Name, Is.EqualTo("192.0.2.10"));
    }

    [Test]
    public void VerifiedReverseNameUsesScannedIpIfNameChangesAfterVerification()
    {
        var host = new ScanHost("192.0.2.10") { HostName = "first.example.test", Ssh = true };
        host.RecordForwardVerifiedReverseName(new[] { IPAddress.Parse("192.0.2.10") });
        host.HostName = "later.example.test";

        var root = new PortScanDeserializer(ProtocolType.SSH2).Deserialize(new[] { host }).RootNodes.Single();

        Assert.That(root.Children.Single().Hostname, Is.EqualTo("192.0.2.10"));
    }

    [Test]
    public void MissingReverseLookupUsesScannedIp()
    {
        var host = new ScanHost("192.0.2.10") { HostName = "192.0.2.10", Ssh = true };

        var root = new PortScanDeserializer(ProtocolType.SSH2).Deserialize(new[] { host }).RootNodes.Single();

        Assert.That(root.Children.Single().Hostname, Is.EqualTo("192.0.2.10"));
    }

    [Test]
    public void MatchingAddressAmongMultipleForwardAddressesKeepsReverseName()
    {
        var host = new ScanHost("192.0.2.10") { HostName = "multi.example.test", Ssh = true };
        host.RecordForwardVerifiedReverseName(new[]
        {
            IPAddress.Parse("192.0.2.11"),
            IPAddress.Parse("192.0.2.10")
        });

        var root = new PortScanDeserializer(ProtocolType.SSH2).Deserialize(new[] { host }).RootNodes.Single();

        Assert.That(root.Children.Single().Hostname, Is.EqualTo("multi.example.test"));
        Assert.That(root.Children.Single().Name, Is.EqualTo("multi"));
    }

    [Test]
    public void ChangedScannedIpInvalidatesEarlierVerification()
    {
        var host = new ScanHost("192.0.2.10") { HostName = "first.example.test", Ssh = true };
        host.RecordForwardVerifiedReverseName(new[] { IPAddress.Parse("192.0.2.10") });
        host.HostIp = "192.0.2.12";

        var root = new PortScanDeserializer(ProtocolType.SSH2).Deserialize(new[] { host }).RootNodes.Single();

        Assert.That(root.Children.Single().Hostname, Is.EqualTo("192.0.2.12"));
    }
}
