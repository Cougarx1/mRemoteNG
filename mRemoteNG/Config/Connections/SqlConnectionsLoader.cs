using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Security;
using mRemoteNG.Config.DatabaseConnectors;
using mRemoteNG.Config.DataProviders;
using mRemoteNG.Config.Serializers;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;
using mRemoteNG.Config.Serializers.Versioning;
using mRemoteNG.Container;
using mRemoteNG.Security;
using mRemoteNG.Security.Authentication;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Tools;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;

namespace mRemoteNG.Config.Connections
{
    [SupportedOSPlatform("windows")]
    public class SqlConnectionsLoader(
        IDeserializer<string, IEnumerable<LocalConnectionPropertiesModel>> localConnectionPropertiesDeserializer,
        IDataProvider<string> dataProvider) : IConnectionsLoader
    {
        private readonly IDeserializer<string, IEnumerable<LocalConnectionPropertiesModel>> _localConnectionPropertiesDeserializer = localConnectionPropertiesDeserializer.ThrowIfNull(nameof(localConnectionPropertiesDeserializer));

        private readonly IDataProvider<string> _dataProvider = dataProvider.ThrowIfNull(nameof(dataProvider));

        private Func<Optional<SecureString>> AuthenticationRequestor { get; set; } = () => MiscTools.PasswordDialog("", false);

        public ConnectionTreeModel Load()
        {
            using IDatabaseConnector connector = DatabaseConnectorFactory.DatabaseConnectorFromSettings();
            SqlDataProvider dataProvider = new(connector);
            SqlDatabaseMetaDataRetriever metaDataRetriever = new();
            LegacyRijndaelCryptographyProvider cryptoProvider = new();
            SqlConnectionListMetaData metaData = metaDataRetriever.GetDatabaseMetaData(connector, allowInitialization: false)
                ?? throw new InvalidOperationException("The database has no saved connection metadata.");
            RequireSupportedSqlVersion(metaData.ConfVersion);
            Optional<SecureString> decryptionKey = GetDecryptionKey(metaData);

            if (!decryptionKey.Any())
                throw new Exception("Could not load SQL connections");

            bool legacy30 = metaData.ConfVersion.Equals(new Version(3, 0));
            if (!legacy30 && !metaData.LegacyLayoutRoot && (!metaData.ConfVersion.Equals(new Version(3, 1)) ||
                !SqlVersion30To31Upgrader.HasReadableSchema(connector)))
                throw new InvalidOperationException("SQL connection schema is not supported.");
            if (metaData.LegacyLayoutRoot && metaData.ConfVersion == new Version(3, 1))
            {
                // The legacy 3.0 -> 3.1 upgrade creates this table.
                using var marker = connector.DbCommand("SELECT OBJECT_ID(N'dbo.tblExternalTools', N'U')");
                if (marker.ExecuteScalar() is not int)
                    throw new InvalidOperationException("The SQL 3.1 database layout could not be identified.");
            }
            System.Data.DataTable dataTable = dataProvider.Load();
            if (metaData.LegacyLayoutRoot && dataTable.Columns.Contains("OverrideAliasPort"))
                throw new InvalidOperationException("SQL root and connection tables have different alias-port layouts.");
            // Supply the 3.0 default only in memory. Opening a profile must
            // never install or migrate a schema on the server.
            if ((legacy30 || metaData.LegacyLayoutRoot) && !dataTable.Columns.Contains("OverrideAliasPort"))
            {
                var alias = new System.Data.DataColumn("OverrideAliasPort", typeof(bool)) { DefaultValue = false };
                dataTable.Columns.Add(alias);
            }
            // Recheck after the password prompt and row read. Do not mix different revisions.
            if (connector is MSSqlDatabaseConnector && !legacy30 && !metaData.LegacyLayoutRoot)
            {
                var check = metaDataRetriever.GetDatabaseMetaData(connector, allowInitialization: false);
                if (check == null || check.Revision != metaData.Revision || check.Protected != metaData.Protected ||
                    check.ConfVersion != metaData.ConfVersion || check.Name != metaData.Name ||
                    check.Port != metaData.Port || check.Protocol != metaData.Protocol ||
                    check.Export != metaData.Export || check.OverrideAliasPort != metaData.OverrideAliasPort)
                    throw new System.Data.DBConcurrencyException("SQL changed while loading. Refresh again.");
            }
            if (metaData.LegacyLayoutRoot && metaData.ConfVersion == new Version(3, 6) &&
                dataTable.Columns["RowVersion"]?.DataType != typeof(byte[]))
                throw new System.Data.DataException("Unrecognized SQL 3.6 connection layout.");
            DataTableDeserializer deserializer = new(cryptoProvider, decryptionKey.First());
            ConnectionTreeModel connectionTree = deserializer.Deserialize(dataTable);
            RootNodeInfo root = (RootNodeInfo)connectionTree.RootNodes.First(i => i is RootNodeInfo);
            ApplyRootMetadata(root, metaData);
            if (connector is MSSqlDatabaseConnector && !legacy30 && !metaData.LegacyLayoutRoot)
            {
                SqlRowBaseline.SetKey(dataTable);
                root.SqlRows = new SqlRowBaseline(dataTable,
                    SqlRowBaseline.Project(root, dataTable, new SaveFilter()), root.PasswordString,
                    SqlRowBaseline.Source(connector.DbConnection()));
            }
            if (metaData.LegacyLayoutRoot && Properties.OptionsDBsPage.Default.SQLReadOnly)
                root.SqlViewReason = "Read only selected";
            if (metaData.LegacyLayoutRoot && (metaData.ConfVersion == new Version(3, 2) ||
                metaData.ConfVersion == new Version(3, 6)) && !Properties.OptionsDBsPage.Default.SQLReadOnly &&
                connector.DbConnection() is Microsoft.Data.SqlClient.SqlConnection db)
            {
                try
                {
                    SqlRowBaseline.SetKey(dataTable);
                    root.VersionedStore = SqlRowVersionStore.Capture(root, db, dataTable);
                    root.SqlLegacyLayoutViewOnly = root.VersionedStore == null;
                }
                catch (Exception ex) when (ex is System.Data.DataException or System.Data.Common.DbException
                    or System.IO.IOException or UnauthorizedAccessException or ArgumentException or
                    InvalidOperationException or EncryptionException)
                {
                    root.SqlViewReason = SqlWriterException.ViewReason(ex);
                    App.Runtime.MessageCollector?.AddMessage(Messages.MessageClass.InformationMsg,
                        $"SQL view-only ({ex.GetType().Name}). {root.SqlViewReason}");
                }
            }
            ApplyLocalConnectionProperties(root);
            return connectionTree;
        }

        internal static void ApplyRootMetadata(RootNodeInfo root, SqlConnectionListMetaData metaData)
        {
            root.SqlLegacyLayoutViewOnly = metaData.LegacyLayoutRoot;
            root.Name = metaData.Name;
            if (metaData.Protocol.HasValue) root.Protocol = metaData.Protocol.Value;
            if (metaData.Port.HasValue) root.Port = metaData.Port.Value;
            root.OverrideAliasPort = metaData.OverrideAliasPort;
            root.CaptureSqlRootBaseline(metaData.Name, metaData.Protected, metaData.Export,
                metaData.ConfVersion, metaData.Port, metaData.Protocol,
                metaData.OverrideAliasPort, metaData.Revision);
        }

        internal static void RequireSupportedSqlVersion(Version version)
        {
            if (version.CompareTo(new Version(3, 0)) < 0)
                throw new InvalidOperationException("SQL versions before 3.0 require a separately validated migration.");
        }

        private Optional<SecureString> GetDecryptionKey(SqlConnectionListMetaData metaData)
        {
            LegacyRijndaelCryptographyProvider cryptographyProvider = new();
            string cipherText = metaData.Protected;
            PasswordAuthenticator authenticator = new(cryptographyProvider, cipherText, AuthenticationRequestor);
            bool authenticated = authenticator.Authenticate(new RootNodeInfo(RootNodeType.Connection).DefaultPassword.ConvertToSecureString());

            return authenticated ? authenticator.LastAuthenticatedPassword : Optional<SecureString>.Empty;
        }

        private void ApplyLocalConnectionProperties(ContainerInfo rootNode)
        {
            string localPropertiesXml = _dataProvider.Load();
            IEnumerable<LocalConnectionPropertiesModel> localConnectionProperties = _localConnectionPropertiesDeserializer.Deserialize(localPropertiesXml);

            rootNode
                .GetRecursiveChildList()
                .Join(localConnectionProperties,
                      con => con.ConstantID,
                      locals => locals.ConnectionId,
                      (con, locals) => new {Connection = con, LocalProperties = locals})
                .ForEach(x =>
                {
                    x.Connection.PleaseConnect = x.LocalProperties.Connected;
                    x.Connection.Favorite = x.LocalProperties.Favorite;
                    if (x.Connection is ContainerInfo container)
                        container.IsExpanded = x.LocalProperties.Expanded;
                });
        }

    }
}
