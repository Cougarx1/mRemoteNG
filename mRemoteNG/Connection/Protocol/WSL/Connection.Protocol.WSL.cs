using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Windows.Forms;
using mRemoteNG.App;
using mRemoteNG.Messages;
using mRemoteNG.Resources.Language;

namespace mRemoteNG.Connection.Protocol.WSL
{
    [SupportedOSPlatform("windows")]
    public class ProtocolWSL(ConnectionInfo connectionInfo) : ProtocolBase
    {
        #region Private Fields

        private const string WslExe = @"C:\Windows\System32\wsl.exe";
        private IntPtr _handle;
        private readonly ConnectionInfo _connectionInfo = connectionInfo;
        private ConsoleControl.ConsoleControl _consoleControl;

        #endregion

        #region Public Methods

        public override bool Connect()
        {
            try
            {
                var startInfo = BuildStartInfo(_connectionInfo);
                // Check if WSL is installed
                if (!IsWslInstalled())
                {
                    Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, 
                        "WSL is not installed on this system. Please install WSL to use this protocol.", true);
                    return false;
                }

                Runtime.MessageCollector?.AddMessage(MessageClass.InformationMsg, 
                    "Attempting to start WSL session.", true);

                _consoleControl = new ConsoleControl.ConsoleControl
                {
                    Dock = DockStyle.Fill,
                    BackColor = ColorTranslator.FromHtml("#300A24"), // Ubuntu terminal color
                    ForeColor = Color.White,
                    IsInputEnabled = true,
                    Padding = new Padding(0, 20, 0, 0)
                };

                StartConsoleProcess(startInfo);

                while (!_consoleControl.IsHandleCreated) break;
                _handle = _consoleControl.Handle;
                NativeMethods.SetParent(_handle, InterfaceControl.Handle);

                Resize(this, new EventArgs());
                base.Connect();
                return true;
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector?.AddExceptionMessage(Language.ConnectionFailed, ex);
                return false;
            }
        }

        protected virtual void StartConsoleProcess(ProcessStartInfo startInfo) => _consoleControl.StartProcess(startInfo);

        protected virtual bool IsWslInstalled()
        {
            try
            {
                // Check if wsl.exe exists
                if (!File.Exists(WslExe))
                {
                    return false;
                }

                // Additional check: Try to execute wsl.exe --status to verify it's properly installed
                // For now, just check if the file exists
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static ProcessStartInfo BuildStartInfo(ConnectionInfo connectionInfo)
        {
            var startInfo = new ProcessStartInfo { FileName = WslExe, UseShellExecute = false };

            // If a hostname is specified, treat it as a distribution name
            string distribution = connectionInfo.Hostname ?? string.Empty;
            if (distribution.Length != 0 && !distribution.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                ValidateOperand(distribution, "WSL distribution name is invalid.");
                startInfo.ArgumentList.Add("-d");
                startInfo.ArgumentList.Add(distribution);
            }

            string user = connectionInfo.Username ?? string.Empty;
            if (user.Length != 0)
            {
                ValidateOperand(user, "WSL username is invalid.");
                startInfo.ArgumentList.Add("-u");
                startInfo.ArgumentList.Add(user);
            }

            return startInfo;
        }

        private static void ValidateOperand(string value, string error)
        {
            string firstNonSpace = value.TrimStart();
            if (firstNonSpace.Length == 0 || firstNonSpace[0] is '-' or '/' ||
                value.Any(c => char.IsControl(c) || c == '"'))
                throw new ArgumentException(error);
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
            Port = 0 // WSL doesn't use a traditional port
        }

        #endregion
    }
}
