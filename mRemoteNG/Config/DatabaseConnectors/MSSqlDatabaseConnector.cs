using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;
using System.Threading.Tasks;
using static BrightIdeasSoftware.TreeListView;

// ReSharper disable ArrangeAccessorOwnerBody

namespace mRemoteNG.Config.DatabaseConnectors
{
    public class MSSqlDatabaseConnector : IDatabaseConnector
    {
        private DbConnection _dbConnection { get; set; } = default!;
        private string _dbConnectionString = "";
        private readonly string _dbHost;
        private readonly string _dbCatalog;
        private readonly string _dbUsername;
        private readonly string _dbPassword;
        private readonly bool _trustServerCertificate;

        public DbConnection DbConnection()
        {
            return _dbConnection;
        }

        public DbCommand DbCommand(string dbCommand)
        {
            return new SqlCommand(dbCommand, (SqlConnection) _dbConnection);
        }

        public bool IsConnected => (_dbConnection.State == ConnectionState.Open);

        public MSSqlDatabaseConnector(string sqlServer, string catalog, string username, string password)
            : this(sqlServer, catalog, username, password, false) { }

        public MSSqlDatabaseConnector(string sqlServer, string catalog, string username, string password, bool trustServerCertificate)
        {
            _dbHost = sqlServer;
            _dbCatalog = catalog;
            _dbUsername = username;
            _dbPassword = password;
            _trustServerCertificate = trustServerCertificate;
            Initialize();
        }

        private void Initialize()
        {
            BuildSqlConnectionString();
            _dbConnection = new SqlConnection(_dbConnectionString);
        }

        private void BuildSqlConnectionString()
        {
            var builder = new SqlConnectionStringBuilder
            {
                ApplicationName = "mRemoteNG",
                DataSource = NormalizeServer(_dbHost),
                InitialCatalog = _dbCatalog,
                IntegratedSecurity = string.IsNullOrEmpty(_dbUsername),
                Encrypt = true,
                TrustServerCertificate = _trustServerCertificate,
                PacketSize = 4096
            };
            if (!builder.IntegratedSecurity)
            {
                builder.UserID = _dbUsername;
                builder.Password = _dbPassword;
            }
            _dbConnectionString = builder.ConnectionString;
        }

        private static string NormalizeServer(string server)
        {
            // Retain the legacy host:port shorthand. Leave named instances,
            // protocol prefixes, IPv6 literals and native SqlClient syntax intact.
            int colon = server.IndexOf(':');
            if (colon > 0 && colon == server.LastIndexOf(':') &&
                ushort.TryParse(server.Substring(colon + 1), out ushort port) && port > 0)
                return server.Substring(0, colon) + "," + port;
            return server;
        }

        public void Connect()
        {
            _dbConnection.Open();
        }

        public async Task ConnectAsync()
        {
            await _dbConnection.OpenAsync();
        }

        public void Disconnect()
        {
            _dbConnection.Close();
        }

        public void AssociateItemToThisConnector(DbCommand dbCommand)
        {
            dbCommand.Connection = (SqlConnection) _dbConnection;
        }

        public void Dispose()
        {
            Dispose(true);
        }

        private void Dispose(bool itIsSafeToFreeManagedObjects)
        {
            if (!itIsSafeToFreeManagedObjects) return;
            _dbConnection.Close();
            _dbConnection.Dispose();
        }
    }
}