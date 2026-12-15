using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using mRemoteNG.App;
using mRemoteNG.App.Info;
using mRemoteNG.Config;
using mRemoteNG.Config.Connections;
using mRemoteNG.Config.Connections.Multiuser;
using mRemoteNG.Config.DataProviders;
using mRemoteNG.Config.Putty;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Messages;
using mRemoteNG.Security;
using mRemoteNG.Tools;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;
using mRemoteNG.UI;
using mRemoteNG.Resources.Language;
using System.Runtime.Versioning;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;

namespace mRemoteNG.Connection
{
    public enum ConnectionSaveResult
    {
        DurableSaved,
        LocalPropertiesSaved,
        Rejected,
        Failed,
        Pending
    }

    [SupportedOSPlatform("windows")]
    public class ConnectionsService(PuttySessionsManager puttySessionsManager)
    {
        private static readonly object SaveLock = new();
        private readonly PendingConnectionSaveBarrier _pendingSaveBarrier = new();
        private readonly object _exitSaveGate = new();
        private Task<ConnectionSaveResult>? _exitSaveTask;
        private ConnectionSaveTracker.Snapshot _exitSnapshot;
        private Task<ConnectionSaveResult>? _recoverySaveTask;
        private string? _recoveryDestination;
        private long _recoveryStartGeneration;
        private readonly ConnectionSaveTracker _saveTracker = new();
        private readonly PuttySessionsManager _puttySessionsManager = puttySessionsManager ?? throw new ArgumentNullException(nameof(puttySessionsManager));
        private readonly IDataProvider<string> _localConnectionPropertiesDataProvider = new FileDataProvider(Path.Combine(SettingsFileInfo.SettingsPath, SettingsFileInfo.LocalConnectionProperties));
        private readonly LocalConnectionPropertiesXmlSerializer _localConnectionPropertiesSerializer = new LocalConnectionPropertiesXmlSerializer();
        private bool _batchingSaves = false;
        private bool _saveRequested = false;
        private bool _saveAsyncRequested = false;
        private volatile bool _persistedConnectedStateMayBeTrue;

        private volatile bool _databaseWritesPaused;

        // Use the loaded tree's provenance, even if the settings dialog has since changed.
        internal static string EditRestriction(bool database, RootNodeInfo? root, bool readOnly)
        {
            if (!database) return string.Empty;
            if (root?.SqlLegacyLayoutViewOnly == true)
                return $"SQL {root.SqlRootStoredVersionBaseline} view-only ({root.SqlViewReason ?? "no qualified writer for this layout"})";
            if (root?.SqlRootStoredVersionBaseline == new Version(3, 0))
                return "SQL 3.0 view-only (migration required)";
            return readOnly ? "SQL view-only (Read only selected)" : string.Empty;
        }

        internal string ConnectionEditRestriction => !UsingDatabase ? string.Empty :
            EditRestriction(true, ConnectionTreeModel?.RootNodes.OfType<RootNodeInfo>().FirstOrDefault(),
                Properties.OptionsDBsPage.Default.SQLReadOnly);

        internal bool ConnectionEditsBlocked => ConnectionEditRestriction.Length != 0;

        internal string SaveRefusalHint()
        {
            if (!UsingDatabase) return string.Empty;
            string reason = ConnectionEditRestriction;
            if (reason.Length != 0) return reason + ". ";
            if (_databaseWritesPaused)
                return "SQL writes are paused. Check the database settings and authentication. ";
            return "Check Notifications for a conflict or source error. ";
        }

        internal void PauseDatabaseWrites()
        {
            lock (SaveLock) _databaseWritesPaused = true;
        }

        internal void ResumeDatabaseWrites()
        {
            lock (SaveLock) _databaseWritesPaused = false;
        }

        public bool HasUnsavedChanges => _saveTracker.HasUnsavedChanges;
        public bool HasUnsavedDurableChanges => _saveTracker.HasUnsavedDurableChanges;
        public bool HasPersistedConnectedState => _persistedConnectedStateMayBeTrue;
        public long MutationGeneration => _saveTracker.MutationGeneration;
        public long DurableSavedGeneration => _saveTracker.DurableSavedGeneration;

        public bool IsConnectionsFileLoaded { get; set; }
        public bool UsingDatabase { get; private set; }
        public string ConnectionFileName { get; private set; }
        public RemoteConnectionsSyncronizer RemoteConnectionsSyncronizer { get; set; }
        public DateTime LastSqlUpdate { get; set; }
		public DateTime LastFileUpdate { get; set; }

        public ConnectionTreeModel ConnectionTreeModel { get; private set; }

        public void NewConnectionsFile(string filename)
        {
            try
            {
                filename.ThrowIfNullOrEmpty(nameof(filename));
                ConnectionTreeModel newConnectionsModel = new();
                newConnectionsModel.AddRootNode(new RootNodeInfo(RootNodeType.Connection));
                if (!SaveConnections(newConnectionsModel, false, new SaveFilter(), filename, true))
                    return;
                LoadConnections(false, false, filename);
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddExceptionMessage(Language.CouldNotCreateNewConnectionsFile, ex);
            }
        }

        public ConnectionInfo CreateQuickConnect(string connectionString, ProtocolType protocol)
        {
            try
            {
                UriBuilder uriBuilder = new()
                {
                    Scheme = "dummyscheme"
                };

                if (connectionString.Contains("@"))
                {
                    string[] x = connectionString.Split('@');
                    uriBuilder.UserName = x[0];
                    connectionString = x[1];
                }
                if (connectionString.Contains(":"))
                {
                    string[] x = connectionString.Split(':');
                    connectionString = x[0];
                    uriBuilder.Port = Convert.ToInt32(x[1]);
                }

                uriBuilder.Host = connectionString;

                ConnectionInfo newConnectionInfo = new();
                newConnectionInfo.CopyFrom(DefaultConnectionInfo.Instance);

                newConnectionInfo.Name = Properties.OptionsTabsPanelsPage.Default.IdentifyQuickConnectTabs
                    ? string.Format(Language.Quick, uriBuilder.Host)
                    : uriBuilder.Host;

                newConnectionInfo.Protocol = protocol;
                newConnectionInfo.Hostname = uriBuilder.Host;
                newConnectionInfo.Username = uriBuilder.UserName;

                if (uriBuilder.Port == -1)
                {
                    newConnectionInfo.SetDefaultPort();
                }
                else
                {
                    newConnectionInfo.Port = uriBuilder.Port;
                    newConnectionInfo.OverrideAliasPort = protocol == ProtocolType.Terminal;
                }

                if (string.IsNullOrEmpty(newConnectionInfo.Panel))
                    newConnectionInfo.Panel = Language.General;

                newConnectionInfo.IsQuickConnect = true;

                return newConnectionInfo;
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddExceptionMessage(Language.QuickConnectFailed, ex);
                return null;
            }
        }

        /// <summary>
        /// Load connections from a source. <see cref="connectionFileName"/> is ignored if
        /// <see cref="useDatabase"/> is true.
        /// </summary>
        /// <param name="useDatabase"></param>
        /// <param name="import"></param>
        /// <param name="connectionFileName"></param>
        public void LoadConnections(bool useDatabase, bool import, string connectionFileName)
            => LoadCore(useDatabase, import, connectionFileName, null);

        internal bool ReloadSqlIfClean(Func<bool> stillCurrent)
            => LoadCore(true, false, "", stillCurrent);

        private bool LoadCore(bool useDatabase, bool import, string connectionFileName, Func<bool>? stillCurrent)
        {
            var start = _saveTracker.Capture();
            ConnectionTreeModel oldConnectionTreeModel = ConnectionTreeModel;
            bool oldIsUsingDatabaseValue = UsingDatabase;
            if (stillCurrent != null && (HasUnsavedChanges || !stillCurrent())) return false;

            IConnectionsLoader connectionLoader = useDatabase
                ? (IConnectionsLoader)new SqlConnectionsLoader(_localConnectionPropertiesSerializer, _localConnectionPropertiesDataProvider)
                : new XmlConnectionsLoader(connectionFileName);

            ConnectionTreeModel newConnectionTreeModel = connectionLoader.Load();

            if (newConnectionTreeModel == null)
            {
                DialogFactory.ShowLoadConnectionsFailedDialog(connectionFileName, "Decrypting connection file failed", IsConnectionsFileLoaded);
                return false;
            }

            // Keep SQL I/O on the checker thread. Serialize adoption with WinForms edits,
            // and marshal before acquiring SaveLock so a UI save cannot deadlock.
            if (stillCurrent != null && UI.Forms.FrmMain.IsCreated)
            {
                var form = UI.Forms.FrmMain.Default;
                if (form.IsClosing || form.IsDisposed || !form.IsHandleCreated) return false;
                if (form.InvokeRequired) return (bool)form.Invoke(new Func<bool>(Adopt));
            }
            return Adopt();

            bool Adopt()
            {
                lock (SaveLock)
                {
                    // A model can change while the replacement is being read, including an edit
                    // immediately followed by a successful save. Do not install a stale snapshot.
                    if (stillCurrent != null && (!stillCurrent() || !ReferenceEquals(oldConnectionTreeModel, ConnectionTreeModel)
                        || !_saveTracker.TryResetClean(start))) return false;
                    IsConnectionsFileLoaded = true;
                    ConnectionFileName = connectionFileName;
                    Properties.OptionsConnectionsPage.Default.ConnectionFilePath = connectionFileName;

                    UsingDatabase = useDatabase;

                    if (!import)
                    {
                        _puttySessionsManager.AddSessions();
                        newConnectionTreeModel.RootNodes.AddRange(_puttySessionsManager.RootPuttySessionsNodes);
                    }

                    ConnectionTreeModel = newConnectionTreeModel;
                    if (stillCurrent == null) _saveTracker.ResetAfterLoad();
                    _persistedConnectedStateMayBeTrue = newConnectionTreeModel.GetRecursiveChildList()
                        .Any(connection => connection.PleaseConnect);
                    if (useDatabase)
                        LastSqlUpdate = DateTime.UtcNow;
                    else
                        LastFileUpdate = File.GetLastWriteTimeUtc(connectionFileName);
                    UpdateCustomConsPathSetting(connectionFileName);
                }
                // Subscribers may synchronously marshal to the UI thread. A background
                // SQL refresh must not hold SaveLock while waiting for that thread,
                // because the UI can be waiting to enter the same lock for a save.
                RaiseConnectionsLoadedEvent(oldConnectionTreeModel, newConnectionTreeModel,
                    oldIsUsingDatabaseValue, useDatabase, connectionFileName);
                Runtime.MessageCollector.AddMessage(MessageClass.DebugMsg, $"Connections loaded using {connectionLoader.GetType().Name}");
                return true;
            }
        }

        /// <summary>
        /// When turned on, calls to <see cref="SaveConnections()"/> or
        /// <see cref="SaveConnectionsAsync"/> will not immediately execute.
        /// Instead, they will be deferred until <see cref="EndBatchingSaves"/>
        /// is called.
        /// </summary>
        public void BeginBatchingSaves()
        {
            _batchingSaves = true;
        }

        /// <summary>
        /// Immediately executes a single <see cref="SaveConnections()"/> or
        /// <see cref="SaveConnectionsAsync"/> if one has been requested
        /// since calling <see cref="BeginBatchingSaves"/>.
        /// </summary>
        public void EndBatchingSaves()
        {
            _batchingSaves = false;

            bool saveAsync = _saveAsyncRequested;
            bool saveSync = _saveRequested;
            _saveAsyncRequested = false;
            _saveRequested = false;
            if (saveAsync)
                SaveConnectionsAsync();
            else if (saveSync)
                SaveConnections();
        }

		/// <summary>
		/// All calls to <see cref="SaveConnections()"/> or <see cref="SaveConnectionsAsync"/>
		/// will be deferred until the returned <see cref="DisposableAction"/> is disposed.
		/// Once disposed, this will immediately executes a single <see cref="SaveConnections()"/>
		/// or <see cref="SaveConnectionsAsync"/> if one has been requested.
		/// Place this call in a 'using' block to represent a batched saving context.
		/// </summary>
		/// <returns></returns>
		public DisposableAction BatchedSavingContext()
        {
			return new DisposableAction(BeginBatchingSaves, EndBatchingSaves);
        }

        /// <summary>
        /// Saves the currently loaded <see cref="ConnectionTreeModel"/> with
        /// no <see cref="SaveFilter"/>.
        /// </summary>
        public bool SaveConnections()
        {
            return SaveConnections(ConnectionTreeModel, UsingDatabase, new SaveFilter(), ConnectionFileName);
        }

        /// <summary>Records an edit to the loaded connection tree.</summary>
        public void NoteMutation(string? propertyName = null)
        {
            // Connection activity is runtime state. SQL stores these two display
            // preferences locally; XML stores them in the connection document.
            if (propertyName == nameof(ConnectionInfo.OpenConnections))
            {
                _saveTracker.NoteRuntimeStateChanged();
                return;
            }

            bool localOnly = UsingDatabase &&
                (propertyName == nameof(Container.ContainerInfo.IsExpanded) ||
                 propertyName == nameof(ConnectionInfo.Favorite));
            _saveTracker.NoteMutation(localOnly);
        }

        /// <summary>
        /// Waits for all queued OnEdit/manual saves before any connection window
        /// is destroyed. New async requests are deferred until cancellation.
        /// </summary>
        public bool WaitForPendingSaves(TimeSpan timeout)
        {
            return _pendingSaveBarrier.EnterExitPreparation(timeout, _batchingSaves);
        }

        public void CancelExitPreparation()
        {
            if (_pendingSaveBarrier.CancelExitPreparation())
                SaveConnectionsAsync();
        }

        /// <summary>
        /// Saves the current source before disconnecting sessions while recording
        /// Connected=false. A clean SQL source with no persisted live session
        /// requires only its local-properties write, even when a periodic policy
        /// is due. On a view-only source, session state is local. Never treat
        /// a local write as a successful save of pending durable edits.
        /// </summary>
        public ConnectionSaveResult SaveConnectionsForExit(bool forceFull)
        {
            if (!IsConnectionsFileLoaded)
                return ConnectionSaveResult.DurableSaved;

            Task<ConnectionSaveResult> task;
            lock (_exitSaveGate)
            {
                if (_exitSaveTask == null)
                {
                    TaskCompletionSource<ConnectionSaveResult> completion = new(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    _exitSnapshot = _saveTracker.Capture();
                    _exitSaveTask = completion.Task;
                    _pendingSaveBarrier.StartExitSave();
                    try
                    {
                        Thread worker = new(() =>
                        {
                            ConnectionSaveResult result = ConnectionSaveResult.Failed;
                            try
                            {
                                result = SaveConnectionsForExitCore(forceFull);
                            }
                            catch (Exception ex)
                            {
                                try { Runtime.MessageCollector?.AddExceptionMessage(
                                    "Connection exit save failed", ex, logOnly: false); }
                                catch { /* Keep the worker from terminating the process. */ }
                            }
                            finally
                            {
                                try { CompleteTrackedSaveSafely(); }
                                finally { completion.TrySetResult(result); }
                            }
                        }) { IsBackground = true };
                        worker.SetApartmentState(ApartmentState.STA);
                        worker.Start();
                    }
                    catch (Exception ex)
                    {
                        CompleteTrackedSaveSafely();
                        Runtime.MessageCollector?.AddExceptionMessage(
                            "Could not start connection exit save", ex, logOnly: false);
                        completion.TrySetResult(ConnectionSaveResult.Failed);
                    }
                }
                task = _exitSaveTask;
            }

            if (!task.Wait(TimeSpan.FromSeconds(15)))
                return ConnectionSaveResult.Pending;

            lock (_exitSaveGate)
            {
                if (!ReferenceEquals(_exitSaveTask, task)) return ConnectionSaveResult.Failed;
                _exitSaveTask = null;
                if (_exitSnapshot != _saveTracker.Capture()) return ConnectionSaveResult.Failed;
                return task.Result;
            }
        }

        private ConnectionSaveResult SaveConnectionsForExitCore(bool forceFull)
        {

            string propertyName = CanUseLocalSqlExitSave(UsingDatabase,
                HasUnsavedDurableChanges, HasPersistedConnectedState, ConnectionEditsBlocked)
                ? nameof(Container.ContainerInfo.IsExpanded)
                : string.Empty;
            return SaveConnectionsWithResult(ConnectionTreeModel, UsingDatabase,
                new SaveFilter { ForceDisconnected = true }, ConnectionFileName,
                forceSave: false, propertyNameTrigger: propertyName, adoptSource: false);
        }

        internal ConnectionSaveResult ProtectSessionEnd(string directory)
        {
            if (!HasUnsavedChanges) return ConnectionSaveResult.DurableSaved;
            string file = Path.Combine(directory, $"session-recovery-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.xml");
            var outcome = ExportRecoveryCopy(file);
            if (outcome == ConnectionSaveResult.DurableSaved)
                Runtime.MessageCollector?.AddMessage(MessageClass.WarningMsg, $"Session ending. Pending edits copied to {file}.");
            return outcome;
        }

        internal static bool CanUseLocalSqlExitSave(bool usingDatabase,
            bool hasUnsavedDurableChanges, bool hasPersistedConnectedState, bool viewOnly = false)
        {
            return usingDatabase && !hasUnsavedDurableChanges &&
                   (viewOnly || !hasPersistedConnectedState);
        }

        /// <summary>
        /// Writes a separate recovery XML file without changing the loaded source
        /// or treating its unsaved changes as persisted to that source.
        /// </summary>
        public ConnectionSaveResult ExportRecoveryCopy(string destination)
        {
            try
            {
                if (ConnectionTreeModel == null || string.IsNullOrWhiteSpace(destination))
                    return ConnectionSaveResult.Failed;
                if (!UsingDatabase && string.Equals(Path.GetFullPath(destination),
                        Path.GetFullPath(ConnectionFileName), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Recovery copy must use a different path from the loaded connection file.");

                Task<ConnectionSaveResult> task;
                lock (_exitSaveGate)
                {
                    if (_recoverySaveTask?.IsCompleted == true &&
                        (!string.Equals(destination, _recoveryDestination, StringComparison.OrdinalIgnoreCase) ||
                         _recoveryStartGeneration != MutationGeneration))
                        _recoverySaveTask = null;

                    if (_recoverySaveTask == null)
                    {
                        ConnectionTreeModel model = ConnectionTreeModel;
                        long startGeneration = MutationGeneration;
                        // Freeze on the caller's UI thread. The file worker never reads
                        // the mutable tree or waits behind a stalled SQL transaction.
                        string xml = XmlConnectionsSaver.Snapshot(model, new SaveFilter { ForceDisconnected = true });
                        if (MutationGeneration != startGeneration || !ReferenceEquals(ConnectionTreeModel, model))
                            return ConnectionSaveResult.Failed;
                        TaskCompletionSource<ConnectionSaveResult> completion = new(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                        _recoverySaveTask = completion.Task;
                        _recoveryDestination = destination;
                        _recoveryStartGeneration = startGeneration;
                        _pendingSaveBarrier.StartExitSave();
                        try
                        {
                            Thread worker = new(() =>
                            {
                                ConnectionSaveResult result = ConnectionSaveResult.Failed;
                                try
                                {
                                    RecoveryCopyWriter.WriteNew(destination, temporary => File.WriteAllText(temporary, xml));
                                    if (MutationGeneration == startGeneration && ReferenceEquals(ConnectionTreeModel, model))
                                        result = ConnectionSaveResult.DurableSaved;
                                    else
                                        Runtime.MessageCollector?.AddMessage(MessageClass.WarningMsg,
                                            "Recovery copy completed, but newer edits require another export.");
                                }
                                catch (Exception ex)
                                {
                                    try { Runtime.MessageCollector?.AddExceptionMessage(
                                        "Recovery XML export failed", ex, logOnly: false); }
                                    catch { /* Preserve the failure outcome. */ }
                                }
                                finally
                                {
                                    try { CompleteTrackedSaveSafely(); }
                                    finally { completion.TrySetResult(result); }
                                }
                            }) { IsBackground = true };
                            worker.SetApartmentState(ApartmentState.STA);
                            worker.Start();
                        }
                        catch (Exception ex)
                        {
                            CompleteTrackedSaveSafely();
                            Runtime.MessageCollector?.AddExceptionMessage(
                                "Could not start recovery XML export", ex, logOnly: false);
                            completion.TrySetResult(ConnectionSaveResult.Failed);
                        }
                    }
                    else if (!string.Equals(destination, _recoveryDestination, StringComparison.OrdinalIgnoreCase))
                    {
                        // Do not start a second export while the first is still writing.
                        return ConnectionSaveResult.Pending;
                    }
                    task = _recoverySaveTask;
                }

                if (!task.Wait(TimeSpan.FromSeconds(15)))
                    return ConnectionSaveResult.Pending;

                lock (_exitSaveGate)
                {
                    if (ReferenceEquals(_recoverySaveTask, task))
                        _recoverySaveTask = null;
                }
                return task.Result;
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector?.AddExceptionMessage("Recovery XML export failed", ex, logOnly: false);
                return ConnectionSaveResult.Failed;
            }
        }

        /// <summary>
        /// Saves the given <see cref="ConnectionTreeModel"/>.
        /// If <see cref="useDatabase"/> is true, <see cref="connectionFileName"/> is ignored
        /// </summary>
        /// <param name="connectionTreeModel"></param>
        /// <param name="useDatabase"></param>
        /// <param name="saveFilter"></param>
        /// <param name="connectionFileName"></param>
        /// <param name="forceSave">Bypasses safety checks that prevent saving if a connection file isn't loaded.</param>
        /// <param name="propertyNameTrigger">
        /// Optional. The name of the property that triggered
        /// this save.
        /// </param>
        public bool SaveConnections(ConnectionTreeModel connectionTreeModel, bool useDatabase, SaveFilter saveFilter, string connectionFileName, bool forceSave = false, string propertyNameTrigger = "")
        {
            ConnectionSaveResult result = SaveConnectionsWithResult(connectionTreeModel,
                useDatabase, saveFilter, connectionFileName, forceSave,
                propertyNameTrigger, adoptSource: true);
            return result is ConnectionSaveResult.DurableSaved or ConnectionSaveResult.LocalPropertiesSaved;
        }

        private ConnectionSaveResult SaveConnectionsWithResult(ConnectionTreeModel connectionTreeModel,
            bool useDatabase, SaveFilter saveFilter, string connectionFileName,
            bool forceSave, string propertyNameTrigger, bool adoptSource)
        {
            if (connectionTreeModel == null || (!forceSave && !IsConnectionsFileLoaded))
                return ConnectionSaveResult.Failed;

            if (_batchingSaves)
            {
                _saveRequested = true;
                return ConnectionSaveResult.Pending;
            }

            lock (SaveLock)
            {
                if (useDatabase && _databaseWritesPaused) return ConnectionSaveResult.Rejected;
                ConnectionSaveTracker.Snapshot snapshot = _saveTracker.Capture();
                long runtimeStateAtStart = _saveTracker.RuntimeStateGeneration;
                bool openAtStart = !saveFilter.ForceDisconnected &&
                    connectionTreeModel.GetRecursiveChildList()
                        .Any(connection => connection.OpenConnections.Count > 0);
                bool currentModel = ReferenceEquals(connectionTreeModel, ConnectionTreeModel);
                bool previouslyUsingDatabase = UsingDatabase;
                try
                {
                    Runtime.MessageCollector.AddMessage(MessageClass.InformationMsg, "Saving connections...");
                    RemoteConnectionsSyncronizer?.Disable();

                    if (useDatabase)
                    {
                        SqlConnectionsSaver saver = new(saveFilter, _localConnectionPropertiesSerializer,
                            _localConnectionPropertiesDataProvider);
                        SqlConnectionsSaveOutcome outcome = saver.SaveWithOutcome(connectionTreeModel, propertyNameTrigger);
                        if (outcome == SqlConnectionsSaveOutcome.Rejected)
                            return ConnectionSaveResult.Rejected;
                        if (outcome == SqlConnectionsSaveOutcome.LocalPropertiesSaved)
                        {
                            if (currentModel && UsingDatabase == useDatabase &&
                                string.Equals(ConnectionFileName, connectionFileName, StringComparison.OrdinalIgnoreCase))
                            {
                                _saveTracker.ConfirmSaved(snapshot, durableSaved: false, localSaved: true);
                                _persistedConnectedStateMayBeTrue = MayHavePersistedOpenSession(
                                    connectionTreeModel, saveFilter, openAtStart, runtimeStateAtStart);
                            }
                            return ConnectionSaveResult.LocalPropertiesSaved;
                        }

                    }
                    else
                    {
                        new XmlConnectionsSaver(connectionFileName, saveFilter)
                            .Save(connectionTreeModel, propertyNameTrigger);
                    }

                    // Saving a new, not-yet-loaded model (New File) must not
                    // redirect the currently loaded tree if its later load fails.
                    if (adoptSource && currentModel)
                    {
                        UsingDatabase = useDatabase;
                        ConnectionFileName = connectionFileName;
                    }
                    bool savedCurrentSource = currentModel &&
                        ReferenceEquals(connectionTreeModel, ConnectionTreeModel) &&
                        UsingDatabase == useDatabase &&
                        string.Equals(ConnectionFileName, connectionFileName, StringComparison.OrdinalIgnoreCase);
                    if (savedCurrentSource)
                    {
                        if (useDatabase)
                            LastSqlUpdate = DateTime.UtcNow;
                        else
                            LastFileUpdate = DateTime.UtcNow;
                        _saveTracker.ConfirmSaved(snapshot, durableSaved: true, localSaved: true);
                        _persistedConnectedStateMayBeTrue = MayHavePersistedOpenSession(
                            connectionTreeModel, saveFilter, openAtStart, runtimeStateAtStart);
                    }

                    if (savedCurrentSource)
                        RaiseConnectionsSavedEvent(connectionTreeModel, previouslyUsingDatabase,
                            useDatabase, connectionFileName);
                    Runtime.MessageCollector.AddMessage(MessageClass.InformationMsg, "Successfully saved connections");
                    return ConnectionSaveResult.DurableSaved;
                }
                catch (SqlWriterException failure) when (useDatabase)
                {
                    Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, failure.Message);
                    return ConnectionSaveResult.Rejected;
                }
                catch (Microsoft.Data.SqlClient.SqlException sql) when (useDatabase &&
                    SqlWriterException.SaveReason(sql.Number) is { } reason)
                {
                    Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, reason);
                    return ConnectionSaveResult.Failed;
                }
                catch (System.Data.DBConcurrencyException conflict) when (useDatabase)
                {
                    Runtime.MessageCollector?.AddMessage(MessageClass.ErrorMsg, conflict.Message);
                    return ConnectionSaveResult.Rejected;
                }
                catch (Exception ex)
                {
                    if (useDatabase && SqlConnectionsUpdateChecker.IsAuthenticationFailure(ex))
                    {
                        _databaseWritesPaused = true;
                        RemoteConnectionsSyncronizer?.SuspendAfterAuthenticationFailure();
                    }
                    Runtime.MessageCollector?.AddExceptionMessage(
                        string.Format(Language.ConnectionsFileCouldNotSaveAs, connectionFileName), ex, logOnly: false);
                    return ConnectionSaveResult.Failed;
                }
                finally
                {
                    try
                    {
                        RemoteConnectionsSyncronizer?.Enable();
                    }
                    catch (Exception ex)
                    {
                        try { Runtime.MessageCollector?.AddExceptionMessage(
                            "Could not resume connection synchronization after save", ex, logOnly: false); }
                        catch { /* Preserve the connection-save outcome. */ }
                    }
                }
            }
        }

        private bool MayHavePersistedOpenSession(ConnectionTreeModel model, SaveFilter filter,
            bool openAtStart, long runtimeStateAtStart)
        {
            return CouldHavePersistedConnected(filter.ForceDisconnected, openAtStart,
                model.GetRecursiveChildList().Any(connection => connection.OpenConnections.Count > 0),
                runtimeStateAtStart, _saveTracker.RuntimeStateGeneration);
        }

        internal static bool CouldHavePersistedConnected(bool forceDisconnected,
            bool openAtStart, bool openAtEnd, long runtimeStateAtStart, long runtimeStateAtEnd)
        {
            return !forceDisconnected &&
                (openAtStart || openAtEnd || runtimeStateAtStart != runtimeStateAtEnd);
        }

        private void CompleteTrackedSaveSafely()
        {
            try { _pendingSaveBarrier.CompleteSave(); }
            catch (Exception ex)
            {
                try { Runtime.MessageCollector?.AddExceptionMessage(
                    "Connection-save completion tracking failed", ex, logOnly: false); }
                catch { /* Keep an asynchronous worker from terminating the process. */ }
            }
        }

        /// <summary>
        /// Save the currently loaded connections asynchronously
        /// </summary>
        /// <param name="propertyNameTrigger">
        /// Optional. The name of the property that triggered
        /// this save.
        /// </param>
        public void SaveConnectionsAsync(string propertyNameTrigger = "")
        {
            if (_batchingSaves)
            {
                _saveAsyncRequested = true;
                return;
            }

            ConnectionTreeModel model = ConnectionTreeModel;
            bool useDatabase = UsingDatabase;
            string connectionFileName = ConnectionFileName;
            if (!_pendingSaveBarrier.TryStartSave())
                return;

            try
            {
                Thread t = new(() =>
                {
                    try
                    {
                        lock (SaveLock)
                        {
                            // A queued OnEdit write belongs only to the profile
                            // that existed when it was requested. A later Open or
                            // Save As must not cause a stale write to that source.
                            if (ReferenceEquals(model, ConnectionTreeModel) &&
                                useDatabase == UsingDatabase &&
                                string.Equals(connectionFileName, ConnectionFileName,
                                    StringComparison.OrdinalIgnoreCase))
                                SaveConnectionsWithResult(model, useDatabase, new SaveFilter(),
                                    connectionFileName, forceSave: false,
                                    propertyNameTrigger: propertyNameTrigger, adoptSource: false);
                        }
                    }
                    catch (Exception ex)
                    {
                        try { Runtime.MessageCollector?.AddExceptionMessage(
                            "Asynchronous connection save failed", ex, logOnly: false); }
                        catch { /* Keep the worker from terminating the process. */ }
                    }
                    finally
                    {
                        CompleteTrackedSaveSafely();
                    }
                }) { IsBackground = true };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
            catch (Exception ex)
            {
                CompleteTrackedSaveSafely();
                Runtime.MessageCollector?.AddExceptionMessage("Could not start connection save", ex, logOnly: false);
            }
        }

        public string GetStartupConnectionFileName()
        {
            /*
            if (Properties.OptionsBackupPage.Default.LoadConsFromCustomLocation == true && Properties.OptionsBackupPage.Default.BackupLocation != "")
            {
                return Properties.OptionsBackupPage.Default.BackupLocation;
            } else {
                return GetDefaultStartupConnectionFileName();
            }
            */
            if (Properties.OptionsConnectionsPage.Default.ConnectionFilePath != "")
            {
                return Properties.OptionsConnectionsPage.Default.ConnectionFilePath;
            }
            else
            {
                return GetDefaultStartupConnectionFileName();
            }
        }

        public string GetDefaultStartupConnectionFileName()
        {
            return Runtime.IsPortableEdition ? GetDefaultStartupConnectionFileNamePortableEdition() : GetDefaultStartupConnectionFileNameNormalEdition();
        }

        private void UpdateCustomConsPathSetting(string filename)
        {
            if (filename == GetDefaultStartupConnectionFileName())
            {
                Properties.OptionsBackupPage.Default.LoadConsFromCustomLocation = false;
            }
            else
            {
                Properties.OptionsBackupPage.Default.LoadConsFromCustomLocation = true;
                Properties.OptionsBackupPage.Default.BackupLocation = filename;
            }
        }

        private string GetDefaultStartupConnectionFileNameNormalEdition()
        {
            string appDataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), EditionIdentity.Publisher, EditionIdentity.Product, ConnectionsFileInfo.DefaultConnectionsFile);
            return File.Exists(appDataPath) ? appDataPath : GetDefaultStartupConnectionFileNamePortableEdition();
        }

        private string GetDefaultStartupConnectionFileNamePortableEdition()
        {
            return Path.Combine(ConnectionsFileInfo.DefaultConnectionsPath, ConnectionsFileInfo.DefaultConnectionsFile);
        }

        #region Events

        public event EventHandler<ConnectionsLoadedEventArgs> ConnectionsLoaded;
        public event EventHandler<ConnectionsSavedEventArgs> ConnectionsSaved;

        private void RaiseConnectionsLoadedEvent(Optional<ConnectionTreeModel> previousTreeModel, ConnectionTreeModel newTreeModel, bool previousSourceWasDatabase, bool newSourceIsDatabase, string newSourcePath)
        {
            ConnectionsLoaded?.Invoke(this, new ConnectionsLoadedEventArgs(previousTreeModel, newTreeModel, previousSourceWasDatabase, newSourceIsDatabase, newSourcePath));
        }

        private void RaiseConnectionsSavedEvent(ConnectionTreeModel modelThatWasSaved, bool previouslyUsingDatabase, bool usingDatabase, string connectionFileName)
        {
            ConnectionsSaved?.Invoke(this, new ConnectionsSavedEventArgs(modelThatWasSaved, previouslyUsingDatabase, usingDatabase, connectionFileName));
        }

        #endregion
    }
}
