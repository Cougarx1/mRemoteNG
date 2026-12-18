using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Runtime.Versioning;
using Microsoft.Data.SqlClient;
using mRemoteNG.Security;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Tree.Root;

namespace mRemoteNG.Config.Connections;

// A reduced root has no revision. Hold the complete ID/token snapshot so that even
// a new child under a locally deleted folder or a global reorder forces a reload.
[SupportedOSPlatform("windows")]
internal sealed class SqlRowVersionStore
{
    private sealed record Snapshot(DataTable Rows, DataTable View);
    private readonly string _binding;
    private readonly SqlRowBaseline _key;
    private readonly DataTable _schema;
    private Snapshot _current;
    private Snapshot? _pending;

    private SqlRowVersionStore(string binding, RootNodeInfo root, DataTable rows, DataTable view, DataTable schema)
    {
        _binding = binding;
        _schema = schema;
        _current = new Snapshot(rows, view);
        _key = new SqlRowBaseline(rows.Clone(), view.Clone(), root.PasswordString, binding);
    }

    private static DBConcurrencyException Conflict() =>
        new("SQL has changed. Export any pending edits, reload the tree and reapply your changes.");

    // A shared lock held to commit protects the immutable root without requiring write access.
    private static bool RootMatches(RootNodeInfo root, SqlConnection db, SqlTransaction? tx, bool writing)
    {
        using var cmd = new SqlCommand("SELECT Name,Protected,Export,ConfVersion FROM dbo.tblRoot" +
            (writing ? " WITH (HOLDLOCK)" : ""), db, tx);
        using var reader = cmd.ExecuteReader();
        return reader.Read() && Equals(reader[0], root.SqlRootStoredNameBaseline) &&
               Equals(reader[1], root.SqlRootStoredProtectedBaseline) &&
               Equals(reader[2], root.SqlRootStoredExportBaseline) &&
               Equals(reader[3], root.SqlRootStoredVersionBaseline?.ToString()) && !reader.Read();
    }

    private static DataTable ReadRows(SqlConnection db, SqlTransaction tx, bool writing)
    {
        using var cmd = new SqlCommand("SELECT * FROM dbo.tblCons" +
            (writing ? " WITH (UPDLOCK,HOLDLOCK)" : "") + " ORDER BY PositionID", db, tx);
        using var reader = cmd.ExecuteReader();
        DataTable rows = new() { CaseSensitive = true };
        rows.Load(reader);
        SqlRowBaseline.SetKey(rows);
        return rows;
    }

    internal static void ValidateTree(DataTable rows)
    {
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var containers = new HashSet<string>(StringComparer.Ordinal) { "0" };
        var order = new HashSet<int>();
        foreach (DataRow r in rows.Rows)
        {
            if (r["ConstantID"] is not string id || string.IsNullOrWhiteSpace(id) || id == "0" ||
                id != id.Trim() || r["ParentID"] is not string parent || !parents.TryAdd(id, parent) ||
                r["Type"] is not ("Connection" or "Container") || !order.Add((int)r["PositionID"]))
                throw new DataException("Ambiguous SQL connection identity, type or order.");
            if (Equals(r["Type"], "Container")) containers.Add(id);
        }
        var valid = new HashSet<string>(StringComparer.Ordinal) { "0" };
        foreach (string id in parents.Keys)
        {
            var path = new HashSet<string>(StringComparer.Ordinal);
            string node = id;
            while (!valid.Contains(node))
            {
                if (!path.Add(node) || !containers.Contains(parents[node]))
                    throw new DataException("SQL connection hierarchy has a missing parent, non-folder parent or cycle.");
                node = parents[node];
            }
            valid.UnionWith(path);
        }
    }

    private static DataTable Project(RootNodeInfo root, DataTable schema, SaveFilter filter)
    {
        if (!filter.SaveInheritance || !filter.SavePassword || !filter.SaveUsername ||
            !filter.SaveCredentialId || !filter.SaveDomain)
            throw new DataException("The current save policy cannot round-trip the SQL connection fields.");
        using var key = root.PasswordString.ConvertToSecureString();
        var serializer = new Serializers.ConnectionSerializers.Sql.DataTableSerializer(filter,
            new LegacyRijndaelCryptographyProvider(), key) { SerializeLocalValues = true };
        serializer.SetSourceDataTable(schema.Clone());
        var result = serializer.Serialize(root);
        result.AcceptChanges();
        ValidateTree(result);
        if (result.Rows.Count != root.GetRecursiveChildList().Count())
            throw new DataException("SQL node identities are not unique.");
        return result;
    }

    private static void VerifyProjection(DataTable rows, DataTable view)
    {
        if (!SameTreeOrder(rows, view)) throw Conflict();
        foreach (DataRow r in rows.Rows)
        {
            var node = view.Rows.Find(r["ConstantID"]);
            if (node == null || !Equals(node["ParentID"], r["ParentID"]) || !Equals(node["Type"], r["Type"]))
                throw new DataException("The SQL hierarchy would be normalized on save. Editing is disabled.");
        }
    }

    // Server positions can be sparse or start at zero. Compare sibling order
    // independently of that numbering. Reindex on structural edits only.
    internal static bool SameTreeOrder(DataTable rows, DataTable view)
    {
        if (rows.Rows.Count != view.Rows.Count) return false;
        static IEnumerable<(string, string)> Children(DataTable table) => table.Rows.Cast<DataRow>()
            .OrderBy(r => (string)r["ParentID"], StringComparer.Ordinal)
            .ThenBy(r => (int)r["PositionID"])
            .Select(r => ((string)r["ParentID"], (string)r["ConstantID"]));
        return Children(rows).SequenceEqual(Children(view));
    }

    internal static SqlRowVersionStore? Capture(RootNodeInfo root, SqlConnection db, DataTable loaded)
    {
        if (db.State != ConnectionState.Open) db.Open();
        using var tx = db.BeginTransaction(IsolationLevel.Serializable);
        if (!RootMatches(root, db, tx, false)) throw Conflict();
        var rows = ReadRows(db, tx, false);
        var access = SqlRowVersionLayout.Check(db, tx);
        using var markerCount = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.tblUpdate", db, tx);
        if ((long)markerCount.ExecuteScalar()! > 1)
            throw new SqlWriterException("SQL has more than one update marker. Check the database before editing.");
        tx.Commit();
        if (!SameRows(rows, loaded)) throw Conflict();
        ValidateTree(rows);
        using var key = root.PasswordString.ConvertToSecureString();
        var crypto = new LegacyRijndaelCryptographyProvider();
        string marker = crypto.Decrypt(root.SqlRootStoredProtectedBaseline, key);
        if (marker != (root.Password ? "ThisIsProtected" : "ThisIsNotProtected"))
            throw new DataException("SQL protection could not be verified. Editing is disabled.");
        foreach (DataRow r in rows.Rows)
            foreach (var field in new[] { "Password", "RDGatewayPassword", "VNCProxyPassword" })
                if (r[field] is string { Length: > 0 } value) crypto.Decrypt(value, key);

        // Projections must not inherit identity, read-only or NOT NULL constraints.
        DataTable schema = new() { CaseSensitive = true };
        foreach (DataColumn col in rows.Columns) schema.Columns.Add(col.ColumnName, col.DataType);
        schema.Columns.Add("OverrideAliasPort", typeof(bool));
        var view = Project(root, schema, new SaveFilter());
        VerifyProjection(rows, view);
        if (access.Offer != null)
        {
            root.SqlWriterOffer = access.Offer;
            root.SqlViewReason = "Confirm exclusive writing in SQL Server options";
            return null;
        }
        return new SqlRowVersionStore(access.Binding, root, rows, view, schema);
    }

    internal static bool SameValue(object a, object b) =>
        a is byte[] bytes && b is byte[] other ? bytes.AsSpan().SequenceEqual(other) : Equals(a, b);

    private static bool SameRows(DataTable expected, DataTable actual)
    {
        if (expected.Rows.Count != actual.Rows.Count) return false;
        foreach (DataRow row in expected.Rows)
        {
            var match = actual.Rows.Find(row["ConstantID"]);
            if (match == null) return false;
            foreach (DataColumn col in expected.Columns)
                if (!actual.Columns.Contains(col.ColumnName) ||
                    !SameValue(row[col], match[col.ColumnName])) return false;
        }
        return true;
    }

    internal bool Changed(RootNodeInfo root, SqlConnection db)
    {
        var rows = _current.Rows;
        if (!RootMatches(root, db, null, false)) return true;
        using var cmd = new SqlCommand("SELECT ConstantID,RowVersion FROM dbo.tblCons", db);
        using var reader = cmd.ExecuteReader();
        int count = 0;
        while (reader.Read())
        {
            var r = rows.Rows.Find(reader[0]);
            if (r == null || !SameValue(r["RowVersion"], reader[1])) return true;
            count++;
        }
        return count != rows.Rows.Count;
    }

    private sealed record Change(DataRow? Original, DataRow? Proposed, List<string> Fields);

    private static List<Change> Changes(Snapshot snapshot, DataTable view, string password)
    {
        List<Change> changes = new();
        bool structural = !SameTreeOrder(snapshot.View, view);
        using var key = password.ConvertToSecureString();
        var crypto = new LegacyRijndaelCryptographyProvider();
        foreach (DataRow old in snapshot.Rows.Rows)
            if (view.Rows.Find(old["ConstantID"]) == null) changes.Add(new Change(old, null, []));
        foreach (DataRow row in view.Rows)
        {
            var original = snapshot.Rows.Rows.Find(row["ConstantID"]);
            var prior = snapshot.View.Rows.Find(row["ConstantID"]);
            List<string> fields = new();
            foreach (DataColumn col in snapshot.Rows.Columns)
            {
                string name = col.ColumnName;
                object value = row[name];
                if (name is "ID" or "RowVersion" or "LastChange") continue;
                if (prior != null && name == "PositionID")
                {
                    if (structural && !Equals(original![name], value)) fields.Add(name);
                    continue;
                }
                if (prior != null)
                {
                    if (name is "ConstantID" or "Connected" or "Expanded" or "Favorite" ||
                        SameValue(value, prior[name])) continue;
                    if (name is "Password" or "VNCProxyPassword" or "RDGatewayPassword")
                    {
                        if (crypto.Decrypt(Convert.ToString(prior[name]) ?? "", key) ==
                            crypto.Decrypt(Convert.ToString(value) ?? "", key)) continue;
                    }
                }
                else if (value == DBNull.Value) continue; // Omit unmapped extensions, allow server defaults.
                if (value is string text && col.MaxLength >= 0 && text.Length > col.MaxLength)
                    throw new DataException($"SQL field {name} exceeds its {col.MaxLength} character limit.");
                fields.Add(name);
            }
            if (fields.Count == 0) continue;
            fields.Add("LastChange");
            changes.Add(new Change(original, row, fields));
        }
        return changes;
    }

    private static void Execute(SqlConnection db, SqlTransaction tx, Change change, DataTable schema)
    {
        using var cmd = new SqlCommand { Connection = db, Transaction = tx };
        using var builder = new SqlCommandBuilder();
        List<string> names = new(), parameters = new();
        foreach (string field in change.Fields)
        {
            var col = schema.Columns[field]!;
            SqlDbType type = col.DataType == typeof(string) ? SqlDbType.NVarChar :
                col.DataType == typeof(bool) ? SqlDbType.Bit :
                col.DataType == typeof(int) ? SqlDbType.Int :
                col.DataType == typeof(DateTime) ? SqlDbType.DateTime :
                throw new SqlWriterException("Unsupported SQL field type. Verify the schema before saving.");
            var p = cmd.Parameters.Add("@v" + names.Count, type);
            if (type == SqlDbType.NVarChar) p.Size = col.MaxLength;
            p.Value = change.Proposed![field];
            names.Add(builder.QuoteIdentifier(field));
            parameters.Add(p.ParameterName);
        }

        if (change.Original == null)
        {
            cmd.CommandText = $"INSERT dbo.tblCons ({string.Join(",", names)}) VALUES ({string.Join(",", parameters)})";
        }
        else
        {
            cmd.Parameters.Add("@id", SqlDbType.NVarChar, schema.Columns["ConstantID"]!.MaxLength).Value =
                change.Original["ConstantID"];
            cmd.Parameters.Add("@token", SqlDbType.Binary, 8).Value = change.Original["RowVersion"];
            cmd.CommandText = change.Proposed == null ? "DELETE FROM dbo.tblCons" :
                "UPDATE dbo.tblCons SET " + string.Join(",", names.Zip(parameters, (n, p) => n + "=" + p));
            cmd.CommandText += " WHERE ConstantID=@id AND RowVersion=@token";
        }
        cmd.CommandText += "; SELECT @@ROWCOUNT;";
        if (!Equals(cmd.ExecuteScalar(), 1)) throw Conflict();
    }

    internal static void VerifyStoredValue(object stored, object proposed)
    {
        if (!SameValue(stored, proposed))
            throw new SqlWriterException("SQL changed a value during storage. Save rolled back. Check column types and encoding before retrying.");
    }

    private static void VerifyReadback(DataTable rows, DataTable before, DataTable view, List<Change> changes)
    {
        ValidateTree(rows);
        VerifyProjection(rows, view);
        var byId = changes.ToDictionary(c => (string)(c.Original ?? c.Proposed!)["ConstantID"]);
        foreach (DataRow row in rows.Rows)
        {
            string id = (string)row["ConstantID"];
            var old = before.Rows.Find(id);
            byId.TryGetValue(id, out var change);
            if (row["ID"] is not int || row["RowVersion"] is not byte[] { Length: 8 }) throw Conflict();
            foreach (DataColumn col in rows.Columns)
            {
                string name = col.ColumnName;
                if (change != null && name == "RowVersion")
                {
                    if (old != null && SameValue(row[col], old[name])) throw Conflict();
                    continue;
                }
                if (change != null && change.Fields.Contains(name))
                {
                    if (name != "LastChange") VerifyStoredValue(row[col], change.Proposed![name]);
                }
                else if (old != null && !SameValue(row[col], old[name])) throw Conflict();
            }
        }
    }

    internal void Save(RootNodeInfo root, SqlConnection db, SaveFilter filter, Action<DbTransaction> commit)
    {
        if (root.Name != root.SqlRootStoredNameBaseline || root.HasChangedSqlLegacyRootDefaults ||
            root.ConstantID != "0" || !_key.SameKey(root.PasswordString))
            throw new DataException("SQL connection edits cannot change the root name, defaults or protection.");

        var proposed = Project(root, _schema, filter);
        var changes = Changes(_current, proposed, root.PasswordString);
        using var tx = db.BeginTransaction(IsolationLevel.Serializable);
        if (!RootMatches(root, db, tx, true)) throw Conflict();
        var live = ReadRows(db, tx, true);
        using var marker = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.tblUpdate WITH (UPDLOCK,HOLDLOCK)", db, tx);
        if ((long)marker.ExecuteScalar()! > 1 || SqlRowVersionLayout.Require(db, tx) != _binding)
            throw new DataException("SQL source or update metadata changed. Reload before saving.");

        // A lost acknowledgement is not a failed commit. Accept only the entire
        // observed receipt or the untouched original. Anything else needs recovery.
        if (_pending != null && SameRows(_pending.Rows, live))
        {
            _current = _pending;
            _pending = null;
            changes = Changes(_current, proposed, root.PasswordString);
        }
        if (!SameRows(_current.Rows, live)) throw Conflict();
        _pending = null;
        if (changes.Count == 0)
        {
            tx.Commit();
            return;
        }

        foreach (var change in changes) Execute(db, tx, change, live);
        marker.CommandText = """
            UPDATE dbo.tblUpdate SET LastUpdate=GETUTCDATE();
            IF @@ROWCOUNT=0 INSERT dbo.tblUpdate (LastUpdate) VALUES (GETUTCDATE());
            """;
        marker.ExecuteNonQuery();
        var actual = ReadRows(db, tx, true);
        VerifyReadback(actual, live, proposed, changes);
        if (!RootMatches(root, db, tx, true)) throw Conflict();
        var receipt = new Snapshot(actual, proposed);
        _pending = receipt;
        commit(tx);
        _current = receipt;
        _pending = null;
    }
}
