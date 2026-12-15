using System.Data;
using mRemoteNG.Config.DatabaseConnectors;
using System.Data.Common;
using System;
using mRemoteNG.Messages;
using mRemoteNG.App;
using MySql.Data.MySqlClient;
using Microsoft.Data.SqlClient;
using System.Runtime.Versioning;

namespace mRemoteNG.Config.DataProviders
{
    [SupportedOSPlatform("windows")]
    public class SqlDataProvider(IDatabaseConnector databaseConnector) : IDataProvider<DataTable>
    {
        public IDatabaseConnector DatabaseConnector { get; } = databaseConnector;

        public DataTable Load()
        {
            DataTable dataTable = new();
            System.Data.Common.DbCommand dbQuery = DatabaseConnector.DbCommand("SELECT * FROM tblCons ORDER BY PositionID ASC");
            DatabaseConnector.AssociateItemToThisConnector(dbQuery);
            if (!DatabaseConnector.IsConnected)
                OpenConnection();
            System.Data.Common.DbDataReader dbDataReader = dbQuery.ExecuteReader(CommandBehavior.CloseConnection);

            // Retain the database schema even for an empty connection table so
            // the SQL version/column gate can detect a missing marker column.
            dataTable.Load(dbDataReader);
            dbDataReader.Close();
            return dataTable;
        }

        public void Save(DataTable dataTable) => Save(dataTable, null);

        public void Save(DataTable dataTable, DbTransaction? sharedTransaction)
        {
            if (DbUserIsReadOnly())
            {
                Runtime.MessageCollector.AddMessage(MessageClass.InformationMsg, "Trying to save connections but the SQL read only checkbox is checked, aborting!");
                throw new InvalidOperationException("SQL connection saving is read only.");
            }

            if (!DatabaseConnector.IsConnected)
            {
                if (sharedTransaction != null)
                    throw new InvalidOperationException("The shared SQL transaction connection is closed.");
                OpenConnection();
            }
            DbTransaction? ownedTransaction = sharedTransaction == null
                ? DatabaseConnector.DbConnection().BeginTransaction(IsolationLevel.Serializable)
                : null;
            DbTransaction transaction = sharedTransaction ?? ownedTransaction!;
            try
            {
                if (DatabaseConnector.GetType() == typeof(MSSqlDatabaseConnector))
                {
                    SqlTransaction sqlTransaction = transaction as SqlTransaction ??
                        throw new InvalidOperationException("SQL Server transaction type mismatch.");
                    SqlConnection sqlConnection = (SqlConnection)DatabaseConnector.DbConnection();
                    using SqlCommand sqlCommand = new("SELECT * FROM tblCons", sqlConnection, sqlTransaction);
                    using SqlDataAdapter dataAdapter = new(sqlCommand);
                    using SqlCommandBuilder builder = new(dataAdapter)
                    {
                        // Reject stale snapshots instead of overwriting a
                        // destination changed by another SQL writer.
                        ConflictOption = ConflictOption.CompareAllSearchableValues
                    };
                    dataAdapter.UpdateCommand = builder.GetUpdateCommand();
                    dataAdapter.DeleteCommand = builder.GetDeleteCommand();
                    dataAdapter.InsertCommand = builder.GetInsertCommand();
                    dataAdapter.UpdateCommand.Transaction = sqlTransaction;
                    dataAdapter.DeleteCommand.Transaction = sqlTransaction;
                    dataAdapter.InsertCommand.Transaction = sqlTransaction;
                    dataAdapter.Update(dataTable);
                }
                else if (DatabaseConnector.GetType() == typeof(MySqlDatabaseConnector))
                {
                    MySqlTransaction mySqlTransaction = transaction as MySqlTransaction ??
                        throw new InvalidOperationException("MySQL transaction type mismatch.");
                    MySqlConnection dbConnection = (MySqlConnection)DatabaseConnector.DbConnection();
                    using MySqlCommand sqlCommand = new("SELECT * FROM tblCons", dbConnection, mySqlTransaction);
                    using MySqlDataAdapter dataAdapter = new(sqlCommand) { UpdateBatchSize = 1000 };
                    using MySqlCommandBuilder builder = new(dataAdapter);
                    dataAdapter.UpdateCommand = builder.GetUpdateCommand();
                    dataAdapter.DeleteCommand = builder.GetDeleteCommand();
                    dataAdapter.InsertCommand = builder.GetInsertCommand();
                    dataAdapter.UpdateCommand.Transaction = mySqlTransaction;
                    dataAdapter.DeleteCommand.Transaction = mySqlTransaction;
                    dataAdapter.InsertCommand.Transaction = mySqlTransaction;
                    dataAdapter.Update(dataTable);
                }
                else throw new NotSupportedException("Unsupported SQL connection backend.");

                ownedTransaction?.Commit();
            }
            finally
            {
                ownedTransaction?.Dispose();
            }
        }

        public void OpenConnection()
        {
            DatabaseConnector.Connect();
        }

        public void CloseConnection()
        {
            DatabaseConnector.Disconnect();
        }

        private bool DbUserIsReadOnly()
        {
            return Properties.OptionsDBsPage.Default.SQLReadOnly;
        }
    }
}
