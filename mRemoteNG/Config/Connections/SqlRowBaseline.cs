using System;
using System.Data;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.Versioning;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;
using mRemoteNG.Security;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Tree.Root;

namespace mRemoteNG.Config.Connections
{
    // Keep server bytes separate from the client's normalized projection. SQL defaults,
    // inheritance, and randomized encryption make a projection unsuitable as a server CAS.
    [SupportedOSPlatform("windows")]
    internal sealed class SqlRowBaseline
    {
        private static readonly byte[] ProcessKey = RandomNumberGenerator.GetBytes(32);
        private static byte[] Tag(string value) =>
            HMACSHA256.HashData(ProcessKey, Encoding.UTF8.GetBytes(value));
        private readonly byte[] _keyTag;
        private readonly DataTable _loaded;
        private readonly DataTable _view;
        private readonly string _source;
        private readonly System.Collections.Generic.HashSet<string> _written = new();
        internal void ObserveCommitted(DataTable committed)
        {
            // SQL datetime rounds to 1/300 s. Retain actual server values for our own
            // writes only. Unseen updates stay stale until a clean refresh.
            foreach (DataRow row in committed.Rows)
            {
                string id = (string)row["ConstantID"];
                if (NeedsRefresh && !_written.Contains(id)) continue;
                _loaded.Rows.Find(id)?.Delete();
                _loaded.ImportRow(row);
            }
            _loaded.AcceptChanges();
            _written.Clear();
        }

        internal bool NeedsRefresh { get; private set; }
        internal bool LocalPending { get; set; }

        internal SqlRowBaseline(DataTable loaded, DataTable view, string password, string source)
        {
            _loaded = loaded;
            _view = view;
            _keyTag = Tag(password);
            _source = source;
        }

        internal static void SetKey(DataTable rows) => rows.PrimaryKey = new[] { rows.Columns["ConstantID"]! };
        internal static string Source(System.Data.Common.DbConnection db) => db.DataSource + "\0" + db.Database;
        internal bool Matches(DataTable proposal, string password, string source) =>
            _source == source && SameKey(password) && SameRows(_view, proposal, password);

        internal bool SameKey(string password) => CryptographicOperations.FixedTimeEquals(_keyTag, Tag(password));

        internal static DataTable Project(RootNodeInfo root, DataTable schema, SaveFilter filter)
        {
            using var key = root.PasswordString.ConvertToSecureString();
            var serializer = new DataTableSerializer(filter, new LegacyRijndaelCryptographyProvider(), key);
            serializer.SetSourceDataTable(schema.Clone());
            var view = serializer.Serialize(root);
            view.AcceptChanges();
            return view;
        }

        private static bool Equal(DataRow? a, DataRow? b, string? password = null)
        {
            if (a == null || b == null) return a == b;
            foreach (DataColumn column in a.Table.Columns)
            {
                string name = column.ColumnName;
                // The serializer stamps every projected row. Only ignore the generated
                // timestamp on the client side. Server timestamps still participate in CAS.
                if (name == "ID" || (password != null && name == "LastChange") || Equals(a[name], b[name])) continue;
                if (password != null && name is "Password" or "VNCProxyPassword" or "RDGatewayPassword")
                {
                    using var key = password.ConvertToSecureString();
                    var crypto = new LegacyRijndaelCryptographyProvider();
                    if (crypto.Decrypt(a[name].ToString(), key) == crypto.Decrypt(b[name].ToString(), key)) continue;
                }
                return false;
            }
            return true;
        }

        internal static bool SameRows(DataTable a, DataTable b, string? password = null) =>
            a.Rows.Count == b.Rows.Count && a.Rows.Cast<DataRow>().All(row =>
                Equal(row, b.Rows.Find(row["ConstantID"]), password));

        // Called with root and connection locks held. Apply only the local delta
        // to live rows. Never advance an unseen remote row's baseline until reload.
        internal SqlRowBaseline Merge(DataTable live, DataTable proposed, string password, string source)
        {
            if (_source != source) throw new DBConcurrencyException("SQL source changed. Reload before saving.");
            bool rekey = !SameKey(password);
            bool remote = !SameRows(_loaded, live);
            if (rekey && remote) throw new DBConcurrencyException("Reload before changing shared protection.");
            var next = _loaded.Copy();
            var result = new SqlRowBaseline(next, proposed, password, source) { NeedsRefresh = remote };
            var ids = _view.Rows.Cast<DataRow>().Concat(proposed.Rows.Cast<DataRow>())
                .Select(row => (string)row["ConstantID"]).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (string id in ids)
            {
                var old = _view.Rows.Find(id);
                var edited = proposed.Rows.Find(id);
                if (!rekey && Equal(old, edited, password)) continue;
                var original = _loaded.Rows.Find(id);
                var current = live.Rows.Find(id);
                if (!Equal(original, current) || (old == null && original != null))
                    throw new DBConcurrencyException("SQL conflict. A connection you edited was changed or deleted. Export your edits and reload.");
                result._written.Add(id);
                foreach (DataTable target in new[] { live, next })
                {
                    var row = target.Rows.Find(id);
                    if (edited == null) { row?.Delete(); continue; }
                    bool insert = row == null;
                    row ??= target.NewRow();
                    foreach (DataColumn column in target.Columns)
                    {
                        string name = column.ColumnName;
                        if (column.ReadOnly || name == "ID") continue;
                        if (insert || rekey || !Equals(old![name], edited[name])) row[name] = edited[name];
                    }
                    if (insert) target.Rows.Add(row);
                }
            }
            // A concurrent delete or move must not orphan another user's child.
            foreach (DataRow row in live.Rows)
            {
                if (row.RowState == DataRowState.Deleted) continue;
                var at = row;
                for (int depth = 0; ; depth++)
                {
                    string parent = (string)at["ParentID"];
                    if (parent == "0" || parent.Length == 0) break;
                    at = live.Rows.Find(parent);
                    if (at == null || !Equals(at["Type"], "Container") || depth >= live.Rows.Count)
                        throw new DBConcurrencyException("SQL hierarchy changed. Export your edits and reload.");
                }
            }
            next.AcceptChanges();
            return result;
        }
    }
}
