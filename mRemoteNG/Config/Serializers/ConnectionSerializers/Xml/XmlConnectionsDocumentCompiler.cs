using System;
using System.Linq;
using System.Runtime.Versioning;
using System.Security;
using System.Xml.Linq;
using mRemoteNG.Connection;
using mRemoteNG.Container;
using mRemoteNG.Security;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;

namespace mRemoteNG.Config.Serializers.ConnectionSerializers.Xml
{
    [SupportedOSPlatform("windows")]
    public class XmlConnectionsDocumentCompiler(ICryptographyProvider cryptographyProvider, ISerializer<ConnectionInfo, XElement> connectionNodeSerializer)
    {
        private readonly ICryptographyProvider _cryptographyProvider = cryptographyProvider ?? throw new ArgumentNullException(nameof(cryptographyProvider));
        private SecureString _encryptionKey;
        private readonly ISerializer<ConnectionInfo, XElement> _connectionNodeSerializer = connectionNodeSerializer ?? throw new ArgumentNullException(nameof(connectionNodeSerializer));

        public XDocument CompileDocument(ConnectionTreeModel connectionTreeModel, bool fullFileEncryption)
        {
            RootNodeInfo rootNodeInfo = GetRootNodeFromConnectionTreeModel(connectionTreeModel);
            return CompileDocument(rootNodeInfo, fullFileEncryption);
        }

        public XDocument CompileDocument(ConnectionInfo serializationTarget, bool fullFileEncryption)
        {
            if (serializationTarget is not RootNodeInfo && serializationTarget.Inheritance.Port &&
                serializationTarget.OverrideAliasPort && !serializationTarget.LocalOverrideAliasPort)
                throw new InvalidOperationException(
                    "A selected subtree inherits explicit SSH alias port intent from an omitted parent.");
            RootNodeInfo rootNodeInfo = GetRootNodeFromConnectionInfo(serializationTarget);
            _encryptionKey = rootNodeInfo.PasswordString.ConvertToSecureString();
            XElement rootElement = CompileRootNode(rootNodeInfo, fullFileEncryption,
                HasLocalAliasPortOverride(serializationTarget));

            CompileRecursive(serializationTarget, rootElement);
            XDeclaration xmlDeclaration = new("1.0", "utf-8", null);
            XDocument xmlDocument = new(xmlDeclaration, rootElement);
            if (fullFileEncryption)
                xmlDocument = new XmlConnectionsDocumentEncryptor(_cryptographyProvider).EncryptDocument(xmlDocument, _encryptionKey);
            return xmlDocument;
        }

        private void CompileRecursive(ConnectionInfo serializationTarget, XContainer parentElement)
        {
            XContainer newElement = parentElement;
            if (serializationTarget is not RootNodeInfo)
            {
                newElement = CompileConnectionInfoNode(serializationTarget);
                parentElement.Add(newElement);
            }

            if (serializationTarget is not ContainerInfo serializationTargetAsContainer) return;
            foreach (ConnectionInfo child in serializationTargetAsContainer.Children.ToArray())
                CompileRecursive(child, newElement);
        }

        private static RootNodeInfo GetRootNodeFromConnectionTreeModel(ConnectionTreeModel connectionTreeModel)
        {
            return (RootNodeInfo)connectionTreeModel.RootNodes.First(node => node is RootNodeInfo);
        }

        private static RootNodeInfo GetRootNodeFromConnectionInfo(ConnectionInfo connectionInfo)
        {
            while (true)
            {
                if (connectionInfo is RootNodeInfo connectionInfoAsRootNode) return connectionInfoAsRootNode;
                connectionInfo = connectionInfo?.Parent ?? new RootNodeInfo(RootNodeType.Connection);
            }
        }

        private static bool HasLocalAliasPortOverride(ConnectionInfo node)
        {
            if (node.LocalOverrideAliasPort) return true;
            if (node is not ContainerInfo container) return false;
            return container.Children.Any(HasLocalAliasPortOverride);
        }

        private XElement CompileRootNode(RootNodeInfo rootNodeInfo, bool fullFileEncryption,
            bool hasAliasPortOverride)
        {
            XmlRootNodeSerializer rootNodeSerializer = new();
            // An older 2.8 reader ignores the new node attribute. Mark only
            // affected files as 2.9 so it rejects them before it can lose an
            // explicit port 22 on a subsequent save.
            Version version = hasAliasPortOverride && _connectionNodeSerializer.Version >= new Version(2, 8)
                ? new Version(2, 9)
                : _connectionNodeSerializer.Version;
            if (hasAliasPortOverride && version < new Version(2, 9))
                throw new InvalidOperationException("This XML serializer cannot preserve explicit SSH alias port intent.");
            XElement root = rootNodeSerializer.SerializeRootNodeInfo(rootNodeInfo, _cryptographyProvider,
                version, fullFileEncryption);
            if (rootNodeInfo.LocalOverrideAliasPort)
                root.Add(new XAttribute("OverrideAliasPort", true));
            return root;
        }

        private XElement CompileConnectionInfoNode(ConnectionInfo connectionInfo)
        {
            return _connectionNodeSerializer.Serialize(connectionInfo);
        }
    }
}
