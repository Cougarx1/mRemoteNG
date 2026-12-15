using System.Collections.Generic;
using System.Runtime.Versioning;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Container;
using mRemoteNG.Tools;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;

namespace mRemoteNG.Config.Serializers.MiscSerializers
{
    [SupportedOSPlatform("windows")]
    public class PortScanDeserializer(ProtocolType targetProtocolType) : IDeserializer<IEnumerable<ScanHost>, ConnectionTreeModel>
    {
        private readonly ProtocolType _targetProtocolType = targetProtocolType;

        public ConnectionTreeModel Deserialize(IEnumerable<ScanHost> scannedHosts)
        {
            ConnectionTreeModel connectionTreeModel = new();
            RootNodeInfo root = new(RootNodeType.Connection);
            connectionTreeModel.AddRootNode(root);

            foreach (ScanHost host in scannedHosts)
                ImportScannedHost(host, root);

            return connectionTreeModel;
        }

        private void ImportScannedHost(ScanHost host, ContainerInfo parentContainer)
        {
            bool protocolDetected = _targetProtocolType switch
            {
                ProtocolType.SSH2 => host.Ssh,
                ProtocolType.Telnet => host.Telnet,
                ProtocolType.HTTP => host.Http,
                ProtocolType.HTTPS => host.Https,
                ProtocolType.Rlogin => host.Rlogin,
                ProtocolType.RDP => host.Rdp,
                ProtocolType.VNC or ProtocolType.ARD => host.Vnc,
                _ => false
            };

            if (!protocolDetected) return;
            string destination = host.ImportDestination;
            ConnectionInfo newConnectionInfo = new()
            {
                Name = string.Equals(destination, host.HostIp, System.StringComparison.Ordinal)
                    ? host.HostIp
                    : host.HostNameWithoutDomain,
                Hostname = destination,
                Protocol = _targetProtocolType
            };
            newConnectionInfo.SetDefaultPort();

            parentContainer.AddChild(newConnectionInfo);
        }
    }
}
