using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Data.Common;
using mRemoteNG.App;
using mRemoteNG.Config.DatabaseConnectors;
using mRemoteNG.Config.DataProviders;
using mRemoteNG.Config.Serializers;
using mRemoteNG.Config.Serializers.Versioning;
using mRemoteNG.Connection;
using mRemoteNG.Container;
using mRemoteNG.Messages;
using mRemoteNG.Security;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Tools;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;
using mRemoteNG.Resources.Language;
using System.Runtime.Versioning;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;

namespace mRemoteNG.Config.Connections
{
    public enum SqlConnectionsSaveOutcome
    {
        Rejected,
        LocalPropertiesSaved,
        DatabaseSaved
    }

    [SupportedOSPlatform("windows")]
    public class SqlConnectionsSaver(SaveFilter saveFilter, ISerializer<IEnumerable<LocalConnectionPropertiesModel>, string> localPropertieSerializer, IDataProvider<string> localPropertiesDataProvider) : ISaver<ConnectionTreeModel>
    {
        internal sealed record WriteReceipt(SqlConnectionListMetaData Root, DataTable Rows, SqlRowBaseline Baseline);
        // Inject a transport fault at the transaction boundary in fixture tests.
        internal Action<DbTransaction> Commit { get; set; } = transaction => transaction.Commit();

        private readonly SaveFilter _saveFilter = saveFilter ?? throw new ArgumentNullException(nameof(saveFilter));
        private readonly ISerializer<IEnumerable<LocalConnectionPropertiesModel>, string> _localPropertiesSerializer = localPropertieSerializer.ThrowIfNull(nameof(localPropertieSerializer));
        private readonly IDataProvider<string> _dataProvider = localPropertiesDataProvider.ThrowIfNull(nameof(localPropertiesDataProvider));

        public void Save(ConnectionTreeModel connectionTreeModel, string propertyNameTrigger = "")
        {
            if (SaveWithOutcome(connectionTreeModel, propertyNameTrigger) == SqlConnectionsSaveOutcome.Rejected)
                throw new InvalidOperationException(Language.ErrorConnectionListSaveFailed);
        }

        public SqlConnectionsSaveOutcome SaveWithOutcome(ConnectionTreeModel connectionTreeModel, string propertyNameTrigger = "")
        {
            RootNodeInfo rootTreeNode = connectionTreeModel.RootNodes.OfType<RootNodeInfo>().First();

            if (HasUnsupportedAliasPortChoice(rootTreeNode))
            {
                Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                    Language.SqlAliasPortPersistenceUnsupported);
                return SqlConnectionsSaveOutcome.Rejected;
            }

            if (PropertyIsLocalOnly(propertyNameTrigger))
            {
                UpdateLocalConnectionProperties(rootTreeNode);
                Runtime.MessageCollector.AddMessage(MessageClass.DebugMsg, $"Property {propertyNameTrigger} is local only. Not saving to database.");
                return SqlConnectionsSaveOutcome.LocalPropertiesSaved;
            }

            if (rootTreeNode.SqlLegacyLayoutViewOnly)
            {
                Runtime.MessageCollector.AddMessage(MessageClass.InformationMsg,
                    "This legacy SQL schema was opened for viewing. Database changes cannot be saved by this edition.");
                return SqlConnectionsSaveOutcome.Rejected;
            }
            if (rootTreeNode.SqlRootStoredVersionBaseline?.Equals(new Version(3, 0)) == true)
            {
                Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                    "SQL 3.0 was opened for viewing. Saving requires a separately approved schema migration.");
                return SqlConnectionsSaveOutcome.Rejected;
            }
            if (SqlUserIsReadOnly())
            {
                Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg, "Trying to save connection tree but the SQL read only checkbox is checked, aborting!");
                return SqlConnectionsSaveOutcome.Rejected;
            }

            if (rootTreeNode.VersionedStore is { } store)
            {
                using var connector = DatabaseConnectorFactory.DatabaseConnectorFromSettings();
                if (connector.DbConnection() is not Microsoft.Data.SqlClient.SqlConnection db)
                    throw new DBConcurrencyException("SQL provider changed. Reload before saving.");
                connector.Connect();
                store.Save(rootTreeNode, db, _saveFilter, Commit);
                return FinishSave(rootTreeNode);
            }

            if (rootTreeNode.SqlRootStoredVersionBaseline is { } version && version > new Version(3, 1))
                return SqlConnectionsSaveOutcome.Rejected;

            using (IDatabaseConnector dbConnector = DatabaseConnectorFactory.DatabaseConnectorFromSettings())
            {
                dbConnector.Connect();
                SqlDatabaseVersionVerifier databaseVersionVerifier = new(dbConnector);
                SqlDatabaseMetaDataRetriever metaDataRetriever = new();
                SqlConnectionListMetaData? metaData = metaDataRetriever.GetDatabaseMetaData(dbConnector);

                if (rootTreeNode.SqlRootBaselineKnown && metaData == null)
                    throw new DBConcurrencyException("The saved SQL root disappeared. Reload before saving.");
                if (rootTreeNode.PendingWrite is { } pending && metaData != null &&
                    metaData.Revision == pending.Root.Revision && metaData.Protected == pending.Root.Protected &&
                    metaData.Name == pending.Root.Name && metaData.ConfVersion == pending.Root.ConfVersion &&
                    metaData.Export == pending.Root.Export && metaData.Port == pending.Root.Port &&
                    metaData.Protocol == pending.Root.Protocol && metaData.OverrideAliasPort == pending.Root.OverrideAliasPort)
                {
                    var readback = new SqlDataProvider(dbConnector).Load();
                    SqlRowBaseline.SetKey(readback);
                    if (!SqlRowBaseline.SameRows(pending.Rows, readback))
                        throw new DBConcurrencyException("Unconfirmed SQL commit. Export changes and reload.");
                    Accept(rootTreeNode, pending.Root, pending.Baseline);
                    dbConnector.Connect();
                }
                // Reject an unknown or stale loaded root before even an
                // automatic schema upgrade can mutate an existing database.
                if (metaData != null && !RootBaselineMatches(rootTreeNode, metaData))
                {
                    Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                        "SQL root metadata changed since this tree was loaded; reload before saving.");
                    return SqlConnectionsSaveOutcome.Rejected;
                }

                if (metaData != null && metaData.ConfVersion.CompareTo(new Version(3, 0)) < 0)
                {
                    Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                        "SQL connection save blocked: migration from versions before 3.0 requires separate validation.");
                    return SqlConnectionsSaveOutcome.Rejected;
                }

                if (metaData != null)
                {
                    if (!databaseVersionVerifier.VerifyDatabaseVersion(metaData.ConfVersion))
                    {
                        Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg, Language.ErrorConnectionListSaveFailed);
                        return SqlConnectionsSaveOutcome.Rejected;
                    }
                    // A concurrent or malformed root disappearance must fail,
                    // not become a first-run metadata replacement.
                    metaData = metaDataRetriever.GetDatabaseMetaData(dbConnector) ??
                        throw new DataException("SQL root metadata disappeared after version verification.");
                }

                // The supported 3.0→3.1 migration adds the four serializer
                // fields. Verify the resulting full-save schema before writes.
                if (!HasFullSaveSchema(dbConnector))
                {
                    Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                        "SQL connection save blocked: required connection columns are missing or inaccessible.");
                    return SqlConnectionsSaveOutcome.Rejected;
                }

                if (metaData != null && !RootBaselineMatches(rootTreeNode, metaData))
                {
                    Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                        "SQL root metadata changed since this tree was loaded; reload before saving.");
                    return SqlConnectionsSaveOutcome.Rejected;
                }

                bool preserveLegacyRootDefaults = metaData is { Port: null };
                if (preserveLegacyRootDefaults && rootTreeNode.HasChangedSqlLegacyRootDefaults)
                {
                    Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                        "SQL legacy root port or protocol changed; save blocked to preserve other users' destinations.");
                    return SqlConnectionsSaveOutcome.Rejected;
                }
                if (metaData is { OverrideAliasPort: true })
                {
                    Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                        Language.SqlAliasPortPersistenceUnsupported);
                    return SqlConnectionsSaveOutcome.Rejected;
                }

                SqlDataProvider dataProvider = new(dbConnector);
                if (!dbConnector.IsConnected) dbConnector.Connect();
                using DbTransaction transaction = dbConnector.DbConnection()
                    .BeginTransaction(IsolationLevel.Serializable);
                try
                {
                    long? revision = null;
                    SqlRowBaseline? next = null;
                    bool sameKey = false;
                    DataTable preparedConnections;
                    if (dbConnector is MSSqlDatabaseConnector && metaData != null)
                    {
                        var baseline = rootTreeNode.SqlRows ??
                            throw new DBConcurrencyException("Missing SQL row baseline. Reload before saving.");
                        using var readRoot = dbConnector.DbCommand("SELECT Revision FROM tblRoot WITH (UPDLOCK,HOLDLOCK)");
                        readRoot.Transaction = transaction;
                        var value = readRoot.ExecuteScalar();
                        if (value is not long number || number < rootTreeNode.SqlRootStoredRevisionBaseline)
                            throw new DBConcurrencyException("SQL revision changed unexpectedly. Reload before saving.");
                        revision = number;
                        preparedConnections = ReadLocked(dbConnector, transaction);
                        CheckAliases(preparedConnections);
                        string password = rootTreeNode.PasswordString;
                        string source = SqlRowBaseline.Source(dbConnector.DbConnection());
                        var projection = SqlRowBaseline.Project(rootTreeNode, preparedConnections, _saveFilter);
                        sameKey = baseline.SameKey(password);
                        if (baseline.LocalPending && baseline.Matches(projection, password, source) &&
                            rootTreeNode.Name == metaData.Name && revision == metaData.Revision &&
                            revision == rootTreeNode.SqlRootStoredRevisionBaseline &&
                            (preserveLegacyRootDefaults || (rootTreeNode.Port == metaData.Port && rootTreeNode.Protocol == metaData.Protocol)))
                        {
                            transaction.Rollback();
                            UpdateLocalConnectionProperties(rootTreeNode);
                            baseline.LocalPending = false;
                            return SqlConnectionsSaveOutcome.DatabaseSaved;
                        }
                        next = baseline.Merge(preparedConnections, projection, password, source);
                    }
                    else
                    {
                        using var select = dbConnector.DbCommand("SELECT * FROM tblCons ORDER BY PositionID ASC");
                        select.Transaction = transaction;
                        DataTable current = new();
                        using (var reader = select.ExecuteReader()) current.Load(reader);
                        CheckAliases(current);
                        if (metaData == null && current.Rows.Count != 0)
                            throw new DBConcurrencyException("Unexpected existing connections.");
                        preparedConnections = PrepareConnectionsTable(rootTreeNode, current);
                        if (dbConnector is MSSqlDatabaseConnector)
                            next = new SqlRowBaseline(preparedConnections.Copy(),
                                SqlRowBaseline.Project(rootTreeNode, current, _saveFilter), rootTreeNode.PasswordString,
                                SqlRowBaseline.Source(dbConnector.DbConnection()));
                    }
                    SqlConnectionListMetaData writtenMetaData = metaDataRetriever.WriteDatabaseMetaData(
                        rootTreeNode, dbConnector, transaction,
                        preserveLegacyRootDefaults, metaData == null, revision, sameKey);
                    dataProvider.Save(preparedConnections, transaction);
                    UpdateUpdatesTable(dbConnector, transaction);
                    if (next != null)
                    {
                        var receipt = ReadLocked(dbConnector, transaction);
                        next.ObserveCommitted(receipt);
                        rootTreeNode.PendingWrite = new WriteReceipt(writtenMetaData, receipt, next);
                    }
                    Commit(transaction);
                    Accept(rootTreeNode, writtenMetaData, next);
                }
                catch
                {
                    try { transaction.Rollback(); }
                    catch (Exception rollback) when (rollback is DbException or InvalidOperationException) { /* Preserve commit failure. */ }
                    throw;
                }

            }

            return FinishSave(rootTreeNode);
        }

        private SqlConnectionsSaveOutcome FinishSave(RootNodeInfo rootTreeNode)
        {
            try { UpdateLocalConnectionProperties(rootTreeNode); }
            catch (Exception error)
            {
                throw new InvalidOperationException("SQL committed. Local display state could not be saved. Retry to finish the local save.", error);
            }
            if (rootTreeNode.SqlRows != null) rootTreeNode.SqlRows.LocalPending = false;
            Runtime.MessageCollector.AddMessage(MessageClass.DebugMsg, "Saved connections to database");
            return SqlConnectionsSaveOutcome.DatabaseSaved;
        }

        private static void Accept(RootNodeInfo root, SqlConnectionListMetaData written, SqlRowBaseline? next)
        {
            root.CaptureSqlRootBaseline(written.Name, written.Protected, written.Export,
                written.ConfVersion, written.Port, written.Protocol, written.OverrideAliasPort, written.Revision);
            root.SqlRows = next;
            root.PendingWrite = null;
            if (next != null) next.LocalPending = true;
        }

        private static void CheckAliases(DataTable rows)
        {
            if (rows.Rows.Cast<DataRow>().Any(row => SqlAliasPortValue.Read(row["OverrideAliasPort"])))
                throw new DataException(Language.SqlAliasPortPersistenceUnsupported);
        }

        private static DataTable ReadLocked(IDatabaseConnector connector, DbTransaction transaction)
        {
            using var command = connector.DbCommand("SELECT * FROM tblCons WITH (UPDLOCK,HOLDLOCK) ORDER BY PositionID");
            command.Transaction = transaction;
            using var reader = command.ExecuteReader();
            DataTable result = new();
            result.Load(reader);
            SqlRowBaseline.SetKey(result);
            return result;
        }

        internal static bool HasUnsupportedAliasPortChoice(RootNodeInfo rootTreeNode)
        {
            // Keep this gate until the 3.1 migration and round trips have been
            // verified on both SQL Server and MySQL disposable databases. The
            // new tblRoot fields and connection-table bit are still provisional.
            return rootTreeNode.LocalOverrideAliasPort ||
                   rootTreeNode.GetRecursiveChildList().Any(info => info.LocalOverrideAliasPort);
        }

        private static bool RootBaselineMatches(RootNodeInfo rootTreeNode,
            SqlConnectionListMetaData metaData) =>
            rootTreeNode.SqlRootBaselineKnown &&
            rootTreeNode.SqlRootStoredNameBaseline == metaData.Name &&
            rootTreeNode.SqlRootStoredProtectedBaseline == metaData.Protected &&
            rootTreeNode.SqlRootStoredExportBaseline == metaData.Export &&
            rootTreeNode.SqlRootStoredVersionBaseline?.Equals(metaData.ConfVersion) == true &&
            (rootTreeNode.SqlRootStoredRevisionBaseline == metaData.Revision ||
             (rootTreeNode.SqlRows != null && rootTreeNode.SqlRootStoredRevisionBaseline < metaData.Revision)) &&
            rootTreeNode.SqlRootStoredPortBaseline == metaData.Port &&
            rootTreeNode.SqlRootStoredProtocolBaseline == metaData.Protocol &&
            rootTreeNode.SqlRootStoredOverrideAliasPortBaseline == metaData.OverrideAliasPort;

        private static bool HasFullSaveSchema(IDatabaseConnector databaseConnector)
        {
            try
            {
                using DbCommand command = databaseConnector.DbCommand(
                    "SELECT EnvironmentTags, InheritEnvironmentTags, " +
                    "RDGatewayExternalCredentialProvider, RDGatewayUserViaAPI " +
                    "FROM tblCons WHERE 1 = 0");
                command.ExecuteNonQuery();
                return true;
            }
            catch (DbException ex)
            {
                Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg,
                    $"SQL connection schema preflight failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Determines if a given property name should be only saved
        /// locally.
        /// </summary>
        /// <param name="property">
        /// The name of the property that triggered the save event
        /// </param>
        /// <returns></returns>
        private bool PropertyIsLocalOnly(string property)
        {
            return property == nameof(ConnectionInfo.OpenConnections) ||
                   property == nameof(ContainerInfo.IsExpanded) ||
                   property == nameof(ContainerInfo.Favorite);
        }

        private void UpdateLocalConnectionProperties(ContainerInfo rootNode)
        {
            IEnumerable<LocalConnectionPropertiesModel> a = rootNode.GetRecursiveChildList().Select(info => new LocalConnectionPropertiesModel
            {
                ConnectionId = info.ConstantID,
                Connected = !_saveFilter.ForceDisconnected && info.OpenConnections.Count > 0,
                Expanded = info is ContainerInfo c && c.IsExpanded,
                Favorite = info.Favorite,
            });

            string serializedProperties = _localPropertiesSerializer.Serialize(a);
            _dataProvider.Save(serializedProperties);
            Runtime.MessageCollector.AddMessage(MessageClass.DebugMsg, "Saved local connection properties");
        }

        private DataTable PrepareConnectionsTable(RootNodeInfo rootTreeNode, DataTable currentDataTable)
        {
            LegacyRijndaelCryptographyProvider cryptoProvider = new();
            DataTableSerializer serializer = new(_saveFilter, cryptoProvider, rootTreeNode.PasswordString.ConvertToSecureString());
            serializer.SetSourceDataTable(currentDataTable);
            return serializer.Serialize(rootTreeNode);
        }

        private void UpdateUpdatesTable(IDatabaseConnector databaseConnector, DbTransaction transaction)
        {
            using (DbCommand delete = databaseConnector.DbCommand("DELETE FROM tblUpdate"))
            {
                delete.Transaction = transaction;
                delete.ExecuteNonQuery();
            }
            using DbCommand dbQuery = databaseConnector.DbCommand("INSERT INTO tblUpdate (LastUpdate) VALUES(@LastUpdate)");
            dbQuery.Transaction = transaction;
            DbParameter lastUpdateParam = dbQuery.CreateParameter();
            lastUpdateParam.ParameterName = "@LastUpdate";
            // Use DBTimeStampNow() instead of DBDate() - the column is datetime type, not string
            // DBTimeStampNow() returns the database-specific .NET type: DateTime for MSSQL, MySqlDateTime for MySQL
            lastUpdateParam.Value = MiscTools.DBTimeStampNow();
            dbQuery.Parameters.Add(lastUpdateParam);
            
            dbQuery.ExecuteNonQuery();
        }

        private bool SqlUserIsReadOnly()
        {
            return Properties.OptionsDBsPage.Default.SQLReadOnly;
        }
    }
}
