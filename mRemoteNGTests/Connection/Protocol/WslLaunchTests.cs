using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Csv;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Connection.Protocol.WSL;
using mRemoteNG.Credential;
using mRemoteNG.Properties;
using mRemoteNG.Security;
using NSubstitute;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol;

public class WslLaunchTests
{
    private sealed class InterceptedWsl(ConnectionInfo info) : ProtocolWSL(info)
    {
        public int StartRequests { get; private set; }
        public ProcessStartInfo Captured { get; private set; }

        protected override bool IsWslInstalled() => true;

        protected override void StartConsoleProcess(ProcessStartInfo startInfo)
        {
            StartRequests++;
            Captured = startInfo;
            throw new InvalidOperationException("Synthetic start failure");
        }
    }

    private static ConnectionInfo Info(string distribution, string user)
    {
        var info = new ConnectionInfo { Hostname = distribution, Username = user };
        info.Inheritance.TurnOffInheritanceCompletely();
        return info;
    }

    [TestCase("Ubuntu-22.04", "alice")]
    [TestCase("Dev Workstation", "Jane Doe")]
    [TestCase("Team+Lab_2.0", "o'brien@example.org")]
    [TestCase("A&B", "user+test")]
    public void DistributionAndUserRemainSeparateOperands(string distribution, string user)
    {
        var start = ProtocolWSL.BuildStartInfo(Info(distribution, user));

        Assert.That(start.FileName, Is.EqualTo(@"C:\Windows\System32\wsl.exe"));
        Assert.That(start.UseShellExecute, Is.False);
        Assert.That(start.Arguments, Is.Empty);
        Assert.That(start.ArgumentList, Is.EqualTo(new[] { "-d", distribution, "-u", user }));
    }

    [TestCase("", "", false, false)]
    [TestCase("localhost", "", false, false)]
    [TestCase("LOCALHOST", "alice", false, true)]
    [TestCase("Ubuntu", "", true, false)]
    public void DefaultsAndLocalhostArePreserved(string distribution, string user,
        bool includeDistribution, bool includeUser)
    {
        var start = ProtocolWSL.BuildStartInfo(Info(distribution, user));
        var expected = new List<string>();
        if (includeDistribution) expected.AddRange(new[] { "-d", distribution });
        if (includeUser) expected.AddRange(new[] { "-u", user });
        Assert.That(start.ArgumentList, Is.EqualTo(expected));
    }

    [Test]
    [NonParallelizable]
    public void UsernameKeepsConfiguredNoTrimBehavior()
    {
        bool original = Settings.Default.DoNotTrimUsername;
        try
        {
            Settings.Default.DoNotTrimUsername = true;
            var start = ProtocolWSL.BuildStartInfo(Info("Ubuntu", " Jane Doe "));
            Assert.That(start.ArgumentList, Is.EqualTo(new[] { "-d", "Ubuntu", "-u", " Jane Doe " }));
            Assert.Throws<ArgumentException>(() => ProtocolWSL.BuildStartInfo(Info("Ubuntu", "   ")));

            Settings.Default.DoNotTrimUsername = false;
            start = ProtocolWSL.BuildStartInfo(Info("Ubuntu", " Jane Doe "));
            Assert.That(start.ArgumentList, Is.EqualTo(new[] { "-d", "Ubuntu", "-u", "Jane Doe" }));
        }
        finally
        {
            Settings.Default.DoNotTrimUsername = original;
        }
    }

    [TestCase("-d Ubuntu", "alice")]
    [TestCase("/d Ubuntu", "alice")]
    [TestCase(" -u Ubuntu", "alice")]
    [TestCase("Ubuntu\nOther", "alice")]
    [TestCase("Ubuntu\0Other", "alice")]
    [TestCase("Ubuntu\" --exec", "alice")]
    [TestCase("Ubuntu", "-u root")]
    [TestCase("Ubuntu", " /u root")]
    [TestCase("Ubuntu", "alice\r\nother")]
    [TestCase("Ubuntu", "alice\tother")]
    [TestCase("Ubuntu", "alice\" --exec")]
    public void OptionLikeAndControlValuesAreRejectedBeforeLaunch(string distribution, string user)
    {
        var info = Info(distribution, user);
        var error = Assert.Throws<ArgumentException>(() => ProtocolWSL.BuildStartInfo(info));
        Assert.That(error!.Message, Does.Not.Contain(distribution).And.Not.Contain(user));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void InvalidImportedValueCannotReachProductionStartHook()
    {
        var original = Info("Ubuntu", "-u root");
        original.Name = "Synthetic";
        original.Protocol = ProtocolType.WSL;
        var serializer = new CsvConnectionsSerializerMremotengFormat(new SaveFilter(true) { SaveUsername = true },
            Substitute.For<ICredentialRepositoryList>());
        string csv = serializer.Serialize(original);
        var imported = new CsvConnectionsDeserializerMremotengFormat().Deserialize(csv)
            .GetRecursiveChildList().Single();
        imported.RemoveParent();
        Assert.That(imported.Protocol, Is.EqualTo(ProtocolType.WSL));

        var terminal = new InterceptedWsl(imported);
        Assert.That(terminal.Connect(), Is.False);
        Assert.That(terminal.StartRequests, Is.Zero);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ValidValueReachesOneStructuredProductionStartHook()
    {
        var terminal = new InterceptedWsl(Info("Dev Workstation", "Jane Doe"));
        Assert.That(terminal.Connect(), Is.False);
        Assert.That(terminal.StartRequests, Is.EqualTo(1));
        Assert.That(terminal.Captured.ArgumentList,
            Is.EqualTo(new[] { "-d", "Dev Workstation", "-u", "Jane Doe" }));
    }
}
