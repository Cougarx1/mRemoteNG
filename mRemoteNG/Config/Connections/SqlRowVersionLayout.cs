using System;
using System.Data;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Data.SqlClient;

namespace mRemoteNG.Config.Connections;

// Never store a write decision in the shared database. Administrator policy takes precedence.
[SupportedOSPlatform("windows")]
internal static class SqlRowVersionLayout
{
    private static string BindingFile => Path.Combine(
        Path.GetDirectoryName(typeof(SqlRowVersionLayout).Assembly.Location)!, "mRemoteNG.SqlRowVersion.sha256");

    // Ordered names, types, sizes, identity, nullability, collation and default expressions.
    // Only this lab-qualified contract is eligible for interactive authorization.
    internal const string QualifiedShape = "504B6739F64B899DB79907FFA0A1DCED162B28FE0EF7E3110C797B9783616C8A";
    internal sealed record Approval(string Fingerprint, string Account);
    internal sealed record Access(string Binding, Approval? Offer);

    // Names, ordering, storage, collation, generated fields and defaults are all part
    // of the pin. Indexes and object/column permissions are checked independently.
    private const string Inspect = """
        DECLARE @r int=OBJECT_ID(N'dbo.tblRoot',N'U'),
                @c int=OBJECT_ID(N'dbo.tblCons',N'U'), @u int=OBJECT_ID(N'dbo.tblUpdate',N'U');
        IF @r IS NULL OR @c IS NULL OR @u IS NULL
          OR ISNULL(OBJECT_ID(N'tblRoot'),-1)<>@r OR ISNULL(OBJECT_ID(N'tblCons'),-1)<>@c
          OR ISNULL(OBJECT_ID(N'tblUpdate'),-1)<>@u
          OR OBJECT_ID(N'dbo.tblExternalTools',N'U') IS NULL
          OR ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability')),N'')<>N'READ_WRITE'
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
          @r,@c,@u,DB_ID(),CONVERT(nvarchar(30),create_date,126)
          FROM sys.databases WHERE database_id=DB_ID();
        """;

    private static (string Pin, string Shape, string Account) ComputeBinding(SqlConnection db, SqlTransaction? tx)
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
        return (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString()))),
            reader.GetString(0), reader.GetString(1));
    }

    // Only the current Windows identity can request a fingerprint. This command
    // never opens a connection tree, changes a database or installs a binding.
    internal static string Fingerprint(string server, string database)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        using var connector = new DatabaseConnectors.MSSqlDatabaseConnector(server, database, "", "");
        connector.Connect();
        return ComputeBinding((SqlConnection)connector.DbConnection(), null).Pin;
    }

    internal static Access Check(SqlConnection db, SqlTransaction tx)
    {
        var (pin, shape, account) = ComputeBinding(db, tx);
        string? policy;
        try { policy = File.ReadAllText(BindingFile).Trim(); }
        catch (FileNotFoundException) { policy = null; } // Access failures must not bypass policy.
        return DecideWithPolicy(pin, shape, account, policy,
            Properties.OptionsDBsPage.Default.SQLWriterApproval, MachineRequiresBinding());
    }

    // This administrator policy lives outside the launcher's MSI component.
    // Never cache it. A grant must be current on both load and save.
    private static bool MachineRequiresBinding()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey(@"SOFTWARE\Policies\Praetorian Systems\mRemoteNG", false);
            const string name = "RequireSqlBinding";
            if (key == null || !Array.Exists(key.GetValueNames(), x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
                return false;
            if (key.GetValueKind(name) != RegistryValueKind.DWord)
                throw new SqlWriterException("Invalid administrator SQL policy. Contact the administrator.");
            return ValidatePolicy(key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        }
        catch (System.Security.SecurityException)
        {
            throw new SqlWriterException("Cannot verify administrator SQL policy. Contact the administrator.");
        }
    }

    internal static bool ValidatePolicy(object? value) => value switch
    {
        0 => false,
        1 => true,
        _ => throw new SqlWriterException("Invalid administrator SQL policy. Contact the administrator.")
    };

    internal static Access DecideWithPolicy(string pin, string shape, string account, string? policy,
        string? approved, bool requireBinding)
    {
        if (requireBinding && policy == null)
            throw new SqlWriterException("Administrator SQL binding required. Verify the source before rebinding.");
        return Decide(pin, shape, account, policy, approved);
    }

    internal static Access Decide(string pin, string shape, string account, string? policy, string? approved)
    {
        if (policy != null)
        {
            if (policy != pin)
                throw new SqlWriterException("SQL binding mismatch. Verify the source, account and schema before rebinding.");
            return new Access("managed:" + pin, null);
        }
        if (shape != QualifiedShape)
            throw new SqlWriterException("This SQL layout has not been qualified for interactive editing.");
        return new Access("user:" + pin, approved == pin ? null : new Approval(pin, account));
    }

    internal static string Require(SqlConnection db, SqlTransaction tx)
    {
        var access = Check(db, tx);
        if (access.Offer != null) throw new SqlWriterException("SQL write approval changed. Reload before saving.");
        return access.Binding;
    }
}
