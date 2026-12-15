using System;
using System.Data;
using System.Data.Common;
using System.Globalization;
using mRemoteNG.Config.DatabaseConnectors;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;
using mRemoteNG.Connection.Protocol;

namespace mRemoteNG.Config.Serializers.Versioning
{
    // Version 3.1 adds explicit SSH alias-port intent and four fields required
    // by the current SQL serializer. Existing intent stays false; nullable
    // root Port/Protocol preserve each user's legacy defaults.
    public sealed class SqlVersion30To31Upgrader(IDatabaseConnector databaseConnector) : IVersionUpgrader
    {
        private static readonly Version TargetVersion = new(3, 1);
        private readonly IDatabaseConnector _databaseConnector =
            databaseConnector ?? throw new ArgumentNullException(nameof(databaseConnector));

        public bool CanUpgrade(Version currentVersion) => currentVersion.Equals(new Version(3, 0));

        public Version Upgrade()
        {
            if (!_databaseConnector.IsConnected) _databaseConnector.Connect();
            if (_databaseConnector.GetType() == typeof(MSSqlDatabaseConnector))
            {
                // SQL Server keeps the schema and version update in one transaction.
                using DbTransaction transaction = _databaseConnector.DbConnection()
                    .BeginTransaction(IsolationLevel.Serializable);
                EnsureColumns(_databaseConnector, transaction);
                NormalizeLegacyEnvironmentTags(_databaseConnector, transaction);
                if (!HasCompatibleSchema(_databaseConnector, transaction))
                    throw new DataException("SQL 3.1 migration schema failed verification.");
                UpdateVersion(_databaseConnector, transaction);
                transaction.Commit();
            }
            else if (_databaseConnector.GetType() == typeof(MySqlDatabaseConnector))
            {
                // MySQL ALTER TABLE implicitly commits. An interrupted attempt
                // may leave the column on a 3.0 database; validate and reuse it.
                EnsureColumns(_databaseConnector, null);
                using DbTransaction transaction = _databaseConnector.DbConnection()
                    .BeginTransaction(IsolationLevel.Serializable);
                NormalizeLegacyEnvironmentTags(_databaseConnector, transaction);
                if (!HasCompatibleSchema(_databaseConnector, transaction))
                    throw new DataException("SQL 3.1 migration schema failed verification.");
                UpdateVersion(_databaseConnector, transaction);
                transaction.Commit();
            }
            else
            {
                throw new NotSupportedException("Unsupported SQL connection backend.");
            }
            return TargetVersion;
        }

        internal static bool HasCompatibleSchema(IDatabaseConnector connector) =>
            HasCompatibleSchema(connector, null);

        internal static bool HasReadableSchema(IDatabaseConnector connector) =>
            HasCompatibleSchema(connector, null, verifyDefaults: false);

        private static bool HasCompatibleSchema(IDatabaseConnector connector, DbTransaction? transaction, bool verifyDefaults = true)
        {
            bool isMsSql = connector.GetType() == typeof(MSSqlDatabaseConnector);
            bool isMySql = connector.GetType() == typeof(MySqlDatabaseConnector);
            if (!isMsSql && !isMySql) return false;
            string booleanType = isMsSql ? "bit" : "tinyint";
            return ColumnMatches(connector, transaction, "tblCons", "OverrideAliasPort", booleanType, "NO", verifyDefaults ? "0" : null) &&
                   EnvironmentTagsColumnMatches(connector, transaction) &&
                   ColumnMatches(connector, transaction, "tblCons", "InheritEnvironmentTags", booleanType, "NO", verifyDefaults ? "0" : null) &&
                   ColumnMatches(connector, transaction, "tblCons", "RDGatewayExternalCredentialProvider", "varchar", "YES", "", 256) &&
                   ColumnMatches(connector, transaction, "tblCons", "RDGatewayUserViaAPI", "varchar", "YES", "", 512) &&
                   ColumnMatches(connector, transaction, "tblRoot", "Port", "int", "YES", "") &&
                   ColumnMatches(connector, transaction, "tblRoot", "Protocol", "varchar", "YES", "", 32) &&
                   ColumnMatches(connector, transaction, "tblRoot", "OverrideAliasPort", booleanType, "NO", verifyDefaults ? "0" : null) &&
                   ColumnMatches(connector, transaction, "tblRoot", "Revision", "bigint", "NO", verifyDefaults ? "0" : null) &&
                   StoredValuesAreValid(connector, transaction);
        }

        private static bool ColumnMatches(IDatabaseConnector connector, DbTransaction? transaction,
            string table, string name, string type, string nullable, string? defaultValue,
            long minimumLength = 0)
        {
            ColumnMetadata? column = ReadColumn(connector, transaction, table, name);
            return column != null &&
                   column.DataType.Equals(type, StringComparison.OrdinalIgnoreCase) &&
                   column.Nullable.Equals(nullable, StringComparison.OrdinalIgnoreCase) &&
                   (defaultValue == null || NormalizeDefault(column.DefaultValue).Equals(defaultValue, StringComparison.OrdinalIgnoreCase)) &&
                   (minimumLength == 0 || column.MaximumLength == -1 || column.MaximumLength >= minimumLength);
        }

        private static bool EnvironmentTagsColumnMatches(IDatabaseConnector connector, DbTransaction? transaction)
        {
            ColumnMetadata? column = ReadColumn(connector, transaction, "tblCons", "EnvironmentTags");
            if (column == null || column.Nullable != "YES" ||
                !string.IsNullOrEmpty(column.DefaultValue)) return false;
            return connector.GetType() == typeof(MSSqlDatabaseConnector)
                ? column.DataType.Equals("nvarchar", StringComparison.OrdinalIgnoreCase) && column.MaximumLength == -1
                : column.DataType.Equals("longtext", StringComparison.OrdinalIgnoreCase) &&
                  column.CharacterSet.Equals("utf8mb4", StringComparison.OrdinalIgnoreCase);
        }

        private static bool StoredValuesAreValid(IDatabaseConnector connector, DbTransaction? transaction)
        {
            using (DbCommand command = connector.DbCommand(
                       "SELECT COUNT(*) FROM tblCons WHERE OverrideAliasPort IS NULL OR OverrideAliasPort NOT IN (0, 1) " +
                       "OR InheritEnvironmentTags IS NULL OR InheritEnvironmentTags NOT IN (0, 1) " +
                       "OR EnvironmentTags IS NULL"))
            {
                command.Transaction = transaction;
                if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 0) return false;
            }

            using DbCommand rootCommand = connector.DbCommand(
                "SELECT Port, Protocol, OverrideAliasPort, Revision FROM tblRoot");
            rootCommand.Transaction = transaction;
            using DbDataReader reader = rootCommand.ExecuteReader();
            if (!reader.Read()) return false;
            bool? intent;
            try { intent = SqlAliasPortValue.Read(reader[2]); }
            catch (DataException) { return false; }
            bool portNull = reader[0] == DBNull.Value;
            bool protocolNull = reader[1] == DBNull.Value;
            if (portNull != protocolNull || (intent.Value && portNull) ||
                reader[3] == DBNull.Value || Convert.ToInt64(reader[3], CultureInfo.InvariantCulture) < 0)
                return false;
            if (!portNull)
            {
                int port = Convert.ToInt32(reader[0], CultureInfo.InvariantCulture);
                string protocolName = Convert.ToString(reader[1], CultureInfo.InvariantCulture) ?? string.Empty;
                if (port is < 0 or > 65535 ||
                    !Enum.TryParse(protocolName, out ProtocolType protocol) || !Enum.IsDefined(protocol))
                    return false;
            }
            return !reader.Read();
        }

        private static void EnsureColumns(IDatabaseConnector connector, DbTransaction? transaction)
        {
            // Check every column already present before any MySQL DDL. An
            // interrupted MySQL upgrade can be resumed, but an incompatible
            // custom column must not trigger additional partial additions.
            if (!ExistingColumnsAreCompatible(connector, transaction))
                throw new DataException("Existing SQL 3.1 migration columns are incompatible.");
            EnsureColumn(connector, transaction, "tblCons", "OverrideAliasPort",
                "ALTER TABLE [dbo].[tblCons] ADD [OverrideAliasPort] bit NOT NULL " +
                "CONSTRAINT [DF_tblCons_OverrideAliasPort] DEFAULT (0) WITH VALUES",
                "ALTER TABLE tblCons ADD COLUMN `OverrideAliasPort` tinyint NOT NULL DEFAULT 0");
            EnsureColumn(connector, transaction, "tblCons", "EnvironmentTags",
                "ALTER TABLE [dbo].[tblCons] ADD [EnvironmentTags] nvarchar(max) NULL",
                "ALTER TABLE tblCons ADD COLUMN `EnvironmentTags` longtext CHARACTER SET utf8mb4 NULL");
            EnsureColumn(connector, transaction, "tblCons", "InheritEnvironmentTags",
                "ALTER TABLE [dbo].[tblCons] ADD [InheritEnvironmentTags] bit NOT NULL " +
                "CONSTRAINT [DF_tblCons_InheritEnvironmentTags] DEFAULT (0) WITH VALUES",
                "ALTER TABLE tblCons ADD COLUMN `InheritEnvironmentTags` tinyint NOT NULL DEFAULT 0");
            EnsureColumn(connector, transaction, "tblCons", "RDGatewayExternalCredentialProvider",
                "ALTER TABLE [dbo].[tblCons] ADD [RDGatewayExternalCredentialProvider] varchar(256) NULL",
                "ALTER TABLE tblCons ADD COLUMN `RDGatewayExternalCredentialProvider` varchar(256) DEFAULT NULL");
            EnsureColumn(connector, transaction, "tblCons", "RDGatewayUserViaAPI",
                "ALTER TABLE [dbo].[tblCons] ADD [RDGatewayUserViaAPI] varchar(512) NULL",
                "ALTER TABLE tblCons ADD COLUMN `RDGatewayUserViaAPI` varchar(512) DEFAULT NULL");
            EnsureColumn(connector, transaction, "tblRoot", "Port",
                "ALTER TABLE [dbo].[tblRoot] ADD [Port] int NULL",
                "ALTER TABLE tblRoot ADD COLUMN `Port` int DEFAULT NULL");
            EnsureColumn(connector, transaction, "tblRoot", "Protocol",
                "ALTER TABLE [dbo].[tblRoot] ADD [Protocol] varchar(32) NULL",
                "ALTER TABLE tblRoot ADD COLUMN `Protocol` varchar(32) DEFAULT NULL");
            EnsureColumn(connector, transaction, "tblRoot", "OverrideAliasPort",
                "ALTER TABLE [dbo].[tblRoot] ADD [OverrideAliasPort] bit NOT NULL " +
                "CONSTRAINT [DF_tblRoot_OverrideAliasPort] DEFAULT (0) WITH VALUES",
                "ALTER TABLE tblRoot ADD COLUMN `OverrideAliasPort` tinyint NOT NULL DEFAULT 0");
            EnsureColumn(connector, transaction, "tblRoot", "Revision",
                "ALTER TABLE [dbo].[tblRoot] ADD [Revision] bigint NOT NULL " +
                "CONSTRAINT [DF_tblRoot_Revision] DEFAULT (0) WITH VALUES",
                "ALTER TABLE tblRoot ADD COLUMN `Revision` bigint NOT NULL DEFAULT 0");
        }

        private static bool ExistingColumnsAreCompatible(IDatabaseConnector connector, DbTransaction? transaction)
        {
            string booleanType = connector.GetType() == typeof(MSSqlDatabaseConnector) ? "bit" : "tinyint";
            return ExistingColumnMatches(connector, transaction, "tblCons", "OverrideAliasPort", booleanType, "NO", "0") &&
                   (ReadColumn(connector, transaction, "tblCons", "EnvironmentTags") == null ||
                    EnvironmentTagsColumnMatches(connector, transaction)) &&
                   ExistingColumnMatches(connector, transaction, "tblCons", "InheritEnvironmentTags", booleanType, "NO", "0") &&
                   ExistingColumnMatches(connector, transaction, "tblCons", "RDGatewayExternalCredentialProvider", "varchar", "YES", "", 256) &&
                   ExistingColumnMatches(connector, transaction, "tblCons", "RDGatewayUserViaAPI", "varchar", "YES", "", 512) &&
                   ExistingColumnMatches(connector, transaction, "tblRoot", "Port", "int", "YES", "") &&
                   ExistingColumnMatches(connector, transaction, "tblRoot", "Protocol", "varchar", "YES", "", 32) &&
                   ExistingColumnMatches(connector, transaction, "tblRoot", "OverrideAliasPort", booleanType, "NO", "0") &&
                   ExistingColumnMatches(connector, transaction, "tblRoot", "Revision", "bigint", "NO", "0");
        }

        private static bool ExistingColumnMatches(IDatabaseConnector connector, DbTransaction? transaction,
            string table, string name, string type, string nullable, string? defaultValue, long minimumLength = 0)
        {
            return ReadColumn(connector, transaction, table, name) == null ||
                   ColumnMatches(connector, transaction, table, name, type, nullable, defaultValue, minimumLength);
        }

        private static void NormalizeLegacyEnvironmentTags(IDatabaseConnector connector, DbTransaction transaction)
        {
            // 3.0 rows had no persisted tags. The SQL deserializer casts this
            // field to string, so a NULL introduced by ADD COLUMN is invalid.
            using DbCommand command = connector.DbCommand(
                "UPDATE tblCons SET EnvironmentTags = '' WHERE EnvironmentTags IS NULL");
            command.Transaction = transaction;
            command.ExecuteNonQuery();
        }

        private static void EnsureColumn(IDatabaseConnector connector, DbTransaction? transaction,
            string table, string name, string msSqlStatement, string mySqlStatement)
        {
            if (ReadColumn(connector, transaction, table, name) != null) return;
            string statement = connector.GetType() switch
            {
                var type when type == typeof(MSSqlDatabaseConnector) => msSqlStatement,
                var type when type == typeof(MySqlDatabaseConnector) => mySqlStatement,
                _ => throw new NotSupportedException("Unsupported SQL connection backend.")
            };
            using DbCommand command = connector.DbCommand(statement);
            command.Transaction = transaction;
            command.ExecuteNonQuery();
        }

        private static ColumnMetadata? ReadColumn(IDatabaseConnector connector, DbTransaction? transaction,
            string table, string name)
        {
            string query = connector.GetType() switch
            {
                var type when type == typeof(MSSqlDatabaseConnector) =>
                    "SELECT DATA_TYPE, IS_NULLABLE, COLUMN_DEFAULT, CHARACTER_MAXIMUM_LENGTH, CHARACTER_SET_NAME FROM INFORMATION_SCHEMA.COLUMNS " +
                    $"WHERE TABLE_CATALOG = DB_NAME() AND TABLE_SCHEMA = 'dbo' AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{name}'",
                var type when type == typeof(MySqlDatabaseConnector) =>
                    "SELECT DATA_TYPE, IS_NULLABLE, COLUMN_DEFAULT, CHARACTER_MAXIMUM_LENGTH, CHARACTER_SET_NAME FROM INFORMATION_SCHEMA.COLUMNS " +
                    $"WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = '{table}' AND COLUMN_NAME = '{name}'",
                _ => throw new NotSupportedException("Unsupported SQL connection backend.")
            };
            using DbCommand command = connector.DbCommand(query);
            command.Transaction = transaction;
            using DbDataReader reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            var column = new ColumnMetadata(
                Convert.ToString(reader[0], CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader[1], CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToString(reader[2], CultureInfo.InvariantCulture) ?? string.Empty,
                reader[3] == DBNull.Value ? null : Convert.ToInt64(reader[3], CultureInfo.InvariantCulture),
                Convert.ToString(reader[4], CultureInfo.InvariantCulture) ?? string.Empty);
            if (reader.Read()) throw new DataException("Duplicate SQL alias-port column metadata.");
            return column;
        }

        private static string NormalizeDefault(string value) =>
            value.Replace("(", string.Empty).Replace(")", string.Empty).Trim();

        private static void UpdateVersion(IDatabaseConnector connector, DbTransaction transaction)
        {
            using DbCommand command = connector.DbCommand(
                "UPDATE tblRoot SET ConfVersion = @newVersion WHERE ConfVersion = @oldVersion");
            command.Transaction = transaction;
            DbParameter newVersion = command.CreateParameter();
            newVersion.ParameterName = "@newVersion";
            newVersion.DbType = DbType.String;
            newVersion.Value = TargetVersion.ToString();
            command.Parameters.Add(newVersion);
            DbParameter oldVersion = command.CreateParameter();
            oldVersion.ParameterName = "@oldVersion";
            oldVersion.DbType = DbType.String;
            oldVersion.Value = "3.0";
            command.Parameters.Add(oldVersion);
            if (command.ExecuteNonQuery() != 1)
                throw new DataException("SQL alias-port migration version update was not unique.");
        }

        private sealed record ColumnMetadata(string DataType, string Nullable, string DefaultValue,
            long? MaximumLength, string CharacterSet);
    }
}
