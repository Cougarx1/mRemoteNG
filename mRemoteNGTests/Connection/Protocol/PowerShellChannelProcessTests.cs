using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using mRemoteNG.Connection.Protocol.PowerShell;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol;

// These tests use the production native pipe and child-handle code, with
// disposable PowerShell children that never invoke remoting or an endpoint.
public class PowerShellChannelProcessTests
{
    private const string PowerShellExecutable = @"C:\Program Files\PowerShell\7\pwsh.exe";
    private const string SyntheticPassword = "SYNTHETIC_ONLY";
    private static readonly string[] Messages = ["cancel", "retry", "failed", "limit"];

    private const string ExactChildScript = """
        $ErrorActionPreference = 'Stop'
        $name = [Environment]::GetEnvironmentVariable('MB02_SYNTHETIC_PIPE', 'Process')
        function Read-Exact([IO.Stream]$stream, [int]$count) {
            $buffer = [byte[]]::new($count)
            $offset = 0
            while ($offset -lt $count) {
                $read = $stream.Read($buffer, $offset, $count - $offset)
                if ($read -le 0) { throw 'Synthetic frame was truncated.' }
                $offset += $read
            }
            return ,$buffer
        }
        $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $name,
            [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::CurrentUserOnly)
        try {
            $pipe.Connect(10000)
            $hello = [byte[]]@(77,66,48,50,2,1,0,0,0,0,0,0)
            $pipe.Write($hello, 0, $hello.Length)
            $pipe.Flush()
            foreach ($expected in @(2,3,4)) {
                $header = Read-Exact $pipe 12
                if ($header[0] -ne 77 -or $header[1] -ne 66 -or
                    $header[2] -ne 48 -or $header[3] -ne 50 -or
                    $header[4] -ne 2 -or $header[5] -ne $expected -or
                    $header[6] -ne 0 -or $header[7] -ne 0) {
                    throw 'Synthetic frame order/header failed.'
                }
                $length = [BitConverter]::ToInt32($header, 8)
                if ($length -lt 0 -or $length -gt 65536) { throw 'Synthetic frame length failed.' }
                $data = Read-Exact $pipe $length
                if ($expected -eq 2 -and
                    ($length -lt 10 -or [BitConverter]::ToUInt16($data, 8) -ne 3)) {
                    throw 'Synthetic metadata failed.'
                }
                if ($expected -eq 4 -and $length -ne 28) {
                    throw 'Synthetic password frame length failed.'
                }
                [Array]::Clear($data, 0, $data.Length)
            }
            $ack = [byte[]]@(77,66,48,50,2,5,0,0,0,0,0,0)
            $pipe.Write($ack, 0, $ack.Length)
            $pipe.Flush()
            Start-Sleep -Milliseconds 400
            exit 0
        }
        finally { $pipe.Dispose() }
        """;

    private const string WrongPeerScript = """
        $ErrorActionPreference = 'Stop'
        $name = [Environment]::GetEnvironmentVariable('MB02_SYNTHETIC_PIPE', 'Process')
        $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $name,
            [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::CurrentUserOnly)
        try {
            $pipe.Connect(10000)
            try {
                $hello = [byte[]]@(77,66,48,50,2,1,0,0,0,0,0,0)
                $pipe.Write($hello, 0, $hello.Length)
                $pipe.Flush()
                $probe = [byte[]]::new(1)
                $received = $pipe.Read($probe, 0, 1)
                if ($received -eq 0) { exit 0 }
                exit 2
            }
            catch { exit 0 } # Broken pipe before any connection-data byte.
        }
        finally { $pipe.Dispose() }
        """;

    [Test]
    public async Task ExactHeldPowerShellChildReceivesTypedFramesAndAcknowledges()
    {
        RequirePowerShell();
        using var channel = new PowerShellCredentialChannel();
        using Process child = StartChild(ExactChildScript, channel.Name);
        try
        {
            channel.HoldChild(child);
            var payload = SyntheticPayload();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await channel.TransferAsync(payload, DateTime.UtcNow, deadline.Token);
            await child.WaitForExitAsync(deadline.Token);
            Assert.That(child.ExitCode, Is.Zero, ChildError(child));
        }
        finally { KillIfRunning(child); }
    }

    [Test]
    public async Task WrongSameUserPowerShellPeerReceivesNoCredentialFrame()
    {
        RequirePowerShell();
        using var channel = new PowerShellCredentialChannel();
        using Process heldChild = StartChild("Start-Sleep -Seconds 20", channel.Name);
        using Process wrongChild = StartChild(WrongPeerScript, channel.Name);
        try
        {
            channel.HoldChild(heldChild);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            bool rejected = false;
            try { await channel.TransferAsync(SyntheticPayload(), DateTime.UtcNow, deadline.Token); }
            catch (InvalidDataException) { rejected = true; }
            Assert.That(rejected, Is.True, "A non-held client must be rejected before the first data frame.");
            await wrongChild.WaitForExitAsync(deadline.Token);
            Assert.That(wrongChild.ExitCode, Is.Zero, ChildError(wrongChild));
        }
        finally
        {
            channel.StopChild();
            KillIfRunning(heldChild);
            KillIfRunning(wrongChild);
        }
    }

    [Test]
    public void StopChildReturnsVerifiedSignalForTheHeldPowerShellProcess()
    {
        RequirePowerShell();
        using var channel = new PowerShellCredentialChannel();
        using Process child = StartChild("Start-Sleep -Seconds 20", channel.Name);
        try
        {
            channel.HoldChild(child);
            Assert.That(channel.StopChild(), Is.True);
            Assert.That(WaitForSingleObject(child.Handle, 0), Is.Zero,
                "The exact held child process handle must be signaled before StopChild reports success.");
        }
        finally { KillIfRunning(child); }
    }

    private static PowerShellConnectionPayload SyntheticPayload() =>
        new("synthetic.invalid", @"SYNTHETIC\tester", SyntheticPassword, Messages);

    private static Process StartChild(string script, string pipeName)
    {
        var start = new ProcessStartInfo(PowerShellExecutable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        start.Environment["MB02_SYNTHETIC_PIPE"] = pipeName;
        Assert.That(start.Arguments, Is.Empty);
        Assert.That(string.Join(" ", start.ArgumentList), Does.Not.Contain(SyntheticPassword));
        return Process.Start(start) ?? throw new AssertionException("Synthetic PowerShell child did not start.");
    }

    private static void RequirePowerShell()
    {
        if (!File.Exists(PowerShellExecutable))
            Assert.Ignore("PowerShell 7 is not installed at the application's fixed path.");
    }

    private static void KillIfRunning(Process child)
    {
        try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    private static string ChildError(Process child) =>
        child.HasExited ? child.StandardError.ReadToEnd() : "Synthetic child is still running.";

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
}
