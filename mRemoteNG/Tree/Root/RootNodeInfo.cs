using System;
using System.ComponentModel;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Container;
using mRemoteNG.Tools;
using mRemoteNG.Resources.Language;
using System.Runtime.Versioning;

namespace mRemoteNG.Tree.Root
{
    [SupportedOSPlatform("windows")]
    [DefaultProperty("Name")]
    public class RootNodeInfo : ContainerInfo
    {
        private string _name = Language.Connections;
        private string _customPassword = "";

        public RootNodeInfo(RootNodeType rootType, string uniqueId)
            : base(uniqueId)
        {
            Type = rootType;
            Name = Language.Connections;
        }

        public RootNodeInfo(RootNodeType rootType)
            : this(rootType, Guid.NewGuid().ToString())
        {
        }

        #region Public Properties

        [LocalizedAttributes.LocalizedCategory(nameof(Language.Miscellaneous)),
         Browsable(true),
         LocalizedAttributes.LocalizedDefaultValue(nameof(Language.Connections)),
         LocalizedAttributes.LocalizedDisplayName(nameof(Language.Name)),
         LocalizedAttributes.LocalizedDescription(nameof(Language.PropertyDescriptionName))]
        public override string Name
        {
            get => _name;
            set => _name = value;
        }
        
        [LocalizedAttributes.LocalizedCategory(nameof(Language.Miscellaneous)),
         Browsable(true),
         LocalizedAttributes.LocalizedDisplayName(nameof(Language.PasswordProtect)),
         LocalizedAttributes.LocalizedDescription(nameof(Language.PropertyDescriptionPasswordProtect)),
         TypeConverter(typeof(MiscTools.YesNoTypeConverter))]
        public new bool Password { get; set; }

        [Browsable(false)]
        public string PasswordString
        {
            get => (Password && !string.IsNullOrEmpty(_customPassword)) ? _customPassword : DefaultPassword;
            set
            {
                _customPassword = value;
                Password = !string.IsNullOrEmpty(value) && _customPassword != DefaultPassword;
            }
        }

        [Browsable(false)] public string DefaultPassword { get; } = "mR3m"; //TODO move password away from code to settings

        [Browsable(false)] public RootNodeType Type { get; set; }

        // Keep the stored SQL root values observed at load/save. A later save
        // uses them as an optimistic concurrency condition, including paired
        // NULLs for a migrated 3.0 root.
        internal Config.Connections.SqlRowVersionStore? VersionedStore { get; set; }
        internal Config.Connections.SqlRowVersionLayout.Approval? SqlWriterOffer { get; set; }
        internal string? SqlViewReason { get; set; }
        internal Config.Connections.SqlRowBaseline? SqlRows { get; set; }
        internal Config.Connections.SqlConnectionsSaver.WriteReceipt? PendingWrite { get; set; }
        [Browsable(false)] internal bool SqlRootBaselineKnown { get; private set; }
        [Browsable(false)] internal string SqlRootStoredNameBaseline { get; private set; } = string.Empty;
        [Browsable(false)] internal string SqlRootStoredProtectedBaseline { get; private set; } = string.Empty;
        [Browsable(false)] internal bool SqlRootStoredExportBaseline { get; private set; }
        [Browsable(false)] internal bool SqlLegacyLayoutViewOnly { get; set; }
        [Browsable(false)] internal Version? SqlRootStoredVersionBaseline { get; private set; }
        [Browsable(false)] internal long SqlRootStoredRevisionBaseline { get; private set; }
        [Browsable(false)] internal int? SqlRootStoredPortBaseline { get; private set; }
        [Browsable(false)] internal ProtocolType? SqlRootStoredProtocolBaseline { get; private set; }
        [Browsable(false)] internal bool SqlRootStoredOverrideAliasPortBaseline { get; private set; }
        [Browsable(false)] internal int SqlLegacyRootPortBaseline { get; private set; }
        [Browsable(false)] internal ProtocolType SqlLegacyRootProtocolBaseline { get; private set; }

        internal void CaptureSqlRootBaseline(string storedName, string storedProtected,
            bool storedExport, Version storedVersion, int? storedPort,
            ProtocolType? storedProtocol, bool storedOverrideAliasPort, long storedRevision)
        {
            if (storedPort.HasValue != storedProtocol.HasValue)
                throw new ArgumentException("SQL root port and protocol provenance must be paired.");
            if (storedRevision < 0)
                throw new ArgumentOutOfRangeException(nameof(storedRevision));
            SqlRootStoredNameBaseline = storedName ?? throw new ArgumentNullException(nameof(storedName));
            SqlRootStoredProtectedBaseline = storedProtected ?? throw new ArgumentNullException(nameof(storedProtected));
            SqlRootStoredExportBaseline = storedExport;
            SqlRootStoredVersionBaseline = storedVersion ?? throw new ArgumentNullException(nameof(storedVersion));
            SqlRootStoredRevisionBaseline = storedRevision;
            SqlRootStoredPortBaseline = storedPort;
            SqlRootStoredProtocolBaseline = storedProtocol;
            SqlRootStoredOverrideAliasPortBaseline = storedOverrideAliasPort;
            SqlLegacyRootPortBaseline = Port;
            SqlLegacyRootProtocolBaseline = Protocol;
            SqlRootBaselineKnown = true;
        }

        internal bool HasChangedSqlLegacyRootDefaults =>
            !SqlRootBaselineKnown || SqlRootStoredPortBaseline.HasValue ||
            Port != SqlLegacyRootPortBaseline ||
            Protocol != SqlLegacyRootProtocolBaseline;

        public override TreeNodeType GetTreeNodeType()
        {
            return Type == RootNodeType.Connection
                ? TreeNodeType.Root
                : TreeNodeType.PuttyRoot;
        }
        #endregion
    }
}
