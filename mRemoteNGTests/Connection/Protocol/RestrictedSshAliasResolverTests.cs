using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol.Terminal;
using mRemoteNG.Resources.Language;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol;

public class RestrictedSshAliasResolverTests
{
    private static readonly string SystemDirectory = Environment.SystemDirectory;
    private static readonly string TrustedSsh = Path.Combine(SystemDirectory, "OpenSSH", "ssh.exe");
    private const string SimpleAlias = "Host lab-alias\n  HostName 192.0.2.44\n  Port 2201\n  User \"Jane Doe\"\n";

    private static ProcessStartInfo Prepare(string config, string host = "lab-alias", string user = "", int port = 22,
        bool overrideAliasPort = false)
    {
        var info = new ConnectionInfo
        {
            Hostname = host,
            Username = user,
            Port = port,
            OverrideAliasPort = overrideAliasPort
        };
        info.Inheritance.TurnOffInheritanceCompletely();
        return ProtocolTerminal.BuildStartInfo(info, SystemDirectory, path => path == TrustedSsh,
            name => RestrictedSshAliasResolver.ResolveText(name, config));
    }

    [Test]
    public void SimpleAliasUsesOnlyResolvedOperandsAndNoSshConfig()
    {
        ProcessStartInfo start = Prepare(SimpleAlias);
        Assert.That(start.FileName, Is.EqualTo(TrustedSsh));
        Assert.That(start.UseShellExecute, Is.False);
        Assert.That(start.Arguments, Is.Empty);
        Assert.That(start.ArgumentList, Is.EqualTo(new[]
        {
            "-F", "none", "-o", "HostName=192.0.2.44", "-p", "2201", "-l", "Jane Doe", "lab-alias"
        }));
    }

    [Test]
    public void ConnectionUsernameAndNondefaultPortOverrideAliasWithoutTokenSplitting()
    {
        ProcessStartInfo start = Prepare(SimpleAlias, user: "O'Brien & Sons", port: 2222);
        Assert.That(start.ArgumentList, Is.EqualTo(new[]
        {
            "-F", "none", "-o", "HostName=192.0.2.44", "-p", "2222", "-l", "O'Brien & Sons", "lab-alias"
        }));
    }

    [Test]
    public void ExplicitDefaultPortOverridesAliasPort()
    {
        ProcessStartInfo start = Prepare(SimpleAlias, port: 22, overrideAliasPort: true);
        Assert.That(start.ArgumentList, Is.EqualTo(new[]
        {
            "-F", "none", "-o", "HostName=192.0.2.44", "-p", "22", "-l", "Jane Doe", "lab-alias"
        }));
    }

    [Test]
    public void LegacyDefaultPortUsesAliasPort()
    {
        ProcessStartInfo start = Prepare(SimpleAlias, port: 22, overrideAliasPort: false);
        Assert.That(start.ArgumentList, Does.Contain("2201"));
        Assert.That(start.ArgumentList, Does.Not.Contain("22"));
    }

    [Test]
    public void AutomaticPortDoesNotTurnAnOverrideBitIntoExplicitPort22()
    {
        ProcessStartInfo start = Prepare(SimpleAlias, port: 0, overrideAliasPort: true);
        Assert.That(start.ArgumentList, Does.Contain("2201"));
        Assert.That(start.ArgumentList, Does.Not.Contain("22"));
    }

    [TestCase("  ProxyCommand echo SYNTHETIC_MARKER")]
    [TestCase("  ProxyJump jump.example")]
    [TestCase("  LocalCommand echo SYNTHETIC_MARKER")]
    [TestCase("  KnownHostsCommand echo SYNTHETIC_MARKER")]
    [TestCase("  Include other.conf")]
    [TestCase("  Match exec \"echo SYNTHETIC_MARKER\"")]
    [TestCase("  HostName %h.example")]
    [TestCase("  HostName ${HOME}.example")]
    [TestCase("  User O%h")]
    [TestCase("  HostName another.example")]
    [TestCase("Host lab-alias\n  HostName another.example")]
    [TestCase("  HostName=another.example")]
    [TestCase("  HostName \"another.example\"")]
    [TestCase("  Port \"2202\"")]
    [TestCase("  User Jane Doe")]
    public void SelectedUnsupportedOrAmbiguousConfigFailsClosed(string extra)
    {
        string config = SimpleAlias + extra + "\n";
        var error = Assert.Throws<ArgumentException>(() => Prepare(config));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
        Assert.That(error.Message, Does.Not.Contain("SYNTHETIC_MARKER"));
    }

    [TestCase("HostName -oProxyCommand=bad")]
    [TestCase("HostName user@target.example")]
    [TestCase("Port 0")]
    [TestCase("Port 65536")]
    [TestCase("User -oProxyCommand=bad")]
    [TestCase("User /oProxyCommand=bad")]
    [TestCase("HostName bad..example")]
    [TestCase("HostName _bad.example")]
    public void InvalidAliasTargetsFailBeforeLaunch(string directive)
    {
        string config = "Host lab-alias\n  " + directive + "\n";
        var error = Assert.Throws<ArgumentException>(() => Prepare(config));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalInvalidAliasTarget));
    }

    [Test]
    public void MultiTokenHostNameFailsAsUnsupportedBeforeLaunch()
    {
        const string config = "Host lab-alias\n  HostName target with spaces\n";
        var error = Assert.Throws<ArgumentException>(() => Prepare(config));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
    }

    [Test]
    public void UnselectedComplexBlockIsNeverExecutedOrInherited()
    {
        string config = "Host other\n  ProxyCommand echo SYNTHETIC_MARKER\n" + SimpleAlias;
        ProcessStartInfo start = Prepare(config);
        Assert.That(start.ArgumentList, Is.EqualTo(new[]
        {
            "-F", "none", "-o", "HostName=192.0.2.44", "-p", "2201", "-l", "Jane Doe", "lab-alias"
        }));
    }

    [Test]
    public void HostAliasMatchingUsesTheWindowsOpenSshCaseRule()
    {
        const string config = "Host LabAlias\n  HostName example.invalid\n";
        Assert.That(RestrictedSshAliasResolver.ResolveText("LabAlias", config)?.HostName,
            Is.EqualTo("example.invalid"));
        Assert.That(RestrictedSshAliasResolver.ResolveText("labalias", config), Is.Null);
    }

    [Test]
    public void SelectedHostWithoutHostNameIsRejected()
    {
        var error = Assert.Throws<ArgumentException>(() => Prepare("Host lab-alias\n  Port 2201\n"));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalInvalidAliasTarget));
    }

    [Test]
    public void LiteralPercentInAliasUserIsPreservedAsData()
    {
        ProcessStartInfo start = Prepare("Host lab-alias\n  HostName example.invalid\n  User \"A%&B\"\n");
        Assert.That(start.ArgumentList, Is.EqualTo(new[]
        {
            "-F", "none", "-o", "HostName=example.invalid", "-l", "A%&B", "lab-alias"
        }));
    }

    [Test]
    public void QuotedHashAndAmpersandInAliasUserArePreservedAsData()
    {
        ProcessStartInfo start = Prepare("Host lab-alias\n  HostName example.invalid\n  User \"O'Brien # & Sons\"\n");
        Assert.That(start.ArgumentList, Does.Contain("O'Brien # & Sons"));
    }

    [Test]
    public void CaseCollidingHostAliasesAreRejected()
    {
        const string config = "Host LabAlias\n  HostName one.example\nHost labalias\n  HostName two.example\n";
        var error = Assert.Throws<ArgumentException>(() => RestrictedSshAliasResolver.ResolveText("LabAlias", config));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
    }

    [Test]
    public void UnrelatedWildcardAndUnsupportedStanzaDoNotBlockSelectedExactAlias()
    {
        string config = "Host *.other.example\n  ProxyCommand echo SYNTHETIC_MARKER\n" + SimpleAlias;
        ProcessStartInfo start = Prepare(config);
        Assert.That(start.ArgumentList, Does.Contain("HostName=192.0.2.44"));
        Assert.That(start.ArgumentList.Last(), Is.EqualTo("lab-alias"));
    }

    [TestCase("Host other\n  HostName one.example\nHost other\n  HostName two.example\n")]
    public void UnrelatedExactStanzasDoNotBlockSelectedAlias(string prefix)
    {
        ProcessStartInfo start = Prepare(prefix + SimpleAlias);
        Assert.That(start.ArgumentList, Does.Contain("HostName=192.0.2.44"));
        Assert.That(start.ArgumentList.Last(), Is.EqualTo("lab-alias"));
    }

    [TestCase("Host other\n  Include other.conf\n")]
    [TestCase("Host other\n  Match exec \"echo SYNTHETIC_MARKER\"\n")]
    [TestCase("Host other\n  HostName other.example\nMatch host target.example\n  HostName alternate.example\n")]
    public void DynamicConfigAfterUnrelatedHostFailsForDirectFqdn(string config)
    {
        var error = Assert.Throws<ArgumentException>(() => Prepare(config, host: "target.example"));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
    }

    [Test]
    public void GlobalHostNameCannotSilentlyRedirectAnUnmatchedDirectFqdn()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            Prepare("HostName alternate.example\n", host: "target.example"));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
    }

    [Test]
    public void UnmatchedShortNameIsAmbiguousButDirectFqdnCanProceed()
    {
        const string config = "Host *.example\n  HostName other.invalid\n";
        var error = Assert.Throws<ArgumentException>(() => Prepare(config, host: "shortname"));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));

        ProcessStartInfo direct = Prepare(config, host: "direct.example.invalid");
        Assert.That(direct.ArgumentList, Is.EqualTo(new[] { "-F", "none", "direct.example.invalid" }));
    }

    [TestCase("Host *\n  HostName other.example\n")]
    [TestCase("Host lab-alias other\n  HostName other.example\n")]
    [TestCase("Match exec \"echo SYNTHETIC_MARKER\"\n")]
    [TestCase("Include other.conf\n")]
    public void GlobalAmbiguityFailsClosed(string prefix)
    {
        var error = Assert.Throws<ArgumentException>(() => Prepare(prefix + SimpleAlias));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
    }

    [TestCase("lab-alias", "Host lab-alias other\n  HostName other.example\n")]
    [TestCase("node.example.com", "Host *.example.com\n  HostName other.example\n")]
    [TestCase("lab-alias", "Host \"lab-alias\"\n  HostName other.example\n")]
    [TestCase("node.example.com", "Host=node.example.com\n  HostName other.example\n")]
    public void MatchingUnsupportedHostWithoutLaterExactAliasFailsClosed(string host, string config)
    {
        var error = Assert.Throws<ArgumentException>(() => Prepare(config, host: host));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
    }

    [Test]
    public void OpaqueHostSyntaxAlsoBlocksASelectedAliasInsteadOfChangingItsTarget()
    {
        string config = "Host \"lab-alias\"\n  HostName other.example\n" + SimpleAlias;
        var error = Assert.Throws<ArgumentException>(() => Prepare(config));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
    }

    [Test]
    public void OversizedConfigFailsClosed()
    {
        string config = SimpleAlias + new string('#', RestrictedSshAliasResolver.MaximumConfigBytes);
        var error = Assert.Throws<ArgumentException>(() => Prepare(config));
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalUnsupportedSshAlias));
    }

    [Test]
    public void SyntheticMatchExecMarkerIsAbsentWhenSshUsesFNone()
    {
        Assert.That(File.Exists(TrustedSsh), Is.True, "The trusted system OpenSSH client is required for this local-only probe.");
        string directory = Path.Combine(Path.GetTempPath(), "mRemoteNG-ssh-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string config = Path.Combine(directory, "synthetic.conf");
            string marker = Path.Combine(directory, "synthetic-marker.txt");
            File.WriteAllText(config, "Host lab-alias\n  HostName example.invalid\nMatch exec \"echo SYNTHETIC_MARKER>synthetic-marker.txt\"\n");

            Assert.That(RunGet(directory, "-F", config, "-l", "echo", "lab-alias"), Is.Zero);
            Assert.That(File.ReadAllText(marker).Trim(), Is.EqualTo("SYNTHETIC_MARKER"));
            File.Delete(marker);

            Assert.That(RunGet(directory, "-F", "none", "-o", "HostName=example.invalid",
                "-l", "echo", "lab-alias"), Is.Zero);
            Assert.That(File.Exists(marker), Is.False);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static int RunGet(string workingDirectory, params string[] operands)
    {
        var start = new ProcessStartInfo
        {
            FileName = TrustedSsh,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-G");
        foreach (string operand in operands) start.ArgumentList.Add(operand);
        using var process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(5000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The local-only OpenSSH configuration probe timed out.");
        }
        Task.WaitAll(output, error);
        return process.ExitCode;
    }
}
