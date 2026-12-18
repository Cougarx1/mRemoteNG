using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ConsoleControlAPI;
using mRemoteNG.App;
using mRemoteNG.Messages;
using mRemoteNG.Resources.Language;

namespace mRemoteNG.Connection.Protocol.PowerShell
{
    internal sealed class PowerShellReconnectException(string message) : InvalidOperationException(message) { }

    [SupportedOSPlatform("windows")]
    public class ProtocolPowerShell(ConnectionInfo connectionInfo) : ProtocolBase
    {
        private const string PowerShellPath = @"C:\Program Files\PowerShell\7\pwsh.exe";
        private const string PipeEnvironmentName = "MREMOTE_POWERSHELL_PIPE";
        private const string ParentEnvironmentName = "MREMOTE_POWERSHELL_PARENT_PID";
        private const string BootstrapResourceName =
            "mRemoteNG.Connection.Protocol.PowerShell.PowerShellCredentialBootstrap.ps1";
        // Updated only with a reviewed, exact embedded bootstrap resource.
        internal const string BootstrapSha256 = "4F5F17F398137FE927B6129EAA4ADD6BC8C1B65B1C35CA7043F85EEDC763A8F8";
        private const string ChannelFailureMessage = "PowerShell connection channel failed; the tab is closing.";
        private const string MissingPowerShellMessage = "PowerShell 7 is unavailable at the required application path.";
        private const string StopFailureMessage = "PowerShell child termination could not be verified; review the process before reconnecting.";

        private sealed class Attempt(int generation)
        {
            internal readonly int Generation = generation;
            internal readonly object Gate = new();
            internal ConsoleControl.ConsoleControl? Console;
            internal Process? StartedProcess;
            internal ProcessEventHandler? ExitHandler;
            internal PowerShellCredentialChannel? Channel;
            internal bool Remote;
            internal CancellationTokenSource? Cancellation;
            internal int State;
            internal int Disposed;
            internal int Notified;
            internal int Connected;
            internal int Acknowledged;
            internal int CloseIssued;
            internal int StopSucceeded;
            internal readonly ManualResetEventSlim CleanupCompleted = new(false);
            internal readonly ManualResetEventSlim ClosedCompleted = new(false);
        }

        private readonly ConnectionInfo _connectionInfo = connectionInfo;
        private readonly object _lifecycleGate = new();
        private Attempt? _currentAttempt;
        private IntPtr _handle;
        private int _connectionGeneration;

        public override bool Connect()
        {
            Attempt attempt;
            lock (_lifecycleGate)
            {
                // ConnectionInitiator creates a new protocol object for each
                // open/reconnect. Reusing one object could let an earlier
                // ProtocolBase.CloseBG dispose a later Control, so fail closed.
                if (_currentAttempt != null) return false;
                attempt = new Attempt(++_connectionGeneration);
                _currentAttempt = attempt;
                // Added after ConnectionWindow/ConnectionInitiator handlers so
                // completion means their Closed bookkeeping has run.
                Closed += _ => attempt.ClosedCompleted.Set();
            }
            try
            {
                Control = null!;

                Runtime.MessageCollector?.AddMessage(MessageClass.InformationMsg,
                    "Attempting to start remote PowerShell session.", true);
                if (!File.Exists(PowerShellPath))
                    throw new FileNotFoundException("PowerShell 7 is unavailable.");

                // The local predicate and raw remote host remain the legacy
                // contract. Port is intentionally not consumed by this patch.
                string host = _connectionInfo.Hostname ?? string.Empty;
                string localName = host.Trim().ToLower();
                bool local = localName == string.Empty || localName.Equals("localhost");
                string user = string.IsNullOrEmpty(_connectionInfo.Domain)
                    ? _connectionInfo.Username ?? string.Empty
                    : $"{_connectionInfo.Domain}\\{_connectionInfo.Username}";

                PowerShellConnectionPayload? payload = null;
                if (!local)
                {
                    payload = new PowerShellConnectionPayload(host, user, _connectionInfo.Password ?? string.Empty,
                    [Language.PsCanceled, Language.PsConnectionFailed, Language.PsFailed, Language.PsLoginAttempts]);
                    PowerShellCredentialChannel.ValidatePayload(payload);
                }
                attempt.Remote = !local;

                Process child;
                DateTime childStartUtc;
                // Close and process-exit cleanup cannot consume an attempt
                // midway through publishing its pipe, console or child handle.
                lock (attempt.Gate)
                {
                    if (attempt.State != 0 || attempt.Disposed != 0)
                        throw new InvalidOperationException("PowerShell attempt was closed during setup.");
                    attempt.Channel = new PowerShellCredentialChannel(createPipe: !local);
                    if (!local)
                        attempt.Cancellation = new CancellationTokenSource();
                    ProcessStartInfo startInfo = BuildStartInfo(local, local ? null : attempt.Channel.Name,
                        local ? null : GetVerifiedBootstrap());
                    attempt.Console = new ConsoleControl.ConsoleControl
                    {
                        Dock = DockStyle.Fill,
                        BackColor = ColorTranslator.FromHtml("#012456"),
                        ForeColor = Color.White,
                        IsInputEnabled = true,
                        Padding = new Padding(0, 20, 0, 0)
                    };
                    Control = attempt.Console;
                    // Do not run cleanup inline on a backend exit callback
                    // while StartProcess is still establishing its own state.
                    attempt.ExitHandler = (_, _) => _ = Task.Run(() => OnConsoleProcessExited(attempt));
                    attempt.Console.ProcessInterface.OnProcessExit += attempt.ExitHandler;
                    attempt.Console.CreateControl();
                    _ = attempt.Console.Handle;
                    childStartUtc = DateTime.UtcNow;
                    attempt.Console.StartProcess(startInfo);

                    // ConsoleControl may swallow a Start failure. In remote mode
                    // a live duplicated handle is required before pipe admission.
                    child = attempt.Console.ProcessInterface.Process ??
                        throw new InvalidOperationException("PowerShell did not start.");
                    attempt.StartedProcess = child;
                    if (child.Id <= 0 || child.HasExited)
                        throw new InvalidOperationException("PowerShell child exited during startup.");
                    attempt.Channel.HoldChild(child);
                    if (attempt.State != 0)
                        throw new InvalidOperationException("PowerShell child exited during startup.");
                }

                _handle = attempt.Console.Handle;
                NativeMethods.SetParent(_handle, InterfaceControl.Handle);
                Resize(this, EventArgs.Empty);
                if (!base.Connect())
                    throw new InvalidOperationException("PowerShell connection tab was not accepted.");
                Interlocked.Exchange(ref attempt.Connected, 1);
                if (Volatile.Read(ref attempt.State) != 0)
                    throw new InvalidOperationException("PowerShell child exited during connection setup.");

                if (payload != null)
                    _ = CompleteChannelAsync(attempt, payload, attempt.Channel!, childStartUtc,
                        attempt.Cancellation!.Token);
                if (child.HasExited) OnConsoleProcessExited(attempt);
                return true;
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref attempt.State, 1);
                bool stopped = StopAttempt(attempt);
                attempt.Console?.Dispose();
                if (IsCurrent(attempt)) Control = null!;
                if (!stopped)
                    Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, StopFailureMessage);
                NotifyFailureOnce(attempt, ex is FileNotFoundException ? MissingPowerShellMessage : ChannelFailureMessage);
                return false;
            }
        }

        internal static ProcessStartInfo BuildStartInfo(bool local, string? pipeName, string? encodedBootstrap)
        {
            var start = new ProcessStartInfo(PowerShellPath) { UseShellExecute = false };
            start.ArgumentList.Add("-NoExit");
            if (!local)
            {
                if (string.IsNullOrEmpty(pipeName) || string.IsNullOrEmpty(encodedBootstrap))
                    throw new ArgumentException("Remote PowerShell bootstrap was not prepared.");
                start.ArgumentList.Add("-EncodedCommand");
                start.ArgumentList.Add(encodedBootstrap);
                start.Environment[PipeEnvironmentName] = pipeName;
                start.Environment[ParentEnvironmentName] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
            }
            return start;
        }

        internal static string GetVerifiedBootstrap()
        {
            using Stream stream = typeof(ProtocolPowerShell).Assembly.GetManifestResourceStream(BootstrapResourceName)
                ?? throw new InvalidOperationException("Fixed PowerShell bootstrap is missing.");
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            byte[] source = copy.ToArray();
            try
            {
                string actualHash = Convert.ToHexString(SHA256.HashData(source));
                if (!actualHash.Equals(BootstrapSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Fixed PowerShell bootstrap identity changed.");
                // -EncodedCommand requires UTF-16LE even when the resource is
                // held as UTF-8 text. The decoded script is static in every run.
                string text = new UTF8Encoding(false, true).GetString(source);
                return Convert.ToBase64String(Encoding.Unicode.GetBytes(text));
            }
            finally { CryptographicOperations.ZeroMemory(source); }
        }

        private async Task CompleteChannelAsync(Attempt attempt, PowerShellConnectionPayload payload,
            PowerShellCredentialChannel channel, DateTime childStartUtc, CancellationToken cancellation)
        {
            try
            {
                await channel.TransferAsync(payload, childStartUtc, cancellation).ConfigureAwait(false);
                lock (_lifecycleGate)
                {
                    if (ReferenceEquals(_currentAttempt, attempt) && attempt.State == 0)
                        Volatile.Write(ref attempt.Acknowledged, 1);
                }
            }
            catch (OperationCanceledException) when (Volatile.Read(ref attempt.State) != 0)
            {
                // The owner closed this attempt; no second notification.
            }
            catch
            {
                FailAttempt(attempt);
            }
        }

        private void OnConsoleProcessExited(Attempt attempt)
        {
            bool failed;
            bool childError = false;
            lock (_lifecycleGate)
            {
                if (!ReferenceEquals(_currentAttempt, attempt) || attempt.State != 0) return;
                failed = attempt.Remote && attempt.Acknowledged == 0;
                if (!failed && attempt.Remote && attempt.Channel != null &&
                    attempt.Channel.TryGetExitCode(out uint exitCode) && exitCode is not (0 or 259))
                    childError = true;
                if (!failed) attempt.State = 1;
            }
            if (failed) { FailAttempt(attempt); return; }
            if (!StopAttempt(attempt))
                QueueFailureNotice(attempt);
            QueueTabClose(attempt, childError);
        }

        private void FailAttempt(Attempt attempt)
        {
            lock (_lifecycleGate)
            {
                if (!ReferenceEquals(_currentAttempt, attempt) || attempt.State != 0) return;
                attempt.State = 1;
            }
            if (!StopAttempt(attempt))
                QueueFailureNotice(attempt);
            QueueTabClose(attempt, failed: true);
        }

        private static void NotifyFailureOnce(Attempt attempt, string message = ChannelFailureMessage)
        {
            if (Interlocked.CompareExchange(ref attempt.Notified, 1, 0) != 0) return;
            // Do not log an exception: transport and PowerShell exceptions may
            // contain connection data, and their secret behavior is not proven.
            Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, message);
        }

        private bool IsCurrent(Attempt attempt)
        {
            lock (_lifecycleGate) return ReferenceEquals(_currentAttempt, attempt);
        }

        private void QueueTabClose(Attempt attempt, bool failed)
        {
            if (Volatile.Read(ref attempt.Connected) == 0) return;
            Control? target = attempt.Console;
            if (target == null || target.IsDisposed || target.Disposing || !target.IsHandleCreated) return;
            try
            {
                target.BeginInvoke((MethodInvoker)(() =>
                {
                    if (IsCurrent(attempt) &&
                        !target.IsDisposed && !target.Disposing)
                    {
                        if (failed) NotifyFailureOnce(attempt);
                        // ProtocolBase.Close performs both ClosedEvent
                        // bookkeeping and control/interface disposal. Calling
                        // Event_Closed alone would leave the owned control.
                        if (Interlocked.CompareExchange(ref attempt.CloseIssued, 1, 0) == 0)
                            base.Close();
                    }
                }));
            }
            catch (InvalidOperationException) { /* Tab is already closing. */ }
        }

        private void QueueFailureNotice(Attempt attempt, string message = StopFailureMessage)
        {
            Control? target = attempt.Console;
            if (target == null || target.IsDisposed || !target.IsHandleCreated) return;
            try
            {
                target.BeginInvoke((MethodInvoker)(() =>
                {
                    if (IsCurrent(attempt) && !target.IsDisposed)
                        Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, message);
                }));
            }
            catch (InvalidOperationException) { }
        }

        public override void Close()
        {
            Attempt? attempt;
            lock (_lifecycleGate)
            {
                attempt = _currentAttempt;
                if (attempt != null) attempt.State = 1;
            }
            if (!StopAttempt(attempt))
                Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, StopFailureMessage);
            IssueBaseClose(attempt);
        }

        // ConnectionWindow's single-tab reconnect used to close only the tab
        // and skip Protocol.Close. Finish this protocol's owned child and
        // bookkeeping synchronously before a replacement connection is opened.
        internal void CloseForReconnect()
        {
            Attempt? attempt;
            lock (_lifecycleGate)
            {
                attempt = _currentAttempt;
                if (attempt != null) attempt.State = 1;
            }
            bool stopped = StopAttempt(attempt);
            if (!stopped)
                throw new PowerShellReconnectException("PowerShell session could not be stopped. Reconnect was canceled.");
            if (attempt != null && Interlocked.CompareExchange(ref attempt.CloseIssued, 1, 0) != 0)
            {
                // Reconnect runs on the UI thread; waiting here could block
                // the queued tab-close callback. Refuse the replacement until
                // the previous Closed handlers have actually completed.
                if (!attempt.ClosedCompleted.IsSet)
                    throw new PowerShellReconnectException("PowerShell session is still closing. Retry reconnect after it closes.");
                return;
            }
            try
            {
                Event_Closed(this);
                attempt?.ClosedCompleted.Set();
            }
            finally
            {
                // The console was native-parented, not added to the managed
                // InterfaceControl collection, so tab disposal is insufficient.
                attempt?.Console?.Dispose();
            }
        }

        private void IssueBaseClose(Attempt? attempt)
        {
            if (attempt == null || Interlocked.CompareExchange(ref attempt.CloseIssued, 1, 0) == 0)
                base.Close();
        }

        private static bool StopAttempt(Attempt? attempt)
        {
            if (attempt == null) return true;
            PowerShellCredentialChannel? channel;
            ConsoleControl.ConsoleControl? console;
            Process? startedProcess;
            ProcessEventHandler? exitHandler;
            CancellationTokenSource? cancellation;
            lock (attempt.Gate)
            {
                if (attempt.Disposed != 0)
                {
                    if (!attempt.CleanupCompleted.Wait(TimeSpan.FromSeconds(5))) return false;
                    return Volatile.Read(ref attempt.StopSucceeded) != 0;
                }
                attempt.Disposed = 1;
                attempt.State = 1;
                channel = attempt.Channel;
                console = attempt.Console;
                startedProcess = attempt.StartedProcess;
                exitHandler = attempt.ExitHandler;
                cancellation = attempt.Cancellation;
            }
            bool stopped = false;
            try
            {
                cancellation?.Cancel();
                cancellation?.Dispose();
                bool heldChild = channel?.HasHeldChild ?? false;
                bool channelStopped = channel?.StopChild() ?? true;
                channel?.Dispose();
                if (console == null)
                {
                    stopped = channelStopped &&
                        (heldChild || startedProcess == null || StopStartedProcess(startedProcess));
                    return stopped;
                }
                if (exitHandler != null)
                {
                    try { console.ProcessInterface.OnProcessExit -= exitHandler; }
                    catch (ObjectDisposedException) { }
                }
                // Before HoldChild succeeds, the attempt-owned backend control
                // is the only safe process owner; stop through it on failure.
                bool backendStopped = true;
                if (!heldChild)
                {
                    backendStopped = StopStartedProcess(startedProcess);
                    if (!backendStopped)
                    {
                        try
                        {
                            if (console.IsProcessRunning) console.StopProcess();
                            backendStopped = startedProcess != null
                                ? StopStartedProcess(startedProcess)
                                : !console.IsProcessRunning;
                        }
                        catch (InvalidOperationException) { backendStopped = false; }
                        catch (Win32Exception) { backendStopped = false; }
                    }
                }
                stopped = channelStopped && backendStopped;
                return stopped;
            }
            catch
            {
                return false;
            }
            finally
            {
                // StopAttempt may be called concurrently from Close, process
                // exit and reconnect. Later callers wait for this exact result.
                Volatile.Write(ref attempt.StopSucceeded, stopped ? 1 : 0);
                attempt.CleanupCompleted.Set();
            }
        }

        private static bool StopStartedProcess(Process? process)
        {
            if (process == null) return false;
            try
            {
                if (!process.HasExited) process.Kill();
                return process.WaitForExit(2000);
            }
            catch (ObjectDisposedException) { return false; }
            catch (InvalidOperationException)
            {
                try { return process.HasExited; }
                catch (InvalidOperationException) { return false; }
            }
            catch (Win32Exception) { return false; }
        }

        public override void Focus()
        {
            try { NativeMethods.SetForegroundWindow(_handle); }
            catch { Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, Language.IntAppFocusFailed); }
        }

        protected override void Resize(object? sender, EventArgs e)
        {
            try
            {
                if (InterfaceControl.Size == Size.Empty) return;
                Rectangle rect = InterfaceControl.ClientRectangle;
                NativeMethods.MoveWindow(_handle,
                    rect.X - SystemInformation.FrameBorderSize.Width,
                    rect.Y - (SystemInformation.CaptionHeight + SystemInformation.FrameBorderSize.Height),
                    rect.Width + SystemInformation.FrameBorderSize.Width * 2,
                    rect.Height + SystemInformation.CaptionHeight + SystemInformation.FrameBorderSize.Height * 2, true);
            }
            catch { Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, Language.IntAppResizeFailed); }
        }

        public enum Defaults { Port = 5985 }
    }
}
