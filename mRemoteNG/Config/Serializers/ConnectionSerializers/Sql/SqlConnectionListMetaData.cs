using System;

namespace mRemoteNG.Config.Serializers.ConnectionSerializers.Sql
{
    public class SqlConnectionListMetaData
    {
        public string Name { get; set; }
        public string Protected { get; set; }
        public bool Export { get; set; }
        public Version ConfVersion { get; set; }
        internal bool LegacyLayoutRoot { get; set; }
        public long Revision { get; set; }
        // Null Port/Protocol preserve legacy per-user root defaults until the
        // first 3.1 save after a 3.0 database migration.
        public int? Port { get; set; }
        public mRemoteNG.Connection.Protocol.ProtocolType? Protocol { get; set; }
        public bool OverrideAliasPort { get; set; }
    }
}
