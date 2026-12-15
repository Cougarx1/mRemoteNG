using System;
using System.Data;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

namespace mRemoteNG.Config.Connections;

// Keep the decision outside the shared database. No binding is shipped. An administrator
// can pin one separately qualified, exclusively managed source beside the application.
[SupportedOSPlatform("windows")]
internal static class SqlRowVersionLayout
{
    private static string BindingFile => Path.Combine(
        Path.GetDirectoryName(typeof(SqlRowVersionLayout).Assembly.Location)!, "mRemoteNG.SqlRowVersion.sha256");

    internal static bool Configured => File.Exists(BindingFile);

    // Names, ordering, storage, collation, generated fields and defaults are all part
    // of the pin. Indexes and object/column permissions are checked independently.
    private const string Inspect = """
        DECLARE @r int=OBJECT_ID(N'dbo.tblRoot',N'U'),
                @c int=OBJECT_ID(N'dbo.tblCons',N'U'), @u int=OBJECT_ID(N'dbo.tblUpdate',N'U');
        IF @r IS NULL OR @c IS NULL OR @u IS NULL
          OR ISNULL(OBJECT_ID(N'tblRoot'),-1)<>@r OR ISNULL(OBJECT_ID(N'tblCons'),-1)<>@c
          OR ISNULL(OBJECT_ID(N'tblUpdate'),-1)<>@u
          OR OBJECT_ID(N'dbo.tblExternalTools',N'U') IS NULL
          OR DATABASEPROPERTYEX(DB_NAME(),'Updateability')<>N'READ_WRITE'
          OR EXISTS (SELECT 1 FROM sys.tables WHERE object_id IN (@r,@c,@u)
                     AND (temporal_type<>0 OR is_memory_optimized=1))
          OR EXISTS (SELECT 1 FROM sys.triggers WHERE parent_id IN (@r,@c,@u) AND is_disabled=0)
          OR EXISTS (SELECT 1 FROM sys.foreign_keys WHERE parent_object_id IN (@r,@c,@u)
                     OR referenced_object_id IN (@r,@c,@u))
          OR EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id IN (@r,@c,@u))
          OR EXISTS (SELECT 1 FROM sys.security_predicates WHERE target_object_id IN (@r,@c,@u))
          OR (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN (@r,@c,@u) AND index_id>0)<>1
          OR NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=@c AND is_primary_key=1
                         AND type=1 AND is_disabled=0 AND has_filter=0 AND ignore_dup_key=0)
          OR (SELECT COUNT(*) FROM sys.index_columns WHERE object_id=@c AND index_id=1)<>1
          OR INDEX_COL(N'dbo.tblCons',1,1)<>N'ConstantID'
          OR NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id=@c AND name=N'RowVersion'
                         AND system_type_id=189 AND is_nullable=0)
          OR EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id IN (@r,@c,@u)
                     AND (c.is_computed=1 OR c.is_hidden=1 OR c.is_masked=1 OR c.encryption_type IS NOT NULL
                       OR c.generated_always_type<>0 OR c.user_type_id<>c.system_type_id))
          RETURN;
        IF EXISTS (SELECT 1 FROM (VALUES(N'dbo.tblRoot'),(N'dbo.tblCons'),(N'dbo.tblUpdate')) o(n)
                   CROSS JOIN (VALUES('VIEW DEFINITION'),('SELECT'),('INSERT'),('UPDATE'),('DELETE')) p(n)
                   WHERE (p.n IN ('SELECT','VIEW DEFINITION') OR o.n=N'dbo.tblCons'
                          OR (o.n=N'dbo.tblUpdate' AND p.n IN ('INSERT','UPDATE')))
                     AND ISNULL(HAS_PERMS_BY_NAME(o.n,'OBJECT',p.n),0)<>1)
          OR EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id IN (@r,@c,@u)
                     AND (ISNULL(HAS_PERMS_BY_NAME(N'dbo.'+OBJECT_NAME(c.object_id),'OBJECT','SELECT',c.name,'COLUMN'),0)<>1
                       OR (c.object_id<>@r AND ISNULL(HAS_PERMS_BY_NAME(N'dbo.'+OBJECT_NAME(c.object_id),'OBJECT','UPDATE',c.name,'COLUMN'),0)<>1)))
        BEGIN
          SELECT CAST(NULL AS varchar(64));
          RETURN;
        END;
        SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(nvarchar(max),(
          SELECT CASE c.object_id WHEN @r THEN 1 WHEN @c THEN 2 ELSE 3 END AS t,
                 c.name,c.system_type_id,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,
                 c.collation_name,dc.definition
          FROM sys.columns c LEFT JOIN sys.default_constraints dc ON c.default_object_id=dc.object_id
          WHERE c.object_id IN (@r,@c,@u) ORDER BY t,c.column_id FOR JSON PATH))),2),
          SUSER_SNAME(),USER_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),DB_NAME(),
          @r,@c,@u;
        """;

    private static string ComputeBinding(SqlConnection db, SqlTransaction? tx)
    {
        using var cmd = new SqlCommand(Inspect, db, tx);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw new SqlWriterException("Check SQL schema compatibility and object visibility.");
        if (reader.IsDBNull(0)) throw new SqlWriterException("SQL permissions are insufficient. Check the writer grants.");
        var identity = new StringBuilder(SqlRowBaseline.Source(db));
        for (int i = 0; i < reader.FieldCount; i++)
        {
            if (reader.IsDBNull(i)) throw new SqlWriterException("SQL identity is incomplete. Verify the login and database user.");
            identity.Append('\0').Append(reader.GetValue(i));
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())));
    }

    // Only the current Windows identity can request a fingerprint. This command
    // never opens a connection tree, changes a database or installs a binding.
    internal static string Fingerprint(string server, string database)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        using var connector = new DatabaseConnectors.MSSqlDatabaseConnector(server, database, "", "");
        connector.Connect();
        return ComputeBinding((SqlConnection)connector.DbConnection(), null);
    }

    internal static string Require(SqlConnection db, SqlTransaction tx)
    {
        var pin = ComputeBinding(db, tx);
        if (!Configured || !string.Equals(File.ReadAllText(BindingFile).Trim(), pin, StringComparison.Ordinal))
            throw new SqlWriterException("SQL binding mismatch. Verify the source, account and schema before rebinding.");
        return pin;
    }
}
