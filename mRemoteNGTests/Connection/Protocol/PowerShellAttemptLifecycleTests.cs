using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol.PowerShell;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol;

public class PowerShellAttemptLifecycleTests
{
    private static readonly Type AttemptType = typeof(ProtocolPowerShell).GetNestedType("Attempt", BindingFlags.NonPublic)!;
    private static readonly FieldInfo CurrentField = typeof(ProtocolPowerShell).GetField("_currentAttempt", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly MethodInfo StopMethod = typeof(ProtocolPowerShell).GetMethod("StopAttempt", BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly MethodInfo FailMethod = typeof(ProtocolPowerShell).GetMethod("FailAttempt", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static object NewAttempt(int generation) =>
        Activator.CreateInstance(AttemptType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null, args: [generation], culture: null)!;

    private static int Field(object attempt, string name) =>
        (int)AttemptType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(attempt)!;

    [Test]
    public async Task CloseDuringResourcePublicationWaitsThenDisposesExactlyThatAttempt()
    {
        object attempt = NewAttempt(1);
        object gate = AttemptType.GetField("Gate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(attempt)!;
        var channel = new PowerShellCredentialChannel();
        bool stopped = false;
        Task? close = null;
        Monitor.Enter(gate);
        try
        {
            close = Task.Run(() => { StopMethod.Invoke(null, [attempt]); stopped = true; });
            Thread.Sleep(40);
            Assert.That(stopped, Is.False, "Cleanup must wait for attempt resource publication.");
            AttemptType.GetField("Channel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                .SetValue(attempt, channel);
        }
        finally { Monitor.Exit(gate); }
        await close!;
        Assert.Multiple(() =>
        {
            Assert.That(Field(attempt, "Disposed"), Is.EqualTo(1));
            Assert.That(Field(attempt, "State"), Is.EqualTo(1));
            Assert.That(AttemptType.GetField("Channel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                .GetValue(attempt), Is.SameAs(channel));
        });
        Assert.Throws<ObjectDisposedException>(() => channel.HoldChild(System.Diagnostics.Process.GetCurrentProcess()));
    }

    [Test]
    public async Task StaleFailureCannotStopOrCloseAReplacementAttempt()
    {
        var protocol = new ProtocolPowerShell(new ConnectionInfo());
        object stale = NewAttempt(1);
        object current = NewAttempt(2);
        CurrentField.SetValue(protocol, current);
        await Task.WhenAll(Task.Run(() => FailMethod.Invoke(protocol, [stale])),
            Task.Run(() => StopMethod.Invoke(null, [stale])));
        Assert.Multiple(() =>
        {
            Assert.That(Field(current, "State"), Is.Zero);
            Assert.That(Field(current, "Disposed"), Is.Zero);
        });
    }

    [Test]
    public void ConcurrentCloseRaisesOneClosedEvent()
    {
        var protocol = new ProtocolPowerShell(new ConnectionInfo());
        CurrentField.SetValue(protocol, NewAttempt(1));
        int closedCount = 0;
        using var closed = new ManualResetEventSlim();
        protocol.Closed += _ => { Interlocked.Increment(ref closedCount); closed.Set(); };
        Parallel.Invoke(protocol.Close, protocol.Close, protocol.Close);
        Assert.That(closed.Wait(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(Volatile.Read(ref closedCount), Is.EqualTo(1));
    }

    [Test]
    public void ReconnectOnSameProtocolObjectIsRefusedBeforeLaunch()
    {
        var protocol = new ProtocolPowerShell(new ConnectionInfo());
        object original = NewAttempt(1);
        CurrentField.SetValue(protocol, original);
        Assert.That(protocol.Connect(), Is.False);
        Assert.Multiple(() =>
        {
            Assert.That(CurrentField.GetValue(protocol), Is.SameAs(original));
            Assert.That(Field(original, "State"), Is.Zero);
            Assert.That(Field(original, "Disposed"), Is.Zero);
        });
    }

    [Test]
    public void PowerShellReconnectClosesOwnedAttemptAndNotifiesSynchronouslyOnce()
    {
        var protocol = new ProtocolPowerShell(new ConnectionInfo());
        object attempt = NewAttempt(1);
        CurrentField.SetValue(protocol, attempt);
        int closedCount = 0;
        protocol.Closed += _ => closedCount++;
        protocol.CloseForReconnect();
        Assert.Multiple(() =>
        {
            Assert.That(closedCount, Is.EqualTo(1));
            Assert.That(Field(attempt, "State"), Is.EqualTo(1));
            Assert.That(Field(attempt, "Disposed"), Is.EqualTo(1));
        });
        protocol.Close();
        Assert.That(closedCount, Is.EqualTo(1));
    }

    [Test]
    public void ReconnectRefusesReplacementWhileEarlierAsynchronousCloseIsPending()
    {
        var protocol = new ProtocolPowerShell(new ConnectionInfo());
        object attempt = NewAttempt(1);
        CurrentField.SetValue(protocol, attempt);
        AttemptType.GetField("CloseIssued", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .SetValue(attempt, 1);
        var pending = Assert.Throws<PowerShellReconnectException>(() => protocol.CloseForReconnect());
        Assert.That(pending!.Message, Is.EqualTo("PowerShell session is still closing. Retry reconnect after it closes."));
        Assert.That(Field(attempt, "Disposed"), Is.EqualTo(1));
        var completed = (ManualResetEventSlim)AttemptType.GetField("ClosedCompleted",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(attempt)!;
        completed.Set();
        Assert.DoesNotThrow(() => protocol.CloseForReconnect());
    }

    [Test]
    public void UnverifiedChildStopRefusesReconnectWithoutClosedBookkeeping()
    {
        var protocol = new ProtocolPowerShell(new ConnectionInfo());
        object attempt = NewAttempt(1);
        CurrentField.SetValue(protocol, attempt);
        AttemptType.GetField("Disposed", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
            .SetValue(attempt, 1);
        var cleanup = (ManualResetEventSlim)AttemptType.GetField("CleanupCompleted",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(attempt)!;
        cleanup.Set();
        int closedCount = 0;
        protocol.Closed += _ => closedCount++;
        var stopFailure = Assert.Throws<PowerShellReconnectException>(() => protocol.CloseForReconnect());
        Assert.That(stopFailure!.Message, Is.EqualTo("PowerShell session could not be stopped. Reconnect was canceled."));
        Assert.That(closedCount, Is.Zero);
    }

    [Test]
    public void LocalCloseStopsTheExactHeldSyntheticChild()
    {
        RequirePowerShell();
        using var channel = new PowerShellCredentialChannel(createPipe: false);
        using Process child = StartSleepingChild();
        try
        {
            channel.HoldChild(child);
            var protocol = new ProtocolPowerShell(new ConnectionInfo());
            object attempt = NewAttempt(1);
            AttemptType.GetField("Channel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                .SetValue(attempt, channel);
            AttemptType.GetField("StartedProcess", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                .SetValue(attempt, child);
            CurrentField.SetValue(protocol, attempt);
            protocol.Close();
            Assert.That(child.WaitForExit(3000), Is.True);
            Assert.That(Field(attempt, "StopSucceeded"), Is.EqualTo(1));
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    [Test]
    public void PreHoldFailureStopsTheExactStartedSyntheticChild()
    {
        RequirePowerShell();
        using var channel = new PowerShellCredentialChannel();
        using Process child = StartSleepingChild();
        try
        {
            var protocol = new ProtocolPowerShell(new ConnectionInfo());
            object attempt = NewAttempt(1);
            AttemptType.GetField("Channel", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                .SetValue(attempt, channel);
            AttemptType.GetField("StartedProcess", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!
                .SetValue(attempt, child);
            CurrentField.SetValue(protocol, attempt);
            protocol.Close();
            Assert.That(child.WaitForExit(3000), Is.True);
            Assert.That(Field(attempt, "StopSucceeded"), Is.EqualTo(1));
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    private static void RequirePowerShell()
    {
        if (!File.Exists(@"C:\Program Files\PowerShell\7\pwsh.exe"))
            Assert.Ignore("PowerShell 7 is unavailable at the application's fixed path.");
    }

    private static Process StartSleepingChild()
    {
        var start = new ProcessStartInfo(@"C:\Program Files\PowerShell\7\pwsh.exe")
        { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("Start-Sleep -Seconds 20");
        return Process.Start(start) ?? throw new AssertionException("Synthetic PowerShell child did not start.");
    }
}
