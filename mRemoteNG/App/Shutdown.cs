using mRemoteNG.Tools;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using mRemoteNG.Config.Connections;
using mRemoteNG.Connection;
using mRemoteNG.Config.Putty;
using mRemoteNG.Properties;
using mRemoteNG.UI.Controls;
using mRemoteNG.UI.Forms;
using mRemoteNG.UI.TaskDialog;
using mRemoteNG.Resources.Language;
using System.Runtime.Versioning;

// ReSharper disable ArrangeAccessorOwnerBody

namespace mRemoteNG.App
{
    [SupportedOSPlatform("windows")]
    public static class Shutdown
    {
        private static string? _updateFilePath;
        internal static bool ExitRequested { get; private set; }
        private static readonly TimeSpan PendingSaveWait = TimeSpan.FromSeconds(15);

        private static bool UpdatePending
        {
            get { return !string.IsNullOrEmpty(_updateFilePath); }
        }

        public static void Quit(string? updateFilePath = null)
        {
            _updateFilePath = updateFilePath;
            ExitRequested = true;
            try
            {
                FrmMain.Default.Close();
            }
            finally
            {
                if (!FrmMain.Default.IsDisposed)
                {
                    Runtime.ConnectionsService?.CancelExitPreparation();
                    CancelPendingExit();
                }
            }
        }

        internal static void CancelPendingExit()
        {
            _updateFilePath = null;
            ExitRequested = false;
        }

        internal static void CompleteAcceptedExit()
        {
            ProgramRoot.CloseSingletonInstanceMutex();
            StartUpdate();
            CancelPendingExit();
        }

        /// <summary>
        /// Resolve connection persistence before any window is closed. The save
        /// service's exit barrier prevents an older OnEdit write from racing the
        /// final save and gives each attempted save a bounded completion wait.
        /// </summary>
        internal static bool TryPrepareConnectionExit(FrmMain owner)
        {
            while (!Runtime.ConnectionsService.WaitForPendingSaves(PendingSaveWait))
            {
                int pendingChoice = CTaskDialog.ShowCommandBox(owner,
                    Application.ProductName, "A connection save is still in progress",
                    "The application has not finished writing the connection source. Stay open or wait another 15 seconds.",
                    "Stay open|Wait another 15 seconds|Export recovery copy and stay open", true);
                if (pendingChoice == 2) TryExportRecoveryCopy(owner);
                if (pendingChoice != 1)
                    return false;
            }

            ConnectionsBackupFrequencyEnum policy =
                (ConnectionsBackupFrequencyEnum)Properties.OptionsBackupPage.Default.SaveConnectionsFrequency;
            // A previously saved live session can leave Connected=true in the
            // source even when no durable configuration property is dirty.
            bool hasLiveConnections = owner.HasOpenConnections;
            bool hasPersistedConnectedState = Runtime.ConnectionsService.HasPersistedConnectedState;
            // A live session alone is not an unsaved configuration change.
            // Under Never or a periodic policy that is not due, asking to
            // discard it would change the selected save policy's semantics.
            bool unsaved = RequiresExplicitExitDecision(
                Runtime.ConnectionsService.HasUnsavedChanges, hasPersistedConnectedState);
            DateTime last = Runtime.ConnectionsService.UsingDatabase
                ? Runtime.ConnectionsService.LastSqlUpdate
                : Runtime.ConnectionsService.LastFileUpdate;
            bool scheduledSave = ShouldAutomaticallySave(policy, DateTime.UtcNow,
                last.ToUniversalTime(), Runtime.ConnectionsService.HasUnsavedChanges,
                hasLiveConnections, hasPersistedConnectedState);

            if (scheduledSave)
            {
                bool forceFull = policy != ConnectionsBackupFrequencyEnum.OnEdit;
                ConnectionSaveResult outcome = Runtime.ConnectionsService.SaveConnectionsForExit(forceFull);
                if (SaveCompleted(outcome))
                    return true;
                return ResolveUnsavedExit(owner, outcome, forceFull);
            }

            if (!unsaved)
                return true;

            // Never and not-yet-due periodic policies require an explicit choice.
            return ResolveUnsavedExit(owner, null, forceFull: false);
        }

        internal static bool ShouldAutomaticallySave(ConnectionsBackupFrequencyEnum policy,
            DateTime nowUtc, DateTime lastSavedUtc, bool hasUnsavedChanges,
            bool hasLiveConnections, bool hasPersistedConnectedState)
        {
            if (policy == ConnectionsBackupFrequencyEnum.OnExit)
                return true;
            if (policy == ConnectionsBackupFrequencyEnum.OnEdit)
                return hasUnsavedChanges || hasLiveConnections || hasPersistedConnectedState;

            int days = policy switch
            {
                ConnectionsBackupFrequencyEnum.Daily => 1,
                ConnectionsBackupFrequencyEnum.Weekly => 7,
                _ => 0
            };
            return days > 0 && nowUtc >= lastSavedUtc.AddDays(days);
        }

        internal static bool RequiresExplicitExitDecision(bool hasUnsavedChanges,
            bool hasPersistedConnectedState)
        {
            return hasUnsavedChanges || hasPersistedConnectedState;
        }

        private static bool SaveCompleted(ConnectionSaveResult outcome)
        {
            if (Runtime.ConnectionsService.HasUnsavedChanges ||
                Runtime.ConnectionsService.HasPersistedConnectedState)
                return false;
            return outcome == ConnectionSaveResult.DurableSaved ||
                   outcome == ConnectionSaveResult.LocalPropertiesSaved;
        }

        private static bool ResolveUnsavedExit(FrmMain owner, ConnectionSaveResult? initialOutcome,
                                                bool forceFull)
        {
            ConnectionSaveResult? outcome = initialOutcome;
            while (true)
            {
                if (outcome == ConnectionSaveResult.Pending)
                {
                    int pendingChoice = CTaskDialog.ShowCommandBox(owner,
                        Application.ProductName, "The connection save is unfinished",
                        "Stay open or wait another 15 seconds for the in-progress write. Exiting while it is unfinished is unavailable.",
                        "Stay open|Wait another 15 seconds|Export recovery copy and stay open", true);
                    if (pendingChoice == 2) TryExportRecoveryCopy(owner);
                    if (pendingChoice != 1)
                        return false;
                    if (!Runtime.ConnectionsService.WaitForPendingSaves(PendingSaveWait))
                        continue;
                    outcome = Runtime.ConnectionsService.SaveConnectionsForExit(forceFull);
                    if (SaveCompleted(outcome.Value))
                        return true;
                    continue;
                }

                string instruction = outcome switch
                {
                    ConnectionSaveResult.Rejected => "The connection source refused the save",
                    ConnectionSaveResult.Failed => "The connection save failed",
                    ConnectionSaveResult.LocalPropertiesSaved => "Only local connection properties were saved",
                    _ => "Connection changes or session state are not saved"
                };
                string content = outcome == null
                    ? "Choose whether to save the changes now, export a separate recovery copy, stay open, or explicitly discard the changes. Your automatic save preference will not change."
                    : "Your in-memory changes remain available. Retry the source save, export a separate recovery copy, stay open, or explicitly discard the changes. A recovery copy does not save the original source.";
                if (outcome == ConnectionSaveResult.Rejected)
                    content = Runtime.ConnectionsService.SaveRefusalHint() + content;
                int choice = CTaskDialog.ShowCommandBox(owner, Application.ProductName,
                    instruction, content,
                    outcome == null
                        ? "Stay open|Save now|Export recovery copy|Exit and discard changes"
                        : "Stay open|Retry source save|Export recovery copy|Exit and discard changes",
                    true);
                switch (choice)
                {
                    case 1:
                        outcome = Runtime.ConnectionsService.SaveConnectionsForExit(forceFull);
                        if (SaveCompleted(outcome.Value))
                            return true;
                        break;
                    case 2:
                        ConnectionSaveResult? recoveryResult = TryExportRecoveryCopy(owner);
                        if (recoveryResult == null)
                            return false;
                        if (recoveryResult != ConnectionSaveResult.DurableSaved)
                            break;
                        int exportedChoice = CTaskDialog.ShowCommandBox(owner,
                            Application.ProductName, "Recovery copy saved",
                            "The separate XML recovery copy contains the current edits. The original connection source remains unsaved. Stay open, or explicitly exit without saving the original source.",
                            "Stay open|Exit without saving original", true);
                        if (exportedChoice == 1)
                            return true;
                        return false;
                    case 3:
                        int discardChoice = CTaskDialog.ShowCommandBox(owner,
                            Application.ProductName, "Discard unsaved changes and exit?",
                            "This will exit without saving the current edits or disconnected session state to the original connection source. Unsaved edits may not be recoverable.",
                            "Stay open|Discard and exit", true);
                        return discardChoice == 1;
                    default:
                        return false;
                }
            }
        }

        // Null means the user chose to stay or canceled the file picker.
        private static ConnectionSaveResult? TryExportRecoveryCopy(FrmMain owner)
        {
            using SaveFileDialog dialog = new()
            {
                Title = "Export a new recovery copy (may contain saved credentials)",
                Filter = "XML connection files (*.xml)|*.xml|All files (*.*)|*.*",
                DefaultExt = "xml",
                AddExtension = true,
                OverwritePrompt = false,
                RestoreDirectory = true,
                FileName = $"connections-recovery-{DateTime.UtcNow:yyyyMMdd-HHmmss}.xml"
            };
            if (dialog.ShowDialog(owner) != DialogResult.OK)
                return null;

            if (File.Exists(dialog.FileName) || Directory.Exists(dialog.FileName))
            {
                MessageBox.Show(owner, "Choose a new file name for the recovery copy. Existing files will not be overwritten.",
                    Application.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return ConnectionSaveResult.Failed;
            }

            try
            {
                string source = Runtime.ConnectionsService.ConnectionFileName;
                if (!string.IsNullOrWhiteSpace(source) &&
                    string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(source),
                        StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(owner, "Choose a separate path for the recovery copy. The original connection source will not be overwritten.",
                        Application.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return ConnectionSaveResult.Failed;
                }
                ConnectionSaveResult outcome = Runtime.ConnectionsService.ExportRecoveryCopy(dialog.FileName);
                while (outcome == ConnectionSaveResult.Pending)
                {
                    int pendingChoice = CTaskDialog.ShowCommandBox(owner,
                        Application.ProductName, "Recovery copy is still being written",
                        "The recovery copy has not completed. Stay in the application or wait another 15 seconds. Exit is unavailable while this write is pending.",
                        "Stay open|Wait another 15 seconds", true);
                    if (pendingChoice != 1)
                        return null;
                    outcome = Runtime.ConnectionsService.ExportRecoveryCopy(dialog.FileName);
                }
                if (outcome == ConnectionSaveResult.DurableSaved)
                    return outcome;
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector?.AddExceptionMessage("Exporting the connection recovery copy failed", ex);
            }
            MessageBox.Show(owner, "The recovery copy could not be saved. The edits remain available in memory.",
                Application.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return ConnectionSaveResult.Failed;
        }

        public static void Cleanup(Control quickConnectToolStrip,
                                   ExternalToolsToolStrip externalToolsToolStrip,
                                   MultiSshToolStrip multiSshToolStrip,
                                   FrmMain frmMain)
        {
            try
            {
                StopPuttySessionWatcher();
                DisposeNotificationAreaIcon();
                SaveSettings(quickConnectToolStrip, externalToolsToolStrip, multiSshToolStrip, frmMain);
                UnregisterBrowsers();
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddExceptionStackTrace(Language.SettingsCouldNotBeSavedOrTrayDispose, ex);
            }
        }

        private static void StopPuttySessionWatcher()
        {
            PuttySessionsManager.Instance.StopWatcher();
        }

        private static void DisposeNotificationAreaIcon()
        {
            if (Runtime.NotificationAreaIcon != null && Runtime.NotificationAreaIcon.Disposed == false)
                Runtime.NotificationAreaIcon.Dispose();
        }

        private static void SaveSettings(Control quickConnectToolStrip,
                                         ExternalToolsToolStrip externalToolsToolStrip,
                                         MultiSshToolStrip multiSshToolStrip,
                                         FrmMain frmMain)
        {
            Config.Settings.SettingsSaver.SaveSettings(quickConnectToolStrip, externalToolsToolStrip, multiSshToolStrip,
                                                       frmMain);
        }

        private static void UnregisterBrowsers()
        {
            IeBrowserEmulation.Unregister();
        }

        public static void StartUpdate()
        {
            try
            {
                RunUpdateFile();
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddExceptionStackTrace("The update could not be started.", ex);
            }
        }

        private static void RunUpdateFile()
        {
            if (UpdatePending && !string.IsNullOrEmpty(_updateFilePath))
            {
                // Validate the update file path to prevent command injection
                Tools.PathValidator.ValidateExecutablePathOrThrow(_updateFilePath, nameof(_updateFilePath));
                Process.Start(new ProcessStartInfo(_updateFilePath) { UseShellExecute = true });
            }
        }
    }
}
