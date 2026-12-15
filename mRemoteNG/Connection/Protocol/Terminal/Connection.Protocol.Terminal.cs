using System;
using System.Drawing;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.Versioning;
using System.Windows.Forms;
using mRemoteNG.App;
using mRemoteNG.Messages;
using mRemoteNG.Resources.Language;

namespace mRemoteNG.Connection.Protocol.Terminal
{
    [SupportedOSPlatform("windows")]
    public class ProtocolTerminal(ConnectionInfo connectionInfo) : ProtocolBase
    {
        #region Private Fields

        private IntPtr _handle;
        private readonly ConnectionInfo _connectionInfo = connectionInfo;
        private ConsoleControl.ConsoleControl _consoleControl;
        private ConsoleControlAPI.ProcessEventHandler? _processExitHandler;
        private int _connectionGeneration;
        // The generation and state share one atomic value so a stale callback
        // cannot cancel or deliver an event for a newer connection.
        private long _exitNotificationState;

        #endregion

        #region Public Methods

        public override bool Connect()
        {
            try
            {
                StopOwnedProcess();
                _consoleControl?.Dispose();
                _consoleControl = null!;
                Control = null!;
                int generation = Interlocked.Increment(ref _connectionGeneration);
                Interlocked.Exchange(ref _exitNotificationState, ExitState(generation, 0));
                Runtime.MessageCollector?.AddMessage(MessageClass.InformationMsg, "Attempting to start Terminal session.", true);

                var startInfo = BuildStartInfo(_connectionInfo, Environment.SystemDirectory, File.Exists,
                    ResolveUserAlias,
                    LoadManagedPolicy);
                _consoleControl = new ConsoleControl.ConsoleControl
                {
                    Dock = DockStyle.Fill,
                    BackColor = ColorTranslator.FromHtml("#012456"),
                    ForeColor = Color.White,
                    IsInputEnabled = true,
                    Padding = new Padding(0, 20, 0, 0)
                };

                Control = _consoleControl;
                _processExitHandler = (_, _) => OnConsoleProcessExited(generation);
                _consoleControl.ProcessInterface.OnProcessExit += _processExitHandler;
                _consoleControl.CreateControl();
                // BeginInvoke needs a handle even if this control is not yet visible.
                _ = _consoleControl.Handle;
                StartConsoleProcess(startInfo);
                // The backend creates Process before Start and swallows start errors.
                // After an immediate exit it can also clear Process before this
                // check, so the matching exit callback is independent start proof.
                if (!WasProcessStarted(StartedConsoleProcess) && !HasObservedExit(generation))
                    throw new InvalidOperationException(Language.TerminalStartFailed);

                CompleteConnection();
                if (!_consoleControl.IsProcessRunning)
                    OnConsoleProcessExited(generation);
                return true;
            }
            catch (Exception ex)
            {
                StopOwnedProcess();
                _consoleControl?.Dispose();
                _consoleControl = null!;
                Control = null!;
                Runtime.MessageCollector?.AddExceptionMessage(Language.ConnectionFailed, ex);
                return false;
            }
        }

        protected virtual void StartConsoleProcess(ProcessStartInfo startInfo) => _consoleControl.StartProcess(startInfo);

        internal virtual ManagedSshPolicy? LoadManagedPolicy() => ManagedSshPolicyLoader.LoadFromMachine();

        internal virtual RestrictedSshAlias? ResolveUserAlias(string host) =>
            RestrictedSshAliasResolver.ResolveFromUserConfig(host);

        protected int CurrentConnectionGeneration => Volatile.Read(ref _connectionGeneration);

        protected virtual Process? StartedConsoleProcess => _consoleControl.ProcessInterface.Process;

        protected virtual void CompleteConnection()
        {
            _handle = _consoleControl.Handle;
            NativeMethods.SetParent(_handle, InterfaceControl.Handle);
            Resize(this, new EventArgs());
            base.Connect();
        }

        private bool HasObservedExit(int generation)
        {
            long state = Interlocked.Read(ref _exitNotificationState);
            return state == ExitState(generation, 1) || state == ExitState(generation, 2);
        }

        internal static bool WasProcessStarted(Process? process)
        {
            if (process == null) return false;
            try
            {
                return process.Id > 0;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        internal static ProcessStartInfo BuildStartInfo(ConnectionInfo connectionInfo, string systemDirectory,
            Func<string, bool> executableExists, Func<string, RestrictedSshAlias?>? resolveAlias = null,
            Func<ManagedSshPolicy?>? loadManagedPolicy = null)
        {
            string host = connectionInfo.Hostname ?? string.Empty;
            if (string.IsNullOrWhiteSpace(host) || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                var local = new ProcessStartInfo
                {
                    FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? Path.Combine(systemDirectory, "cmd.exe"),
                    UseShellExecute = false
                };
                local.ArgumentList.Add("/K");
                return local;
            }

            if (!IsSafeSshHost(host))
                throw new ArgumentException(Language.TerminalInvalidHost);
            string user = connectionInfo.Username ?? string.Empty;
            if (user.Length != 0 && !IsSafeSshUser(user))
                throw new ArgumentException(Language.TerminalInvalidUser);
            int port = connectionInfo.Port;
            if (port < 0 || port > 65535)
                throw new ArgumentException(Language.TerminalInvalidPort);

            // Production supplies LoadFromMachine. The optional delegate keeps
            // no-start tests independent from the test machine's HKLM policy.
            ManagedSshPolicy? policy = loadManagedPolicy?.Invoke();
            RestrictedSshAlias? userAlias = resolveAlias?.Invoke(host);
            RestrictedSshAlias? managedAlias = null;
            if (policy != null)
            {
                if (resolveAlias == null) throw new ManagedSshPolicyException();
                policy.TryGetAlias(host, out managedAlias);
                if (userAlias != null && (managedAlias != null || !policy.AllowUserAliases))
                    throw new ManagedSshPolicyException();
                if (managedAlias == null && userAlias == null && !policy.AllowUserAliases &&
                    RestrictedSshAliasResolver.IsShortName(host))
                    throw new ManagedSshPolicyException();
            }
            RestrictedSshAlias? alias = managedAlias ?? userAlias;
            string target = alias?.HostName ?? host;
            if (!IsSafeSshHost(target))
                throw new ArgumentException(Language.TerminalInvalidAliasTarget);
            if (user.Length == 0) user = alias?.User ?? string.Empty;
            if (user.Length != 0 && !IsSafeSshUser(user))
                throw new ArgumentException(Language.TerminalInvalidAliasTarget);

            bool overridePort = port != 0 && (connectionInfo.OverrideAliasPort || port != 22);
            int selectedPort = overridePort ? port : alias?.Port ?? port;

            string sshPath = Path.Combine(systemDirectory, "OpenSSH", "ssh.exe");
            if (!executableExists(sshPath))
                throw new FileNotFoundException(Language.TerminalSshUnavailable);

            var remote = new ProcessStartInfo { FileName = sshPath, UseShellExecute = false };
            remote.ArgumentList.Add("-F");
            remote.ArgumentList.Add("none");
            if (policy != null)
            {
                foreach (var option in policy.Options)
                {
                    remote.ArgumentList.Add("-o");
                    remote.ArgumentList.Add($"{option.Key}={option.Value}");
                }
            }
            if (alias != null)
            {
                remote.ArgumentList.Add("-o");
                remote.ArgumentList.Add($"HostName={target}");
            }
            if (selectedPort != 0 && (selectedPort != 22 || overridePort))
            {
                remote.ArgumentList.Add("-p");
                remote.ArgumentList.Add(selectedPort.ToString(CultureInfo.InvariantCulture));
            }
            if (user.Length != 0)
            {
                remote.ArgumentList.Add("-l");
                remote.ArgumentList.Add(user);
            }
            remote.ArgumentList.Add(host);
            return remote;
        }

        internal static bool IsSafeSshHost(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value[0] == '-' ||
                value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return false;
            if (value.StartsWith('['))
                return value.EndsWith(']') && value.Contains(':') &&
                       value.Count(c => c == '%') <= 1 &&
                       value[1..^1].All(c => char.IsLetterOrDigit(c) || c is ':' or '.' or '%' or '-' or '_');
            return value.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or ':');
        }

        internal static bool IsSafeSshUser(string value) =>
            !string.IsNullOrWhiteSpace(value) &&
            !value.TrimStart().StartsWith('-') && !value.TrimStart().StartsWith('/') &&
            !value.Any(char.IsControl);

        protected virtual Control? ExitDispatchTarget => _consoleControl;

        private static long ExitState(int generation, int state) => ((long)generation << 2) | (uint)state;

        internal void OnConsoleProcessExited(int generation)
        {
            long active = ExitState(generation, 0);
            long queued = ExitState(generation, 1);
            if (Interlocked.CompareExchange(ref _exitNotificationState, queued, active) != active)
                return;

            Control? target = ExitDispatchTarget;
            if (target == null || target.IsDisposed || target.Disposing || !target.IsHandleCreated)
            {
                CancelQueuedExitNotification(generation);
                return;
            }

            try
            {
                target.BeginInvoke((MethodInvoker)(() =>
                {
                    if (target.IsDisposed || target.Disposing)
                    {
                        CancelQueuedExitNotification(generation);
                        return;
                    }

                    if (Interlocked.CompareExchange(ref _exitNotificationState,
                            ExitState(generation, 2), queued) == queued)
                        Event_Closed(this);
                }));
            }
            catch (InvalidOperationException)
            {
                CancelQueuedExitNotification(generation);
            }
        }

        public override void Close()
        {
            StopOwnedProcess();
            base.Close();
        }

        private void StopOwnedProcess()
        {
            CancelExitNotification();
            if (_consoleControl != null)
            {
                if (_processExitHandler != null)
                {
                    try
                    {
                        _consoleControl.ProcessInterface.OnProcessExit -= _processExitHandler;
                    }
                    catch (ObjectDisposedException)
                    {
                        // CloseBG may already have disposed the control.
                    }
                    _processExitHandler = null;
                }
                try
                {
                    if (_consoleControl.IsProcessRunning) _consoleControl.StopProcess();
                }
                catch (InvalidOperationException)
                {
                    // The child can exit, or the control can be disposed, during stop.
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, Language.TerminalStopFailed);
                }
            }
        }

        private void CancelQueuedExitNotification(int generation) =>
            Interlocked.CompareExchange(ref _exitNotificationState,
                ExitState(generation, 3), ExitState(generation, 1));

        internal void CancelExitNotification()
        {
            int generation = Volatile.Read(ref _connectionGeneration);
            Interlocked.Exchange(ref _exitNotificationState, ExitState(generation, 3));
        }

        public override void Focus()
        {
            try
            {
                NativeMethods.SetForegroundWindow(_handle);
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddExceptionMessage(Language.IntAppFocusFailed, ex);
            }
        }

        protected override void Resize(object? sender, EventArgs e)
        {
            try
            {
                if (InterfaceControl.Size == Size.Empty) return;
                // Use ClientRectangle to account for padding (for connection frame color)
                Rectangle clientRect = InterfaceControl.ClientRectangle;
                NativeMethods.MoveWindow(_handle, 
                                         clientRect.X - SystemInformation.FrameBorderSize.Width,
                                         clientRect.Y - (SystemInformation.CaptionHeight + SystemInformation.FrameBorderSize.Height),
                                         clientRect.Width + SystemInformation.FrameBorderSize.Width * 2,
                                         clientRect.Height + SystemInformation.CaptionHeight +
                                         SystemInformation.FrameBorderSize.Height * 2, true);
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddExceptionMessage(Language.IntAppResizeFailed, ex);
            }
        }

        #endregion

        #region Enumerations

        public enum Defaults
        {
            Port = 22
        }

        #endregion
    }
}
