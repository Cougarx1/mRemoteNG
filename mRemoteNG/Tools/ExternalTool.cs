using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using mRemoteNG.App;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Container;
using mRemoteNG.Messages;
using mRemoteNG.Resources.Language;

// ReSharper disable ArrangeAccessorOwnerBody

namespace mRemoteNG.Tools
{
    [SupportedOSPlatform("windows")]
    public class ExternalTool : INotifyPropertyChanged
    {
        private string _displayName = string.Empty; // Initialize to avoid CS8618
        private string _fileName = string.Empty; // Initialize to avoid CS8618
        private bool _waitForExit;
        private string _arguments = string.Empty; // Initialize to avoid CS8618
        private string _workingDir = string.Empty; // Initialize to avoid CS8618
        private bool _tryIntegrate;
        private bool _showOnToolbar = true;
        private bool _runElevated;

        #region Public Properties

        public string DisplayName
        {
            get => _displayName;
            set => SetField(ref _displayName, value, nameof(DisplayName));
        }

        public string FileName
        {
            get => _fileName;
            set => SetField(ref _fileName, value, nameof(FileName));
        }

        public bool WaitForExit
        {
            get => _waitForExit;
            set
            {
                // WaitForExit cannot be turned on when TryIntegrate is true
                if (TryIntegrate)
                    return;
                SetField(ref _waitForExit, value, nameof(WaitForExit));
            }
        }

        public string Arguments
        {
            get => _arguments;
            set => SetField(ref _arguments, value, nameof(Arguments));
        }

        public string WorkingDir
        {
            get => _workingDir;
            set => SetField(ref _workingDir, value, nameof(WorkingDir));
        }

        public bool TryIntegrate
        {
            get => _tryIntegrate;
            set
            {
                // WaitForExit cannot be turned on when TryIntegrate is true
                if (value)
                    WaitForExit = false;
                SetField(ref _tryIntegrate, value, nameof(TryIntegrate));
            }
        }

        public bool ShowOnToolbar
        {
            get => _showOnToolbar;
            set => SetField(ref _showOnToolbar, value, nameof(ShowOnToolbar));
        }

        public bool RunElevated
        {
            get => _runElevated;
            set => SetField(ref _runElevated, value, nameof(RunElevated));
        }

        public ConnectionInfo ConnectionInfo { get; set; } = new ConnectionInfo(); // Initialize to avoid CS8618

        public Icon Icon => File.Exists(FileName) ? MiscTools.GetIconFromFile(FileName) ?? Properties.Resources.mRemoteNG_Icon : Properties.Resources.mRemoteNG_Icon;

        public Image Image => Icon?.ToBitmap() ?? Properties.Resources.mRemoteNG_Icon.ToBitmap();

        #endregion

        public ExternalTool(string displayName = "",
                            string fileName = "",
                            string arguments = "",
                            string workingDir = "",
                            bool runElevated = false)
        {
            DisplayName = displayName;
            FileName = fileName;
            Arguments = arguments;
            WorkingDir = workingDir;
            RunElevated = runElevated;
        }

        public void Start(ConnectionInfo startConnectionInfo = null!)
        {
            try
            {
                if (string.IsNullOrEmpty(FileName))
                {
                    Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg, "ExternalApp.Start() failed: FileName cannot be blank.");
                    return;
                }

                ConnectionInfo = startConnectionInfo ?? new ConnectionInfo(); // Ensure ConnectionInfo is not null
                if (startConnectionInfo is ContainerInfo container)
                {
                    container.Children.ForEach(Start);
                    return;
                }

                if (TryIntegrate)
                    StartIntegrated();
                else
                    StartExternalProcess();
            }
            catch (Exception ex)
            {
                if (ex is ArgumentException && IsUserFacingLaunchRefusal(ex.Message))
                    Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                        "ExternalApp.Start() failed." + Environment.NewLine + ex.Message);
                else
                    Runtime.MessageCollector.AddExceptionMessage("ExternalApp.Start() failed.", ex);
            }
        }

        private static bool IsUserFacingLaunchRefusal(string message) =>
            message.Equals(Language.ExternalToolUnsafeShellValue, StringComparison.Ordinal) ||
            message.Equals(Language.ExternalToolMissingShellValue, StringComparison.Ordinal) ||
            message.Equals(Language.ExternalToolAmbiguousExecutablePath, StringComparison.Ordinal) ||
            message.Equals(Language.ExternalToolQuotedExecutablePath, StringComparison.Ordinal);

        private void StartExternalProcess()
        {
            using Process process = new();
            SetProcessProperties(process, ConnectionInfo);
            StartProcess(process);

            if (WaitForExit)
            {
                process.WaitForExit();
            }
        }

        protected virtual void StartProcess(Process process) => process.Start();

        internal static void ValidateExecutableSpelling(string fileName)
        {
            // Process launch can trim boundary Unicode whitespace, and Win32 can
            // strip trailing dots. Reject either ambiguity before classifying or
            // launching, using the full Trim whitespace set rather than a list.
            if (fileName != fileName.Trim() || fileName.EndsWith('.'))
                throw new ArgumentException(Language.ExternalToolAmbiguousExecutablePath);
            // Process launch interprets quotes as syntax, while basename/extension
            // classification sees them literally. Reject them in the expanded name.
            if (fileName.Contains('"'))
                throw new ArgumentException(Language.ExternalToolQuotedExecutablePath);
        }

        internal static string ResolveExecutable(string fileName)
        {
            ValidateExecutableSpelling(fileName);
            if (Path.HasExtension(fileName)) return fileName;
            // Pin an extensionless target to the file we classify, including batch
            // wrappers found through PATHEXT. Never classify one file and run another.
            var directories = new List<string> { AppContext.BaseDirectory, Environment.CurrentDirectory,
                Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) };
            directories.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
            var extensions = new List<string> { ".exe" };
            extensions.AddRange((Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.BAT;.CMD").Split(';'));
            foreach (var directory in directories)
            foreach (var extension in extensions)
            {
                if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(extension)) continue;
                var candidate = Path.Combine(directory.Trim('"'), fileName + extension);
                if (File.Exists(candidate))
                {
                    ValidateExecutableSpelling(candidate);
                    return Path.GetFullPath(candidate);
                }
            }
            return fileName;
        }

        internal static bool IsCommandShell(string fileName)
        {
            var name = Path.GetFileName(fileName);
            var extension = Path.GetExtension(fileName);
            return name.Equals("cmd", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals(Environment.GetEnvironmentVariable("ComSpec"), StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".bat", StringComparison.OrdinalIgnoreCase);
        }

        private void SetProcessProperties(Process process, ConnectionInfo startConnectionInfo)
        {
            ExternalToolArgumentParser argParser = new(startConnectionInfo);
            var literalParser = new ExternalToolArgumentParser(startConnectionInfo, escapeReplacements: false);
            string parsedFileName = ResolveExecutable(literalParser.ParseArguments(FileName));
            bool isCommandShell = IsCommandShell(parsedFileName);
            var directArgumentParser = new ExternalToolArgumentParser(startConnectionInfo,
                escapeReplacements: false, rejectShellMetacharacters: isCommandShell);
            
            // Validate the executable path to prevent command injection
            PathValidator.ValidateExecutablePathOrThrow(parsedFileName, nameof(FileName));
            
            // When RunElevated is true, we must use UseShellExecute = true for the "runas" verb
            // When false, we use UseShellExecute = false for better security with ArgumentList
            process.StartInfo.UseShellExecute = RunElevated;
            process.StartInfo.FileName = parsedFileName;
            
            if (RunElevated)
            {
                // ShellExecute's runas verb requires a command-line string. A
                // shell target keeps its configured command-language template,
                // but each substitution is checked and serialized in one pass.
                if (isCommandShell)
                {
                    process.StartInfo.Arguments = new ExternalToolArgumentParser(startConnectionInfo,
                        escapeReplacements: true, rejectShellMetacharacters: true)
                        .ParseArguments(Arguments);
                }
                else
                {
                    // Parse the configured argv template before substitution.
                    // A connection value cannot become another elevated operand.
                    List<string> serialized = new();
                    foreach (var operand in IntegratedArgumentTemplate.Parse(Arguments))
                    {
                        string value = literalParser.ParseArguments(operand.Text);
                        if (value.Length != 0 || operand.PreserveEmpty)
                            serialized.Add(SerializeWindowsArgument(value));
                    }
                    process.StartInfo.Arguments = string.Join(" ", serialized);
                }
                process.StartInfo.Verb = "runas";
            }
            else
            {
                // Split the template first so substituted values cannot create new
                // arguments. ArgumentList performs process-level quoting for us.
                foreach (var argumentTemplate in SplitCommandLineArguments(Arguments))
                {
                    var argument = directArgumentParser.ParseArguments(argumentTemplate);
                    // Empty variable-only tokens were omitted by the legacy parser.
                    // Literal prefixes/suffixes survive; expanded values are never split.
                    if (argument.Length != 0) process.StartInfo.ArgumentList.Add(argument);
                }
            }
            
            if (WorkingDir != "") 
            {
                string parsedWorkingDir = argParser.ParseArguments(WorkingDir);
                PathValidator.ValidatePathOrThrow(parsedWorkingDir, nameof(WorkingDir));
                process.StartInfo.WorkingDirectory = parsedWorkingDir;
            }
        }

        // ShellExecute accepts one argument string even for an ordinary .exe.
        // Quote already-separated operands only when Windows argv requires it.
        // Keep the raw spelling of simple switches for tools that inspect their
        // command line; quote characters supplied by a connection remain data.
        private static string SerializeWindowsArgument(string value)
        {
            if (value.IndexOf('\0') >= 0)
                throw new ArgumentException("External tool argument contains a null character.");

            if (value.Length > 0)
            {
                bool needsQuoting = false;
                foreach (char character in value)
                {
                    if (!char.IsWhiteSpace(character) && character != '"') continue;
                    needsQuoting = true;
                    break;
                }
                if (!needsQuoting) return value;
            }

            StringBuilder result = new();
            result.Append('"');
            int backslashes = 0;
            foreach (char character in value)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }

                if (character == '"')
                {
                    result.Append('\\', backslashes * 2 + 1);
                    result.Append('"');
                }
                else
                {
                    result.Append('\\', backslashes);
                    result.Append(character);
                }
                backslashes = 0;
            }
            result.Append('\\', backslashes * 2);
            result.Append('"');
            return result.ToString();
        }
        
        /// <summary>
        /// Splits command line arguments respecting quotes
        /// </summary>
        private static List<string> SplitCommandLineArguments(string arguments)
        {
            List<string> result = new();
            if (string.IsNullOrWhiteSpace(arguments))
                return result;
            
            bool inQuotes = false;
            int startIndex = 0;
            
            for (int i = 0; i < arguments.Length; i++)
            {
                char c = arguments[i];
                
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (c == ' ' && !inQuotes)
                {
                    if (i > startIndex)
                    {
                        string arg = arguments.Substring(startIndex, i - startIndex).Trim();
                        // Remove surrounding quotes if present
                        if (arg.StartsWith("\"") && arg.EndsWith("\"") && arg.Length > 1)
                            arg = arg.Substring(1, arg.Length - 2);
                        if (!string.IsNullOrWhiteSpace(arg))
                            result.Add(arg);
                    }
                    startIndex = i + 1;
                }
            }
            
            // Add the last argument
            if (startIndex < arguments.Length)
            {
                string arg = arguments.Substring(startIndex).Trim();
                // Remove surrounding quotes if present
                if (arg.StartsWith("\"") && arg.EndsWith("\"") && arg.Length > 1)
                    arg = arg.Substring(1, arg.Length - 2);
                if (!string.IsNullOrWhiteSpace(arg))
                    result.Add(arg);
            }
            
            return result;
        }

        private void StartIntegrated()
        {
            try
            {
                ConnectionInfo newConnectionInfo = BuildConnectionInfoForIntegratedApp();
                Runtime.ConnectionInitiator.OpenConnection(newConnectionInfo);
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddExceptionMessage("ExternalApp.StartIntegrated() failed.", ex);
            }
        }

        private ConnectionInfo BuildConnectionInfoForIntegratedApp()
        {
            ConnectionInfo newConnectionInfo = GetAppropriateInstanceOfConnectionInfo();
            SetConnectionInfoFields(newConnectionInfo);
            return newConnectionInfo;
        }

        private ConnectionInfo GetAppropriateInstanceOfConnectionInfo()
        {
            ConnectionInfo newConnectionInfo = ConnectionInfo == null ? new ConnectionInfo() : ConnectionInfo.Clone();
            return newConnectionInfo;
        }

        private void SetConnectionInfoFields(ConnectionInfo newConnectionInfo)
        {
            newConnectionInfo.Protocol = ProtocolType.IntApp;
            newConnectionInfo.ExtApp = DisplayName;
            newConnectionInfo.Name = DisplayName;
            newConnectionInfo.Panel = Language._Tools;
        }

        public event PropertyChangedEventHandler? PropertyChanged = delegate { }; // Updated to match nullability

        protected virtual void RaisePropertyChangedEvent(object sender, string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetField<T>(ref T field, T value, string propertyName)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            RaisePropertyChangedEvent(this, propertyName);
            return true;
        }
    }
}
