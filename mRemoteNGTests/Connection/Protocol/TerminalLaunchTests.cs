using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Csv;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Connection.Protocol.Terminal;
using mRemoteNG.Credential;
using mRemoteNG.Security;
using NSubstitute;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol;

public class TerminalLaunchTests
{
    private sealed class InterceptedTerminal(ConnectionInfo info) : ProtocolTerminal(info)
    {
        public int StartRequests { get; private set; }
        public System.Diagnostics.ProcessStartInfo Captured { get; private set; }

        protected override void StartConsoleProcess(System.Diagnostics.ProcessStartInfo startInfo)
        {
            StartRequests++;
            Captured = startInfo;
            throw new InvalidOperationException("Synthetic start failure");
        }
    }

    private sealed class DispatchTerminal(ConnectionInfo info, Control target) : ProtocolTerminal(info)
    {
        protected override Control ExitDispatchTarget => target;
    }

    private sealed class ClearedProcessTerminal(ConnectionInfo info, bool reportExit = true) : ProtocolTerminal(info)
    {
        public bool Completed { get; private set; }

        protected override void StartConsoleProcess(ProcessStartInfo startInfo)
        {
            if (reportExit)
                Task.Run(() => OnConsoleProcessExited(CurrentConnectionGeneration)).GetAwaiter().GetResult();
        }

        // Simulate the pinned backend clearing Process after its exit callback.
        protected override Process StartedConsoleProcess => null!;

        protected override void CompleteConnection() => Completed = true;
    }

    private const string SystemDirectory = @"C:\Windows\System32";
    private static readonly string TrustedSsh = Path.Combine(SystemDirectory, "OpenSSH", "ssh.exe");

    private static System.Diagnostics.ProcessStartInfo Prepare(ConnectionInfo info, bool sshExists = true) =>
        ProtocolTerminal.BuildStartInfo(info, SystemDirectory, path => path == TrustedSsh && sshExists);

    [TestCase("host.example", "alice", 2222)]
    [TestCase("my_alias", "alice@example.org", 22)]
    [TestCase("192.0.2.4", "ACME\\Jane Doe", 22)]
    [TestCase("2001:db8::1", "user-name_2", 0)]
    [TestCase("[fe80::1%12]", "", 22)]
    public void RemoteSessionUsesTrustedSshAndSeparateOperands(string host, string user, int port)
    {
        var info = new ConnectionInfo { Hostname = host, Username = user, Port = port };
        info.Inheritance.TurnOffInheritanceCompletely();
        var start = Prepare(info);
        Assert.That(start.FileName, Is.EqualTo(TrustedSsh));
        Assert.That(start.UseShellExecute, Is.False);
        Assert.That(start.Arguments, Is.Empty);
        var expected = new System.Collections.Generic.List<string> { "-F", "none" };
        if (port != 0 && port != 22) expected.AddRange(new[] { "-p", port.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        if (user.Length != 0) expected.AddRange(new[] { "-l", user });
        expected.Add(host);
        Assert.That(start.ArgumentList, Is.EqualTo(expected));
    }

    [TestCase("O'Brien")]
    [TestCase("A&B")]
    [TestCase("Jane Doe")]
    [TestCase("DOMAIN\\Jane Doe")]
    public void UsernamePunctuationRemainsOneSshOperand(string user)
    {
        var info = new ConnectionInfo { Hostname = "example.invalid", Username = user, Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var start = Prepare(info);
        Assert.That(start.ArgumentList, Is.EqualTo(new[] { "-F", "none", "-l", user, "example.invalid" }));
    }

    [TestCase("example.invalid & echo SYNTHETIC_MARKER", "")]
    [TestCase("-oProxyCommand=bad", "")]
    [TestCase("example.invalid%VAR%", "")]
    [TestCase("example.invalid\" ", "")]
    [TestCase("host\r\nother", "")]
    [TestCase("host with spaces", "")]
    [TestCase("example.invalid", "-oProxyCommand=bad")]
    [TestCase("example.invalid", "user\nother")]
    [TestCase("example.invalid", "user\0other")]
    public void UnsafeFieldsAreRejectedBeforeLaunch(string host, string user)
    {
        var info = new ConnectionInfo { Hostname = host, Username = user, Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var error = Assert.Throws<ArgumentException>(() => Prepare(info));
        Assert.That(error!.Message, Does.Not.Contain(host).And.Not.Contain(user.Length > 0 ? user : "SYNTHETIC_MARKER"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void CsvImportedMaliciousFieldsAreRejected(bool hostIsMalicious)
    {
        var original = new ConnectionInfo { Name = "Synthetic", Protocol = ProtocolType.Terminal,
            Hostname = hostIsMalicious ? "example.invalid & echo SYNTHETIC_MARKER" : "example.invalid",
            Username = hostIsMalicious ? "alice" : "-oProxyCommand=bad", Port = 22 };
        original.Inheritance.TurnOffInheritanceCompletely();
        var serializer = new CsvConnectionsSerializerMremotengFormat(new SaveFilter(true) { SaveUsername = true },
            Substitute.For<ICredentialRepositoryList>());
        string csv = serializer.Serialize(original);
        var imported = new CsvConnectionsDeserializerMremotengFormat().Deserialize(csv).GetRecursiveChildList().Single();
        imported.RemoveParent();
        Assert.That(imported.Protocol, Is.EqualTo(ProtocolType.Terminal));
        Assert.Throws<ArgumentException>(() => Prepare(imported));
    }

    [TestCase("")]
    [TestCase("localhost")]
    [TestCase("LOCALHOST")]
    [TestCase("   ")]
    public void LocalSessionRemainsAConstantOnlyInteractiveShell(string host)
    {
        var info = new ConnectionInfo { Hostname = host, Username = "synthetic", Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var start = Prepare(info, sshExists: false);
        Assert.That(start.ArgumentList, Is.EqualTo(new[] { "/K" }));
        Assert.That(start.Arguments, Is.Empty);
        Assert.That(start.UseShellExecute, Is.False);
    }

    [TestCase(-1)]
    [TestCase(65536)]
    public void InvalidPortFailsBeforeLaunch(int port)
    {
        var info = new ConnectionInfo { Hostname = "example.invalid", Port = port };
        info.Inheritance.TurnOffInheritanceCompletely();
        Assert.Throws<ArgumentException>(() => Prepare(info));
    }

    [Test]
    public void MissingTrustedClientDoesNotFallbackToTheShell()
    {
        var info = new ConnectionInfo { Hostname = "example.invalid", Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var error = Assert.Throws<FileNotFoundException>(() => Prepare(info, sshExists: false));
        Assert.That(error!.Message, Is.EqualTo(mRemoteNG.Resources.Language.Language.TerminalSshUnavailable));
    }

    [Test]
    public void ReconnectPreparationCreatesIndependentLaunchState()
    {
        var first = new ConnectionInfo { Hostname = "first.example", Username = "alice", Port = 22 };
        var second = new ConnectionInfo { Hostname = "second.example", Username = "bob", Port = 2222 };
        first.Inheritance.TurnOffInheritanceCompletely();
        second.Inheritance.TurnOffInheritanceCompletely();
        var oldStart = Prepare(first);
        var newStart = Prepare(second);
        Assert.That(oldStart.ArgumentList, Is.EqualTo(new[] { "-F", "none", "-l", "alice", "first.example" }));
        Assert.That(newStart.ArgumentList, Is.EqualTo(new[] { "-F", "none", "-p", "2222", "-l", "bob", "second.example" }));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ProductionConnectRejectsImportedAttackBeforeStartHook()
    {
        var original = new ConnectionInfo { Name = "Synthetic", Protocol = ProtocolType.Terminal,
            Hostname = "example.invalid & echo SYNTHETIC_MARKER", Username = "alice", Port = 22 };
        original.Inheritance.TurnOffInheritanceCompletely();
        var serializer = new CsvConnectionsSerializerMremotengFormat(new SaveFilter(true) { SaveUsername = true },
            Substitute.For<ICredentialRepositoryList>());
        var imported = new CsvConnectionsDeserializerMremotengFormat().Deserialize(serializer.Serialize(original))
            .GetRecursiveChildList().Single();
        imported.RemoveParent();
        var terminal = new InterceptedTerminal(imported);
        Assert.That(terminal.Connect(), Is.False);
        Assert.That(terminal.StartRequests, Is.Zero);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ProductionConnectReportsStartupFailureWithoutStartingAnotherProcess()
    {
        var info = new ConnectionInfo { Hostname = "localhost", Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var terminal = new InterceptedTerminal(info);
        Assert.That(terminal.Connect(), Is.False);
        Assert.That(terminal.StartRequests, Is.EqualTo(1));
        Assert.That(terminal.Captured.ArgumentList, Is.EqualTo(new[] { "/K" }));
    }

    [Test]
    public void AnExitedLocalChildStillHasAStartedProcessIdentity()
    {
        using var neverStarted = new Process();
        Assert.That(ProtocolTerminal.WasProcessStarted(neverStarted), Is.False);

        using var child = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = "/C exit 0",
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };
        Assert.That(child.Start(), Is.True);
        Assert.That(child.WaitForExit(5000), Is.True);
        Assert.That(child.HasExited, Is.True);
        Assert.That(ProtocolTerminal.WasProcessStarted(child), Is.True);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ImmediateExitWithBackendClearedProcessCompletesThenClosesOnUi()
    {
        var info = new ConnectionInfo { Hostname = "localhost", Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var terminal = new ClearedProcessTerminal(info);
        int uiThread = Environment.CurrentManagedThreadId;
        int closedThread = -1;
        int exits = 0;
        terminal.Closed += _ => { closedThread = Environment.CurrentManagedThreadId; exits++; };

        Assert.That(terminal.Connect(), Is.True);
        Assert.That(terminal.Completed, Is.True);
        Assert.That(exits, Is.Zero);
        PumpMessagesUntil(() => exits == 1);
        Assert.That(closedThread, Is.EqualTo(uiThread));
        Application.DoEvents();
        Assert.That(exits, Is.EqualTo(1));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void BackendWithNoProcessAndNoExitIsStartupFailure()
    {
        var info = new ConnectionInfo { Hostname = "localhost", Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var terminal = new ClearedProcessTerminal(info, reportExit: false);
        int exits = 0;
        terminal.Closed += _ => exits++;

        Assert.That(terminal.Connect(), Is.False);
        Assert.That(terminal.Completed, Is.False);
        Application.DoEvents();
        Assert.That(exits, Is.Zero);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void WorkerExitPostsOneClosedEventToTheUiThread()
    {
        using var target = new Control();
        _ = target.Handle;
        var terminal = new DispatchTerminal(new ConnectionInfo(), target);
        int uiThread = Environment.CurrentManagedThreadId;
        int closedThread = -1;
        int exits = 0;
        terminal.Closed += _ => { closedThread = Environment.CurrentManagedThreadId; exits++; };

        Task.Run(() =>
        {
            terminal.OnConsoleProcessExited(0);
            terminal.OnConsoleProcessExited(0);
        }).GetAwaiter().GetResult();

        Assert.That(exits, Is.Zero);
        PumpMessagesUntil(() => exits == 1);
        Assert.That(closedThread, Is.EqualTo(uiThread));
        Application.DoEvents();
        Assert.That(exits, Is.EqualTo(1));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void QueuedExitIsSuppressedAfterCancellationOrDisposal()
    {
        using var cancelTarget = new Control();
        _ = cancelTarget.Handle;
        var canceled = new DispatchTerminal(new ConnectionInfo(), cancelTarget);
        int canceledExits = 0;
        canceled.Closed += _ => canceledExits++;
        Task.Run(() => canceled.OnConsoleProcessExited(0)).GetAwaiter().GetResult();
        canceled.CancelExitNotification();
        Application.DoEvents();
        Assert.That(canceledExits, Is.Zero);

        var disposedTarget = new Control();
        _ = disposedTarget.Handle;
        var disposed = new DispatchTerminal(new ConnectionInfo(), disposedTarget);
        int disposedExits = 0;
        disposed.Closed += _ => disposedExits++;
        Task.Run(() => disposed.OnConsoleProcessExited(0)).GetAwaiter().GetResult();
        disposedTarget.Dispose();
        Application.DoEvents();
        Assert.That(disposedExits, Is.Zero);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ReconnectUsesAnIndependentExitNotification()
    {
        using var oldTarget = new Control();
        using var newTarget = new Control();
        _ = oldTarget.Handle;
        _ = newTarget.Handle;
        var oldTerminal = new DispatchTerminal(new ConnectionInfo(), oldTarget);
        var newTerminal = new DispatchTerminal(new ConnectionInfo(), newTarget);
        int oldExits = 0;
        int newExits = 0;
        oldTerminal.Closed += _ => oldExits++;
        newTerminal.Closed += _ => newExits++;

        Task.Run(() => oldTerminal.OnConsoleProcessExited(0)).GetAwaiter().GetResult();
        oldTerminal.CancelExitNotification();
        Task.Run(() => newTerminal.OnConsoleProcessExited(0)).GetAwaiter().GetResult();
        PumpMessagesUntil(() => newExits == 1);

        Assert.That(oldExits, Is.Zero);
        Assert.That(newExits, Is.EqualTo(1));
    }

    private static void PumpMessagesUntil(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.That(condition(), Is.True, "The queued UI event did not arrive.");
    }
}
