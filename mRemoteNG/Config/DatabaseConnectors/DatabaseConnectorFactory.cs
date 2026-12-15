using mRemoteNG.App;
using mRemoteNG.Security.SymmetricEncryption;
using System;
using System.Runtime.Versioning;

namespace mRemoteNG.Config.DatabaseConnectors
{
    [SupportedOSPlatform("windows")]
    public static class DatabaseConnectorFactory
    {
        internal static bool IsCertificateTrustedFor(string server) =>
            !string.IsNullOrWhiteSpace(server) &&
            string.Equals(server, Properties.OptionsDBsPage.Default.SQLTrustedCertificateHost, StringComparison.OrdinalIgnoreCase);

        public static IDatabaseConnector DatabaseConnectorFromSettings()
        {
            // TODO: add custom port handling?
            string sqlType = Properties.OptionsDBsPage.Default.SQLServerType;
            string sqlHost = Properties.OptionsDBsPage.Default.SQLHost;
            string sqlCatalog = Properties.OptionsDBsPage.Default.SQLDatabaseName;
            string sqlUsername = Properties.OptionsDBsPage.Default.SQLUser;
            string sqlPassword = SqlLoginSecret.Read(Properties.OptionsDBsPage.Default.SQLPass);

            return DatabaseConnector(sqlType, sqlHost, sqlCatalog, sqlUsername, sqlPassword, IsCertificateTrustedFor(sqlHost));
        }

        public static IDatabaseConnector DatabaseConnector(string type, string server, string database, string username, string password)
            => DatabaseConnector(type, server, database, username, password, false);

        public static IDatabaseConnector DatabaseConnector(string type, string server, string database, string username, string password, bool trustServerCertificate)
        {
            return type switch
            {
                "mysql" => new MySqlDatabaseConnector(server, database, username, password),
                "odbc" => throw new NotSupportedException("ODBC database connections are not supported for schema initialization. Please use a supported database backend."),
                "mssql" => new MSSqlDatabaseConnector(server, database, username, password, trustServerCertificate),
                _ => new MSSqlDatabaseConnector(server, database, username, password, trustServerCertificate)
            };
        }
    }
}
