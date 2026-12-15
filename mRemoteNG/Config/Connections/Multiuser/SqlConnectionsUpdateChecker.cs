using System;
using System.Data;
using System.Linq;
using mRemoteNG.Tree.Root;
using System.Data.Common;
using System.Runtime.Versioning;
using System.Threading;
using mRemoteNG.App;
using mRemoteNG.Config.DatabaseConnectors;
using mRemoteNG.Messages;

namespace mRemoteNG.Config.Connections.Multiuser
{
    [SupportedOSPlatform("windows")]
    public class SqlConnectionsUpdateChecker : IConnectionsUpdateChecker
    {
        private readonly IDatabaseConnector _dbConnector;
        private readonly DbCommand _dbQuery;
        private DateTime LastUpdateTime => Runtime.ConnectionsService.LastSqlUpdate;
        private DateTime _lastDatabaseUpdateTime;


        public SqlConnectionsUpdateChecker()
        {
            _dbConnector = DatabaseConnectorFactory.DatabaseConnectorFromSettings();
            _dbQuery = _dbConnector.DbCommand("SELECT * FROM tblUpdate");
            _lastDatabaseUpdateTime = default(DateTime);
        }

        public bool IsUpdateAvailable()
        {
            RaiseUpdateCheckStartedEvent();
            bool updateAvailable = false;
            bool stop = false;
            try
            {
                _dbConnector.Connect();
                updateAvailable = DatabaseIsMoreUpToDateThanUs();
                if (updateAvailable) RaiseConnectionsUpdateAvailableEvent();
                return updateAvailable;
            }
            catch (Exception ex)
            {
                stop = IsAuthenticationFailure(ex);
                string message = stop
                    ? "SQL authentication failed. Check the database settings and apply them to resume."
                    : "SQL refresh could not complete.";
                Runtime.MessageCollector.AddMessage(MessageClass.WarningMsg, $"{message} {ex.Message}", !stop);
                return false;
            }
            finally
            {
                UpdateCheckFinished?.Invoke(this, new ConnectionsUpdateCheckFinishedEventArgs
                    { UpdateAvailable = updateAvailable, StopPolling = stop });
            }
        }

        internal static bool IsAuthenticationFailure(Exception error)
        {
            for (Exception? e = error; e != null; e = e.InnerException)
            {
                if (e is Microsoft.Data.SqlClient.SqlException sql &&
                    sql.Number is 18456 or 18452 or 4060) return true;
                if (e is MySql.Data.MySqlClient.MySqlException mysql && mysql.Number == 1045) return true;
            }
            return false;
        }

        public void IsUpdateAvailableAsync()
        {
            Thread thread = new(() => IsUpdateAvailable());
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        private bool DatabaseIsMoreUpToDateThanUs()
        {
            var root = Runtime.ConnectionsService.ConnectionTreeModel?.RootNodes.OfType<RootNodeInfo>().FirstOrDefault();
            if (root?.VersionedStore is { } store &&
                _dbConnector.DbConnection() is Microsoft.Data.SqlClient.SqlConnection db)
            {
                try { return store.Changed(root, db); }
                finally { _dbConnector.Disconnect(); }
            }
            if (_dbConnector is MSSqlDatabaseConnector && root?.SqlRows != null)
            {
                // Timestamps in tblUpdate cannot distinguish writes within one second.
                using var revision = _dbConnector.DbCommand("SELECT Revision FROM tblRoot");
                try
                {
                    return root.SqlRows.NeedsRefresh || !Equals(revision.ExecuteScalar(), root.SqlRootStoredRevisionBaseline);
                }
                finally { _dbConnector.Disconnect(); }
            }
            DateTime lastUpdateInDb = GetLastUpdateTimeFromDbResponse();
            bool amTheLastoneUpdated = CheckIfIAmTheLastOneUpdated(lastUpdateInDb);
            return (lastUpdateInDb > LastUpdateTime && !amTheLastoneUpdated);
        }

        private bool CheckIfIAmTheLastOneUpdated(DateTime lastUpdateInDb)
        {
            DateTime lastSqlUpdateWithoutMilliseconds = new(LastUpdateTime.Ticks - (LastUpdateTime.Ticks % TimeSpan.TicksPerSecond), LastUpdateTime.Kind);
            return lastUpdateInDb == lastSqlUpdateWithoutMilliseconds;
        }

        private DateTime GetLastUpdateTimeFromDbResponse()
        {
            DateTime lastUpdateInDb = default(DateTime);

            try
            {
                DbDataReader sqlReader = _dbQuery.ExecuteReader(CommandBehavior.CloseConnection);
                sqlReader.Read();
                if (sqlReader.HasRows)
                {
                    lastUpdateInDb = Convert.ToDateTime(sqlReader["LastUpdate"]);
                }
                sqlReader.Close();
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddMessage(MessageClass.WarningMsg, "Error executing SQL query to get updates from the DB." + Environment.NewLine + ex.Message, true);
            }

            _lastDatabaseUpdateTime = lastUpdateInDb;

            return lastUpdateInDb;
        }


        public event EventHandler UpdateCheckStarted;

        private void RaiseUpdateCheckStartedEvent()
        {
            UpdateCheckStarted?.Invoke(this, EventArgs.Empty);
        }

        public event UpdateCheckFinishedEventHandler UpdateCheckFinished;

        public event ConnectionsUpdateAvailableEventHandler ConnectionsUpdateAvailable;

        private void RaiseConnectionsUpdateAvailableEvent()
        {
            Runtime.MessageCollector.AddMessage(MessageClass.DebugMsg, "Remote connection update is available");
            ConnectionsUpdateAvailableEventArgs args = new(_dbConnector, _lastDatabaseUpdateTime);
            ConnectionsUpdateAvailable?.Invoke(this, args);
        }

        public void Dispose()
        {
            Dispose(true);
        }

        private void Dispose(bool itIsSafeToDisposeManagedObjects)
        {
            if (!itIsSafeToDisposeManagedObjects) return;
            _dbConnector.Disconnect();
            _dbConnector.Dispose();
            _dbQuery.Dispose();
        }
    }
}