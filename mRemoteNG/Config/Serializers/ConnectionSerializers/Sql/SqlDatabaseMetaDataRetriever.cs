using System;
using System.Collections.Generic;
using System.Linq;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security;
using mRemoteNG.App;
using mRemoteNG.App.Info;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Config.DatabaseConnectors;
using mRemoteNG.Messages;
using mRemoteNG.Security;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Tools;
using mRemoteNG.Tree.Root;
using Microsoft.Data.SqlClient;
using MySql.Data.MySqlClient;

namespace mRemoteNG.Config.Serializers.ConnectionSerializers.Sql
{
    [SupportedOSPlatform("windows")]
    public class SqlDatabaseMetaDataRetriever
    {
        public SqlConnectionListMetaData GetDatabaseMetaData(IDatabaseConnector databaseConnector, bool allowInitialization = true)
        {
            SqlConnectionListMetaData metaData;
            DbDataReader? dbDataReader = null;
            bool initializedHere = false;

            try
            {
                if (!databaseConnector.IsConnected)
                    databaseConnector.Connect();

                if (!DoesDbTableExist(databaseConnector, "tblRoot"))
                {
                    if (!allowInitialization) throw new System.Data.DataException("No connection schema is visible. Verify the database and read permissions.");
                    // Never drop connection data to repair a partial or
                    // inaccessible schema. Initialization is for empty DBs.
                    if (DoesDbTableExist(databaseConnector, "tblCons") ||
                        DoesDbTableExist(databaseConnector, "tblUpdate"))
                        throw new System.Data.DataException("SQL connection schema is incomplete.");
                    InitializeDatabaseSchema(databaseConnector);
                    initializedHere = true;
                }

                DbCommand dbCommand = databaseConnector.DbCommand("SELECT * FROM tblRoot");
                dbDataReader = dbCommand.ExecuteReader();
                if (!dbDataReader.HasRows)
                {
                    dbDataReader.Close();
                    // An empty root row set is first run only when the other
                    // expected tables exist and no connection rows could be
                    // orphaned by writing fresh root metadata.
                    if (!initializedHere)
                        throw new System.Data.DataException("SQL root metadata is missing.");
                    if (!DoesDbTableExist(databaseConnector, "tblCons") ||
                        !DoesDbTableExist(databaseConnector, "tblUpdate"))
                        throw new System.Data.DataException("SQL connection schema is incomplete.");
                    foreach (string table in new[] { "tblCons", "tblUpdate" })
                    {
                        using DbCommand count = databaseConnector.DbCommand($"SELECT COUNT(*) FROM {table}");
                        if (Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                            throw new System.Data.DataException("SQL root metadata is missing for existing data.");
                    }
                    return null;
                }
                else
                {
                    dbDataReader.Read();
                }

                Version version = new(Convert.ToString(dbDataReader["confVersion"], CultureInfo.InvariantCulture) ?? string.Empty);
                var rootColumns = Enumerable.Range(0, dbDataReader.FieldCount)
                    .Select(dbDataReader.GetName).ToArray();
                var names = new HashSet<string>(rootColumns, StringComparer.OrdinalIgnoreCase);
                string[] aliasFields = { "Port", "Protocol", "OverrideAliasPort", "Revision" };
                // Read the legacy fields by name. Unrelated columns do not turn a
                // view-only legacy table into a writable Path B table.
                bool legacyLayoutRoot = databaseConnector is MSSqlDatabaseConnector &&
                    (version == new Version(3, 1) || version == new Version(3, 2) || version == new Version(3, 6)) &&
                    names.IsSupersetOf(new[] { "Name", "Protected", "Export", "ConfVersion" }) &&
                    !names.Overlaps(aliasFields);
                if (legacyLayoutRoot && version == new Version(3, 6) && rootColumns.Length != 4)
                    throw new DataException("Unrecognized SQL 3.6 root layout.");
                if (legacyLayoutRoot && allowInitialization)
                    throw new DataException("The legacy SQL layout supports viewing only in this edition.");
                bool is31 = !legacyLayoutRoot && version.CompareTo(new Version(3, 1)) >= 0;
                if (is31 && !names.IsSupersetOf(aliasFields))
                {
                    dbDataReader.Close();
                    var connection = databaseConnector.DbConnection();
                    string target = $"{connection.DataSource}, database {connection.Database}";
                    if (databaseConnector is MSSqlDatabaseConnector)
                    {
                        try
                        {
                            using var context = databaseConnector.DbCommand(
                                "SELECT CONCAT(CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')), " +
                                "N' / ', DB_NAME(), N' / ', OBJECT_SCHEMA_NAME(OBJECT_ID(N'tblRoot')), N'.tblRoot')");
                            target += $" (resolved: {context.ExecuteScalar()})";
                        }
                        catch (DbException) { /* The open connection still identifies the requested target. */ }
                    }
                    throw new DataException($"SQL root schema is missing alias-port metadata. " +
                        $"Server: {target}. Provider: {connection.GetType().Name}. " +
                        $"Saved version: {version}. Root columns: {string.Join(", ", rootColumns)}.");
                }

                metaData = new SqlConnectionListMetaData
                {
                    Name = dbDataReader["Name"] as string ?? "",
                    Protected = dbDataReader["Protected"] as string ?? "",
                    Export = SqlAliasPortValue.Read(dbDataReader["Export"]),
                    ConfVersion = version,
                    LegacyLayoutRoot = legacyLayoutRoot,
                    Revision = is31 && dbDataReader["Revision"] != DBNull.Value
                        ? Convert.ToInt64(dbDataReader["Revision"], CultureInfo.InvariantCulture) : 0,
                    Port = is31 && dbDataReader["Port"] != DBNull.Value
                        ? Convert.ToInt32(dbDataReader["Port"], CultureInfo.InvariantCulture) : null,
                    Protocol = is31 && dbDataReader["Protocol"] != DBNull.Value
                        ? ParseRootProtocol(dbDataReader["Protocol"]) : null,
                    OverrideAliasPort = is31 && SqlAliasPortValue.Read(dbDataReader["OverrideAliasPort"])
                };
                if (metaData.Revision < 0 ||
                    (is31 && dbDataReader["Revision"] == DBNull.Value) ||
                    metaData.Port.HasValue != metaData.Protocol.HasValue ||
                    metaData.Port is < 0 or > 65535 ||
                    (metaData.OverrideAliasPort && !metaData.Port.HasValue))
                    throw new System.Data.DataException("SQL root alias-port metadata is inconsistent.");
            }
            catch (Exception ex)
            {
                Runtime.MessageCollector.AddMessage(MessageClass.ErrorMsg, $"Retrieving database version failed. {ex}");
                throw;
            }
            finally
            {
                if (dbDataReader != null && !dbDataReader.IsClosed)
                    dbDataReader.Close();
            }

            return metaData;
        }

        public void WriteDatabaseMetaData(RootNodeInfo rootTreeNode, IDatabaseConnector databaseConnector)
        {
            if (rootTreeNode == null) throw new ArgumentNullException(nameof(rootTreeNode));
            using DbTransaction transaction = databaseConnector.DbConnection()
                .BeginTransaction(System.Data.IsolationLevel.Serializable);
            WriteDatabaseMetaData(rootTreeNode, databaseConnector, transaction,
                preserveLegacyRootDefaults: false, expectEmptyRoot: true);
            transaction.Commit();
        }

        internal SqlConnectionListMetaData WriteDatabaseMetaData(RootNodeInfo rootTreeNode, IDatabaseConnector databaseConnector,
            DbTransaction transaction, bool preserveLegacyRootDefaults, bool expectEmptyRoot,
            long? lockedRevision = null, bool preserveProtection = false)
        {
            if (rootTreeNode == null) throw new ArgumentNullException(nameof(rootTreeNode));

            LegacyRijndaelCryptographyProvider cryptographyProvider = new();

            string strProtected;

            if (preserveProtection)
                strProtected = rootTreeNode.SqlRootStoredProtectedBaseline;
            else if (rootTreeNode.Password)
            {
                SecureString password = rootTreeNode.PasswordString.ConvertToSecureString();
                strProtected = cryptographyProvider.Encrypt("ThisIsProtected", password);
            }
            else
            {
                strProtected = cryptographyProvider.Encrypt("ThisIsNotProtected", Runtime.EncryptionKey);
            }
            bool export = !expectEmptyRoot && rootTreeNode.SqlRootStoredExportBaseline;
            long revision = expectEmptyRoot ? 0 : checked((lockedRevision ?? rootTreeNode.SqlRootStoredRevisionBaseline) + 1);

            if (expectEmptyRoot)
            {
                string query = databaseConnector.GetType() switch
                {
                    var type when type == typeof(MSSqlDatabaseConnector) =>
                        "SELECT TOP (1) 1 FROM tblRoot WITH (UPDLOCK, HOLDLOCK)",
                    var type when type == typeof(MySqlDatabaseConnector) =>
                        "SELECT 1 FROM tblRoot LIMIT 1 FOR UPDATE",
                    _ => throw new NotSupportedException("Unsupported SQL connection backend.")
                };
                using DbCommand check = databaseConnector.DbCommand(query);
                check.Transaction = transaction;
                using DbDataReader reader = check.ExecuteReader();
                if (reader.Read())
                    throw new DBConcurrencyException("SQL root metadata appeared before first save.");
            }
            else
            {
                if (!rootTreeNode.SqlRootBaselineKnown)
                    throw new DBConcurrencyException("SQL root metadata baseline is unknown.");
                using DbCommand delete = databaseConnector.DbCommand(
                    "DELETE FROM tblRoot WHERE " +
                    "Name = @ExpectedName AND Protected = @ExpectedProtected AND " +
                    "Export = @ExpectedExport AND ConfVersion = @ExpectedConfVersion AND " +
                    "Revision = @ExpectedRevision AND " +
                    "((Port IS NULL AND @ExpectedPort IS NULL) OR Port = @ExpectedPort) AND " +
                    "((Protocol IS NULL AND @ExpectedProtocol IS NULL) OR Protocol = @ExpectedProtocol) AND " +
                    "OverrideAliasPort = @ExpectedOverrideAliasPort");
                delete.Transaction = transaction;
                AddParameter(delete, "@ExpectedName", DbType.AnsiString,
                    rootTreeNode.SqlRootStoredNameBaseline);
                AddParameter(delete, "@ExpectedProtected", DbType.AnsiString,
                    rootTreeNode.SqlRootStoredProtectedBaseline);
                AddParameter(delete, "@ExpectedExport", DbType.Boolean,
                    rootTreeNode.SqlRootStoredExportBaseline);
                AddParameter(delete, "@ExpectedConfVersion", DbType.AnsiString,
                    rootTreeNode.SqlRootStoredVersionBaseline?.ToString() ??
                    throw new DBConcurrencyException("SQL root version baseline is unknown."));
                AddParameter(delete, "@ExpectedRevision", DbType.Int64,
                    lockedRevision ?? rootTreeNode.SqlRootStoredRevisionBaseline);

                DbParameter expectedPort = delete.CreateParameter();
                expectedPort.ParameterName = "@ExpectedPort";
                expectedPort.DbType = DbType.Int32;
                expectedPort.Value = rootTreeNode.SqlRootStoredPortBaseline.HasValue
                    ? rootTreeNode.SqlRootStoredPortBaseline.Value : DBNull.Value;
                delete.Parameters.Add(expectedPort);

                DbParameter expectedProtocol = delete.CreateParameter();
                expectedProtocol.ParameterName = "@ExpectedProtocol";
                expectedProtocol.DbType = DbType.String;
                expectedProtocol.Value = rootTreeNode.SqlRootStoredProtocolBaseline.HasValue
                    ? rootTreeNode.SqlRootStoredProtocolBaseline.Value.ToString() : DBNull.Value;
                delete.Parameters.Add(expectedProtocol);

                DbParameter expectedOverride = delete.CreateParameter();
                expectedOverride.ParameterName = "@ExpectedOverrideAliasPort";
                expectedOverride.DbType = DbType.Boolean;
                expectedOverride.Value = rootTreeNode.SqlRootStoredOverrideAliasPortBaseline;
                delete.Parameters.Add(expectedOverride);

                if (delete.ExecuteNonQuery() != 1)
                    throw new DBConcurrencyException("SQL root metadata changed since load.");
            }
            using (DbCommand cmd = databaseConnector.DbCommand(
                        "INSERT INTO tblRoot (Name, Export, Protected, ConfVersion, Port, Protocol, OverrideAliasPort, Revision) " +
                        "VALUES(@Name, @Export, @Protected, @ConfVersion, @Port, @Protocol, @OverrideAliasPort, @Revision)"))
            {
                cmd.Transaction = transaction;

                DbParameter nameParam = cmd.CreateParameter();
                nameParam.ParameterName = "@Name";
                nameParam.Value = rootTreeNode.Name;
                cmd.Parameters.Add(nameParam);

                AddParameter(cmd, "@Export", DbType.Boolean, export);

                DbParameter protectedParam = cmd.CreateParameter();
                protectedParam.ParameterName = "@Protected";
                protectedParam.Value = strProtected;
                cmd.Parameters.Add(protectedParam);

                DbParameter confVersionParam = cmd.CreateParameter();
                confVersionParam.ParameterName = "@ConfVersion";
                confVersionParam.Value = ConnectionsFileInfo.ConnectionFileVersion.ToString();
                cmd.Parameters.Add(confVersionParam);

                DbParameter portParam = cmd.CreateParameter();
                portParam.ParameterName = "@Port";
                portParam.Value = preserveLegacyRootDefaults ? DBNull.Value : rootTreeNode.Port;
                cmd.Parameters.Add(portParam);

                DbParameter protocolParam = cmd.CreateParameter();
                protocolParam.ParameterName = "@Protocol";
                protocolParam.Value = preserveLegacyRootDefaults ? DBNull.Value : rootTreeNode.Protocol.ToString();
                cmd.Parameters.Add(protocolParam);

                DbParameter overrideParam = cmd.CreateParameter();
                overrideParam.ParameterName = "@OverrideAliasPort";
                overrideParam.Value = rootTreeNode.LocalOverrideAliasPort;
                cmd.Parameters.Add(overrideParam);

                AddParameter(cmd, "@Revision", DbType.Int64, revision);

                cmd.ExecuteNonQuery();
            }
            return new SqlConnectionListMetaData
            {
                Name = rootTreeNode.Name,
                Protected = strProtected,
                Export = export,
                ConfVersion = ConnectionsFileInfo.ConnectionFileVersion,
                Port = preserveLegacyRootDefaults ? null : rootTreeNode.Port,
                Protocol = preserveLegacyRootDefaults ? null : rootTreeNode.Protocol,
                OverrideAliasPort = rootTreeNode.LocalOverrideAliasPort,
                Revision = revision
            };
        }

        private static void AddParameter(DbCommand command, string name, DbType type, object value)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.DbType = type;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        private static ProtocolType ParseRootProtocol(object value)
        {
            string name = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            if (!Enum.TryParse(name, out ProtocolType protocol) || !Enum.IsDefined(protocol))
                throw new System.Data.DataException("Invalid SQL root protocol.");
            return protocol;
        }

        private bool IsValidTableName(string tableName)
        {
            // Table names should only contain alphanumeric characters and underscores
            // This prevents SQL injection when table names must be used directly in queries
            if (string.IsNullOrWhiteSpace(tableName))
                return false;

            foreach (char c in tableName)
            {
                if (!char.IsLetterOrDigit(c) && c != '_')
                    return false;
            }

            return true;
        }

        private bool DoesDbTableExist(IDatabaseConnector databaseConnector, string tableName)
        {
            if (!IsValidTableName(tableName))
                throw new ArgumentException("Invalid SQL table name.", nameof(tableName));
            string query = databaseConnector.GetType() switch
            {
                var type when type == typeof(MSSqlDatabaseConnector) =>
                    $"SELECT 1 FROM [dbo].[{tableName}] WHERE 1 = 0",
                var type when type == typeof(MySqlDatabaseConnector) =>
                    $"SELECT 1 FROM `{tableName}` WHERE 1 = 0",
                _ => throw new NotSupportedException("Unsupported SQL connection backend.")
            };
            try
            {
                using DbCommand command = databaseConnector.DbCommand(query);
                command.ExecuteNonQuery();
                return true;
            }
            catch (SqlException ex) when (ex.Number == 208)
            {
                return false;
            }
            catch (MySqlException ex) when (ex.Number == 1146)
            {
                return false;
            }
        }

        private void InitializeDatabaseSchema(IDatabaseConnector databaseConnector)
        {
            string sql;
            
            if (databaseConnector.GetType() == typeof(MSSqlDatabaseConnector))
            {
                // *********************************
                // ********* MICROSOFT SQL *********
                // *********************************

                sql = @"
CREATE TABLE [dbo].[tblCons] (
    [ID] int NOT NULL IDENTITY(1,1),
    [ConstantID] varchar(128) NOT NULL PRIMARY KEY,
    [PositionID] int NOT NULL,
    [ParentID] varchar(128),
    [LastChange] datetime NOT NULL,
    [Name] varchar(128) NOT NULL,
    [Type] varchar(32) NOT NULL,
    [Expanded] bit NOT NULL,
    [AutomaticResize] bit NOT NULL DEFAULT ((1)),
    [CacheBitmaps] bit NOT NULL,
    [Colors] varchar(32) NOT NULL,
    [ConnectToConsole] bit NOT NULL,
    [Connected] bit NOT NULL,
    [Description] varchar(1024),
    [DisableCursorBlinking] bit NOT NULL,
    [DisableCursorShadow] bit NOT NULL,
    [DisableFullWindowDrag] bit NOT NULL,
    [DisableMenuAnimations] bit NOT NULL,
    [DisplayThemes] bit NOT NULL,
    [DisplayWallpaper] bit NOT NULL,
    [Domain] varchar(512),
    [EnableDesktopComposition] bit NOT NULL,
    [EnableFontSmoothing] bit NOT NULL,
    [ExtApp] varchar(256),
    [Favorite] tinyint NOT NULL,
    [Hostname] varchar(512),
    [Icon] varchar(128) NOT NULL,
    [LoadBalanceInfo] varchar(1024),
    [MacAddress] varchar(32),
    [OpeningCommand] varchar(512),
    [Panel] varchar(128) NOT NULL,
    [Password] varchar(1024),
    [Port] int NOT NULL,
    [OverrideAliasPort] bit NOT NULL DEFAULT ((0)),
    [PostExtApp] varchar(256),
    [PreExtApp] varchar(256),
    [Protocol] varchar(32) NOT NULL,
    [PuttySession] varchar(128),
    [RDGatewayDomain] varchar(512),
    [RDGatewayExternalCredentialProvider] varchar(256) NULL,
    [RDGatewayHostname] varchar(512),
    [RDGatewayPassword] varchar(1024),
    [RDGatewayUsageMethod] varchar(32) NOT NULL,
    [RDGatewayUseConnectionCredentials] varchar(32) NOT NULL,
    [RDGatewayUserViaAPI] varchar(512) NULL,
    [RDGatewayUsername] varchar(512),
    [RDPAlertIdleTimeout] bit NOT NULL,
    [RDPAuthenticationLevel] varchar(32) NOT NULL,
    [RDPMinutesToIdleTimeout] int NOT NULL,
    [RdpVersion] varchar(10) NULL,
    [RedirectAudioCapture] bit NOT NULL,
    [RedirectClipboard] bit NOT NULL,
    [RedirectDiskDrives] varchar(32) DEFAULT NULL,
    [RedirectDiskDrivesCustom] varchar(32) DEFAULT NULL,
    [RedirectKeys] bit NOT NULL,
    [RedirectPorts] bit NOT NULL,
    [RedirectPrinters] bit NOT NULL,
    [RedirectSmartCards] bit NOT NULL,
    [RedirectSound] varchar(64) NOT NULL,
    [RenderingEngine] varchar(32) NULL,
    [Resolution] varchar(32) NOT NULL,
    [SSHOptions] varchar(1024) NOT NULL,
    [SSHTunnelConnectionName] varchar(128) NOT NULL,
    [SoundQuality] varchar(20) NOT NULL,
    [UseCredSsp] bit NOT NULL,
    [UseEnhancedMode] bit NOT NULL,
    [UseVmId] bit NOT NULL,
    [UserField] varchar(256) NULL,
    [Username] varchar(512) NULL,
    [VNCAuthMode] varchar(10) NULL,
    [VNCColors] varchar(10) NULL,
    [VNCCompression] varchar(10) NULL,
    [VNCEncoding] varchar(20) NULL,
    [VNCProxyIP] varchar(128) NULL,
    [VNCProxyPassword] varchar(1024) NULL,
    [VNCProxyPort] int NULL,
    [VNCProxyType] varchar(20) NULL,
    [VNCProxyUsername] varchar(512) NULL,
    [VNCSmartSizeMode] varchar(20) NULL,
    [VNCViewOnly] bit NOT NULL,
    [VmId] varchar(100) NULL,
    [ICAEncryptionStrength] varchar(32) NOT NULL,
    [InheritAutomaticResize] bit NOT NULL,
    [InheritCacheBitmaps] bit NOT NULL,
    [InheritColors] bit NOT NULL,
    [InheritDescription] bit NOT NULL,
    [InheritDisableCursorBlinking] bit NOT NULL,
    [InheritDisableCursorShadow] bit NOT NULL,
    [InheritDisableFullWindowDrag] bit NOT NULL,
    [InheritDisableMenuAnimations] bit NOT NULL,
    [InheritDisplayThemes] bit NOT NULL,
    [InheritDisplayWallpaper] bit NOT NULL,
    [InheritDomain] bit NOT NULL,
    [InheritEnvironmentTags] bit NOT NULL DEFAULT ((0)),
    [InheritEnableDesktopComposition] bit NOT NULL,
    [InheritEnableFontSmoothing] bit NOT NULL,
    [InheritExtApp] bit NOT NULL,
    [InheritFavorite] bit NOT NULL,
    [InheritICAEncryptionStrength] bit NOT NULL,
    [InheritIcon] bit NOT NULL,
    [InheritLoadBalanceInfo] bit NOT NULL,
    [InheritMacAddress] bit NOT NULL,
    [InheritOpeningCommand] bit NOT NULL,
    [InheritPanel] bit NOT NULL,
    [InheritPassword] bit NOT NULL,
    [InheritPort] bit NOT NULL,
    [InheritPostExtApp] bit NOT NULL,
    [InheritPreExtApp] bit NOT NULL,
    [InheritProtocol] bit NOT NULL,
    [InheritPuttySession] bit NOT NULL,
    [InheritRDGatewayDomain] bit NOT NULL,
    [InheritRDGatewayHostname] bit NOT NULL,
    [InheritRDGatewayPassword] bit NOT NULL,
    [InheritRDGatewayUsageMethod] bit NOT NULL,
    [InheritRDGatewayUseConnectionCredentials] bit NOT NULL,
    [InheritRDGatewayExternalCredentialProvider] bit NOT NULL,
    [InheritRDGatewayUsername] bit NOT NULL,
    [InheritRDGatewayUserViaAPI] bit NOT NULL,
    [InheritRDPAlertIdleTimeout] bit NOT NULL,
    [InheritRDPAuthenticationLevel] bit NOT NULL,
    [InheritRDPMinutesToIdleTimeout] bit NOT NULL,
    [InheritRdpVersion] bit NOT NULL,
    [InheritRedirectAudioCapture] bit NOT NULL,
    [InheritRedirectClipboard] bit NOT NULL,
    [InheritRedirectDiskDrives] bit NOT NULL,
    [InheritRedirectDiskDrivesCustom] bit NOT NULL,
    [InheritRedirectKeys] bit NOT NULL,
    [InheritRedirectPorts] bit NOT NULL,
    [InheritRedirectPrinters] bit NOT NULL,
    [InheritRedirectSmartCards] bit NOT NULL,
    [InheritRedirectSound] bit NOT NULL,
    [InheritRenderingEngine] bit NOT NULL,
    [InheritResolution] bit NOT NULL,
    [InheritSSHOptions] bit NOT NULL,
    [InheritSSHTunnelConnectionName] bit NOT NULL,
    [InheritSoundQuality] bit NOT NULL,
    [InheritUseConsoleSession] bit NOT NULL,
    [InheritUseCredSsp] bit NOT NULL,
    [InheritUseRestrictedAdmin] bit NOT NULL,
    [InheritUseRCG] bit NOT NULL,
    [InheritExternalCredentialProvider] bit NOT NULL,
    [InheritUserViaAPI] bit NOT NULL,
    [UseRestrictedAdmin] bit NOT NULL,
    [UseRCG] bit NOT NULL,
    [InheritUseEnhancedMode] bit NOT NULL,
    [InheritUseVmId] bit,
    [InheritUserField] bit NOT NULL,
    [InheritUsername] bit NOT NULL,
    [InheritVNCAuthMode] bit NOT NULL,
    [InheritVNCColors] bit NOT NULL,
    [InheritVNCCompression] bit NOT NULL,
    [InheritVNCEncoding] bit NOT NULL,
    [InheritVNCProxyIP] bit NOT NULL,
    [InheritVNCProxyPassword] bit NOT NULL,
    [InheritVNCProxyPort] bit NOT NULL,
    [InheritVNCProxyType] bit NOT NULL,
    [InheritVNCProxyUsername] bit NOT NULL,
    [InheritVNCSmartSizeMode] bit NOT NULL,
    [InheritVNCViewOnly] bit NOT NULL,
    [InheritVmId] bit NOT NULL,
    [StartProgram] varchar(512) NULL,
    [StartProgramWorkDir] varchar(512) NULL,
    [EC2Region] varchar(32) NULL,
    [EC2InstanceId] varchar(32) NULL,
    [ExternalCredentialProvider] varchar(256) NULL,
    [ExternalAddressProvider] varchar(256) NULL,
    [EnvironmentTags] nvarchar(max) NULL,
    [UserViaAPI] varchar(512) NOT NULL,
) ON [PRIMARY]

CREATE TABLE [dbo].[tblRoot] (
        [Name] [varchar] (2048) NOT NULL,
        [Export] [bit] NOT NULL,
        [Protected] [varchar] (4048) NOT NULL,
        [ConfVersion] [varchar] (15) NOT NULL,
        [Port] int NULL,
        [Protocol] varchar(32) NULL,
        [OverrideAliasPort] bit NOT NULL DEFAULT ((0)),
        [Revision] bigint NOT NULL DEFAULT ((0))
) ON [PRIMARY]

CREATE TABLE [dbo].[tblUpdate] (
        [LastUpdate] [datetime] NULL
) ON [PRIMARY]
";
            }
            else if (databaseConnector.GetType() == typeof(MySqlDatabaseConnector))
            {
                // **************************
                // ********* MY SQL *********
                // **************************

                sql = @"
/*!40101 SET @OLD_CHARACTER_SET_CLIENT=@@CHARACTER_SET_CLIENT */;
/*!40101 SET @OLD_CHARACTER_SET_RESULTS=@@CHARACTER_SET_RESULTS */;
/*!40101 SET @OLD_COLLATION_CONNECTION=@@COLLATION_CONNECTION */;
/*!40101 SET NAMES utf8 */;
/*!40103 SET @OLD_TIME_ZONE=@@TIME_ZONE */;
/*!40103 SET TIME_ZONE='+00:00' */;
/*!40014 SET @OLD_UNIQUE_CHECKS=@@UNIQUE_CHECKS, UNIQUE_CHECKS=0 */;
/*!40014 SET @OLD_FOREIGN_KEY_CHECKS=@@FOREIGN_KEY_CHECKS, FOREIGN_KEY_CHECKS=0 */;
/*!40101 SET @OLD_SQL_MODE=@@SQL_MODE, SQL_MODE='NO_AUTO_VALUE_ON_ZERO' */;
/*!40111 SET @OLD_SQL_NOTES=@@SQL_NOTES, SQL_NOTES=0 */;

--
-- Table structure for table `tblCons`
--

/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!40101 SET character_set_client = utf8 */;
CREATE TABLE `tblCons` (
    `ID` int NOT NULL AUTO_INCREMENT,
    `ConstantID` varchar(128) NOT NULL,
    `PositionID` int NOT NULL,
    `ParentID` varchar(128) DEFAULT NULL,
    `LastChange` datetime NOT NULL,
    `Name` varchar(128) NOT NULL,
    `Type` varchar(32) NOT NULL,
    `Expanded` tinyint NOT NULL,
    `AutomaticResize` tinyint NOT NULL DEFAULT 1,
    `CacheBitmaps` tinyint NOT NULL,
    `Colors` varchar(32) NOT NULL,
    `ConnectToConsole` tinyint NOT NULL,
    `Connected` tinyint NOT NULL,
    `Description` varchar(1024) DEFAULT NULL,
    `DisableCursorBlinking` tinyint NOT NULL,
    `DisableCursorShadow` tinyint NOT NULL,
    `DisableFullWindowDrag` tinyint NOT NULL,
    `DisableMenuAnimations` tinyint NOT NULL,
    `DisplayThemes` tinyint NOT NULL,
    `DisplayWallpaper` tinyint NOT NULL,
    `Domain` varchar(512) DEFAULT NULL,
    `EnableDesktopComposition` tinyint NOT NULL,
    `EnableFontSmoothing` tinyint NOT NULL,
    `ExtApp` varchar(256) DEFAULT NULL,
    `Favorite` tinyint NOT NULL,
    `Hostname` varchar(512) DEFAULT NULL,
    `Icon` varchar(128) NOT NULL,
    `LoadBalanceInfo` varchar(1024) DEFAULT NULL,
    `MacAddress` varchar(32) DEFAULT NULL,
    `OpeningCommand` varchar(512) DEFAULT NULL,
    `Panel` varchar(128) NOT NULL,
    `Password` varchar(1024) DEFAULT NULL,
    `Port` int NOT NULL,
    `OverrideAliasPort` tinyint NOT NULL DEFAULT 0,
    `PostExtApp` varchar(256) DEFAULT NULL,
    `PreExtApp` varchar(256) DEFAULT NULL,
    `Protocol` varchar(32) NOT NULL,
    `PuttySession` varchar(128) DEFAULT NULL,
    `RDGatewayDomain` varchar(512) DEFAULT NULL,
    `RDGatewayExternalCredentialProvider` varchar(256) DEFAULT NULL,
    `RDGatewayHostname` varchar(512) DEFAULT NULL,
    `RDGatewayPassword` varchar(1024) DEFAULT NULL,
    `RDGatewayUsageMethod` varchar(32) NOT NULL,
    `RDGatewayUseConnectionCredentials` varchar(32) NOT NULL,
    `RDGatewayUserViaAPI` varchar(512) DEFAULT NULL,
    `RDGatewayUsername` varchar(512) DEFAULT NULL,
    `RDPAlertIdleTimeout` tinyint NOT NULL,
    `RDPAuthenticationLevel` varchar(32) NOT NULL,
    `RDPMinutesToIdleTimeout` int(11) NOT NULL,
    `RdpVersion` varchar(10) DEFAULT NULL,
    `RedirectAudioCapture` tinyint NOT NULL,
    `RedirectClipboard` tinyint NOT NULL,
    `RedirectDiskDrives` varchar(32) DEFAULT NULL,
    `RedirectDiskDrivesCustom` varchar(32) DEFAULT NULL,
    `RedirectKeys` tinyint NOT NULL,
    `RedirectPorts` tinyint NOT NULL,
    `RedirectPrinters` tinyint NOT NULL,
    `RedirectSmartCards` tinyint NOT NULL,
    `RedirectSound` varchar(64) NOT NULL,
    `RenderingEngine` varchar(32) DEFAULT NULL,
    `Resolution` varchar(32) NOT NULL,
    `SSHOptions` varchar(1024) NOT NULL,
    `SSHTunnelConnectionName` varchar(128) NOT NULL,
    `SoundQuality` varchar(20) NOT NULL,
    `UseCredSsp` tinyint NOT NULL,
    `UseEnhancedMode` tinyint NOT NULL,
    `UseVmId` tinyint NOT NULL,
    `UserField` varchar(256) DEFAULT NULL,
    `Username` varchar(512) DEFAULT NULL,
    `VNCAuthMode` varchar(10) DEFAULT NULL,
    `VNCColors` varchar(10) DEFAULT NULL,
    `VNCCompression` varchar(10) DEFAULT NULL,
    `VNCEncoding` varchar(20) DEFAULT NULL,
    `VNCProxyIP` varchar(128) DEFAULT NULL,
    `VNCProxyPassword` varchar(1024) DEFAULT NULL,
    `VNCProxyPort` int DEFAULT NULL,
    `VNCProxyType` varchar(20) DEFAULT NULL,
    `VNCProxyUsername` varchar(512) DEFAULT NULL,
    `VNCSmartSizeMode` varchar(20) DEFAULT NULL,
    `VNCViewOnly` tinyint NOT NULL,
    `VmId` varchar(512) DEFAULT NULL,
    `ICAEncryptionStrength` varchar(32) NOT NULL,
    `InheritAutomaticResize` tinyint NOT NULL,
    `InheritCacheBitmaps` tinyint NOT NULL,
    `InheritColors` tinyint NOT NULL,
    `InheritDescription` tinyint NOT NULL,
    `InheritDisableCursorBlinking` tinyint NOT NULL,
    `InheritDisableCursorShadow` tinyint NOT NULL,
    `InheritDisableFullWindowDrag` tinyint NOT NULL,
    `InheritDisableMenuAnimations` tinyint NOT NULL,
    `InheritDisplayThemes` tinyint NOT NULL,
    `InheritDisplayWallpaper` tinyint NOT NULL,
    `InheritDomain` tinyint NOT NULL,
    `InheritEnvironmentTags` tinyint NOT NULL DEFAULT 0,
    `InheritEnableDesktopComposition` tinyint NOT NULL,
    `InheritEnableFontSmoothing` tinyint NOT NULL,
    `InheritExtApp` tinyint NOT NULL,
    `InheritFavorite` tinyint NOT NULL,
    `InheritICAEncryptionStrength` tinyint NOT NULL,
    `InheritIcon` tinyint NOT NULL,
    `InheritLoadBalanceInfo` tinyint NOT NULL,
    `InheritMacAddress` tinyint NOT NULL,
    `InheritOpeningCommand` tinyint NOT NULL,
    `InheritPanel` tinyint NOT NULL,
    `InheritPassword` tinyint NOT NULL,
    `InheritPort` tinyint NOT NULL,
    `InheritPostExtApp` tinyint NOT NULL,
    `InheritPreExtApp` tinyint NOT NULL,
    `InheritProtocol` tinyint NOT NULL,
    `InheritPuttySession` tinyint NOT NULL,
    `InheritRDGatewayDomain` tinyint NOT NULL,
    `InheritRDGatewayHostname` tinyint NOT NULL,
    `InheritRDGatewayPassword` tinyint NOT NULL,
    `InheritRDGatewayUsageMethod` tinyint NOT NULL,
    `InheritRDGatewayUseConnectionCredentials` tinyint NOT NULL,
    `InheritRDGatewayExternalCredentialProvider` tinyint NOT NULL,
    `InheritRDGatewayUsername` tinyint NOT NULL,
    `InheritRDGatewayUserViaAPI` tinyint NOT NULL,
    `InheritRDPAlertIdleTimeout` tinyint NOT NULL,
    `InheritRDPAuthenticationLevel` tinyint NOT NULL,
    `InheritRDPMinutesToIdleTimeout` tinyint NOT NULL,
    `InheritRdpVersion` tinyint NOT NULL,
    `InheritRedirectAudioCapture` tinyint NOT NULL,
    `InheritRedirectClipboard` tinyint NOT NULL,
    `InheritRedirectDiskDrives` tinyint NOT NULL,
    `InheritRedirectDiskDrivesCustom` tinyint NOT NULL,
    `InheritRedirectKeys` tinyint NOT NULL,
    `InheritRedirectPorts` tinyint NOT NULL,
    `InheritRedirectPrinters` tinyint NOT NULL,
    `InheritRedirectSmartCards` tinyint NOT NULL,
    `InheritRedirectSound` tinyint NOT NULL,
    `InheritRenderingEngine` tinyint NOT NULL,
    `InheritResolution` tinyint NOT NULL,
    `InheritSSHOptions` tinyint NOT NULL,
    `InheritSSHTunnelConnectionName` tinyint NOT NULL,
    `InheritSoundQuality` tinyint NOT NULL,
    `InheritUseConsoleSession` tinyint NOT NULL,
    `InheritUseCredSsp` tinyint NOT NULL,
    `InheritUseRestrictedAdmin` tinyint NOT NULL,
    `InheritUseRCG` tinyint NOT NULL,
    `InheritExternalCredentialProvider` tinyint NOT NULL,
    `InheritUserViaAPI` tinyint NOT NULL,
    `UseRestrictedAdmin` tinyint NOT NULL,
    `UseRCG` tinyint NOT NULL,
    `InheritUseEnhancedMode` tinyint DEFAULT NULL,
    `InheritUseVmId` tinyint DEFAULT NULL,
    `InheritUserField` tinyint NOT NULL,
    `InheritUsername` tinyint NOT NULL,
    `InheritVNCAuthMode` tinyint NOT NULL,
    `InheritVNCColors` tinyint NOT NULL,
    `InheritVNCCompression` tinyint NOT NULL,
    `InheritVNCEncoding` tinyint NOT NULL,
    `InheritVNCProxyIP` tinyint NOT NULL,
    `InheritVNCProxyPassword` tinyint NOT NULL,
    `InheritVNCProxyPort` tinyint NOT NULL,
    `InheritVNCProxyType` tinyint NOT NULL,
    `InheritVNCProxyUsername` tinyint NOT NULL,
    `InheritVNCSmartSizeMode` tinyint NOT NULL,
    `InheritVNCViewOnly` tinyint NOT NULL,
    `InheritVmId` tinyint NOT NULL,
    `StartProgram` varchar(512) DEFAULT NULL,
    `StartProgramWorkDir` varchar(512) DEFAULT NULL,
    `EC2Region` varchar(32) DEFAULT NULL,
    `EC2InstanceId` varchar(32) DEFAULT NULL,
    `ExternalCredentialProvider` varchar(256) DEFAULT NULL,
    `ExternalAddressProvider` varchar(256) DEFAULT NULL,
    `EnvironmentTags` longtext CHARACTER SET utf8mb4 NULL,
    `UserViaAPI` varchar(512) NOT NULL,
    PRIMARY KEY (`ConstantID`),
    UNIQUE KEY `ID_UNIQUE` (`ID`),
    UNIQUE KEY `ConstantID_UNIQUE` (`ConstantID`)
) ENGINE=InnoDB AUTO_INCREMENT=3324 DEFAULT CHARSET=latin1;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Table structure for table `tblRoot`
--

/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!40101 SET character_set_client = utf8 */;
CREATE TABLE `tblRoot` (
    `Name` varchar(2048) NOT NULL,
    `Export` tinyint NOT NULL,
    `Protected` varchar(4048) NOT NULL,
    `ConfVersion` varchar(15) NOT NULL,
    `Port` int DEFAULT NULL,
    `Protocol` varchar(32) DEFAULT NULL,
    `OverrideAliasPort` tinyint NOT NULL DEFAULT 0,
    `Revision` bigint NOT NULL DEFAULT 0
) ENGINE=InnoDB DEFAULT CHARSET=latin1;
/*!40101 SET character_set_client = @saved_cs_client */;

--
-- Table structure for table `tblUpdate`
--

/*!40101 SET @saved_cs_client     = @@character_set_client */;
/*!40101 SET character_set_client = utf8 */;
CREATE TABLE `tblUpdate` (
    `LastUpdate` datetime(3) DEFAULT NULL
) ENGINE=InnoDB DEFAULT CHARSET=latin1;
/*!40101 SET character_set_client = @saved_cs_client */;


/*!40103 SET TIME_ZONE=@OLD_TIME_ZONE */;

/*!40101 SET SQL_MODE=@OLD_SQL_MODE */;
/*!40014 SET FOREIGN_KEY_CHECKS=@OLD_FOREIGN_KEY_CHECKS */;
/*!40014 SET UNIQUE_CHECKS=@OLD_UNIQUE_CHECKS */;
/*!40101 SET CHARACTER_SET_CLIENT=@OLD_CHARACTER_SET_CLIENT */;
/*!40101 SET CHARACTER_SET_RESULTS=@OLD_CHARACTER_SET_RESULTS */;
/*!40101 SET COLLATION_CONNECTION=@OLD_COLLATION_CONNECTION */;
/*!40111 SET SQL_NOTES=@OLD_SQL_NOTES */;
";
            }
            else
            {
                throw new Exception("Unknown database backend");
            }

            DbCommand cmd = databaseConnector.DbCommand(sql);
            cmd.ExecuteNonQuery();
        }
        
    }
}
