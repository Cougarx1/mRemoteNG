using System;
using System.Net;
using mRemoteNG.Tools;
using NUnit.Framework;

namespace mRemoteNGTests.Tools;

public class PortScannerResolverTests
{
    [Test]
    public void MatchingForwardAddressRetainsReverseDestination()
    {
        var host = new ScanHost("192.0.2.10");
        PortScanner.ResolveHostName(host, _ => new IPHostEntry
        {
            HostName = "verified.example.test",
            AddressList = new[] { IPAddress.Parse("192.0.2.11"), IPAddress.Parse("192.0.2.10") }
        }, _ => Assert.Fail("The synthetic resolver should not fail."));

        Assert.That(host.HostName, Is.EqualTo("verified.example.test"));
        Assert.That(host.ImportDestination, Is.EqualTo("verified.example.test"));
    }

    [Test]
    public void MismatchedForwardAddressKeepsReverseDisplayButImportsIp()
    {
        var host = new ScanHost("192.0.2.10");
        PortScanner.ResolveHostName(host, _ => new IPHostEntry
        {
            HostName = "wrong.example.test",
            AddressList = new[] { IPAddress.Parse("192.0.2.11") }
        }, _ => Assert.Fail("The synthetic resolver should not fail."));

        Assert.That(host.HostName, Is.EqualTo("wrong.example.test"));
        Assert.That(host.ImportDestination, Is.EqualTo("192.0.2.10"));
    }

    [Test]
    public void EmptyReverseNameFallsBackToIp()
    {
        var host = new ScanHost("192.0.2.10");
        PortScanner.ResolveHostName(host, _ => new IPHostEntry
        {
            HostName = string.Empty,
            AddressList = new[] { IPAddress.Parse("192.0.2.10") }
        }, _ => Assert.Fail("The synthetic resolver should not fail."));

        Assert.That(host.HostName, Is.EqualTo("192.0.2.10"));
        Assert.That(host.ImportDestination, Is.EqualTo("192.0.2.10"));
    }

    [Test]
    public void ResolverFailureInvalidatesPreviousVerification()
    {
        var host = new ScanHost("192.0.2.10") { HostName = "old.example.test" };
        host.RecordForwardVerifiedReverseName(new[] { IPAddress.Parse("192.0.2.10") });
        Exception? observedFailure = null;
        var expectedFailure = new InvalidOperationException("synthetic DNS failure");

        PortScanner.ResolveHostName(host, _ => throw expectedFailure, ex => observedFailure = ex);

        Assert.That(observedFailure, Is.SameAs(expectedFailure));
        Assert.That(host.HostName, Is.EqualTo("192.0.2.10"));
        Assert.That(host.ImportDestination, Is.EqualTo("192.0.2.10"));
    }

    [Test]
    public void SshColumnReflectsSshFlagInsteadOfRdpFlag()
    {
        var host = new ScanHost("192.0.2.10") { Ssh = true, Rdp = false };
        Assert.That(host.SshName, Is.Not.EqualTo(host.RdpName));

        host.Ssh = false;
        host.Rdp = true;
        Assert.That(host.SshName, Is.Not.EqualTo(host.RdpName));
    }
}
