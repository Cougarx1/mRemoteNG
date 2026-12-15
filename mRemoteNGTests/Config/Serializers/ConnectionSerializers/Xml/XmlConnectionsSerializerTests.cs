using mRemoteNG.Connection;
using mRemoteNG.Container;
using mRemoteNG.Security;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;
using NUnit.Framework;
using System.Linq;
using System;
using System.Xml;
using System.Xml.Linq;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Xml;
using mRemoteNG.Connection.Protocol;

namespace mRemoteNGTests.Config.Serializers.ConnectionSerializers.Xml;

public class XmlConnectionsSerializerTests
{
    private XmlConnectionsSerializer _serializer;
    private ConnectionTreeModel _connectionTreeModel;
    private ICryptographyProvider _cryptographyProvider;


    [SetUp]
    public void Setup()
    {
        _connectionTreeModel = SetupConnectionTreeModel();
        _cryptographyProvider = new AeadCryptographyProvider();
        var connectionNodeSerializer = new XmlConnectionNodeSerializer28(
            _cryptographyProvider,
            _connectionTreeModel.RootNodes.OfType<RootNodeInfo>().First().PasswordString.ConvertToSecureString(),
            new SaveFilter());
        _serializer = new XmlConnectionsSerializer(_cryptographyProvider, connectionNodeSerializer);
    }

    [Test]
    public void ChildNestingSerializedCorrectly()
    {
        var serializedConnections = _serializer.Serialize(_connectionTreeModel);
        var xmlDoc = SecureXmlHelper.LoadXmlFromString(serializedConnections);
        var nodeCon4 = xmlDoc.DocumentElement?.SelectSingleNode("Node[@Name='folder2']/Node[@Name='folder3']/Node[@Name='con4']");
        Assert.That(nodeCon4, Is.Not.Null);
    }

    [Test]
    public void SingleConnectionSerializedCorrectly()
    {
        var connectionInfo = new ConnectionInfo { Name = "myConnection" };
        var serializedConnections = _serializer.Serialize(connectionInfo);
        var xmlDoc = SecureXmlHelper.LoadXmlFromString(serializedConnections);
        var connectionNode = xmlDoc.DocumentElement?.SelectSingleNode($"Node[@Name='{connectionInfo.Name}']");
        Assert.That(connectionNode, Is.Not.Null);
    }

    [TestCase("Username", "")]
    [TestCase("Domain", "")]
    [TestCase("Password", "")]
    [TestCase("InheritAutomaticResize", null)]
    public void SerializerRespectsSaveFilterSettings(string attributeName, string expectedValue)
    {
        var connectionNodeSerializer = new XmlConnectionNodeSerializer28(
            _cryptographyProvider,
            _connectionTreeModel.RootNodes.OfType<RootNodeInfo>().First().PasswordString.ConvertToSecureString(),
            new SaveFilter(true));
        var serializer = new XmlConnectionsSerializer(_cryptographyProvider, connectionNodeSerializer);
        var connectionInfo = new ConnectionInfo
        {
            Name = "myConnection",
            Inheritance = { AutomaticResize = true }
        };
        var serializedConnections = serializer.Serialize(connectionInfo);
        var xdoc = XDocument.Parse(serializedConnections);
        var attributeValue = xdoc.Root?.Element("Node")?.Attribute(attributeName)?.Value;
        Assert.That(attributeValue, Is.EqualTo(expectedValue));
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public void EnhancedModeIsIndependentOfUseVmId(bool useVmId, bool enhancedMode)
    {
        var connection = new ConnectionInfo { UseVmId = useVmId, UseEnhancedMode = enhancedMode };
        var xml = XDocument.Parse(_serializer.Serialize(connection));
        Assert.That((bool)xml.Root.Element("Node").Attribute("UseEnhancedMode"), Is.EqualTo(enhancedMode));
        Assert.That((bool)xml.Root.Element("Node").Attribute("UseVmId"), Is.EqualTo(useVmId));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TerminalAliasPortChoiceRoundTripsAsOptionalAttribute(bool overrideAliasPort)
    {
        var connection = new ConnectionInfo
        {
            Name = "terminal",
            Protocol = ProtocolType.Terminal,
            Port = 22,
            OverrideAliasPort = overrideAliasPort
        };

        var serialized = _serializer.Serialize(connection);
        var xml = XDocument.Parse(serialized);
        var attribute = xml.Root?.Element("Node")?.Attribute("OverrideAliasPort");
        var deserializer = new XmlConnectionsDeserializer(
            () => _connectionTreeModel.RootNodes.OfType<RootNodeInfo>().First().PasswordString.ConvertToSecureString());
        var restored = deserializer.Deserialize(serialized).GetRecursiveChildList().Single();

        Assert.Multiple(() =>
        {
            Assert.That(xml.Root?.Attribute("ConfVersion")?.Value,
                Is.EqualTo(overrideAliasPort ? "2.9" : "2.8"));
            Assert.That(attribute?.Value, Is.EqualTo(overrideAliasPort ? "true" : null));
            Assert.That(restored.OverrideAliasPort, Is.EqualTo(overrideAliasPort));
            Assert.That(restored.Port, Is.EqualTo(22));
        });
    }

    [Test]
    public void RootAliasPortChoiceRoundTripsInVersion29()
    {
        var root = _connectionTreeModel.RootNodes.OfType<RootNodeInfo>().First();
        root.OverrideAliasPort = true;
        var serialized = _serializer.Serialize(_connectionTreeModel);
        var xml = XDocument.Parse(serialized);
        var deserializer = new XmlConnectionsDeserializer(
            () => root.PasswordString.ConvertToSecureString());
        var restored = deserializer.Deserialize(serialized).RootNodes.OfType<RootNodeInfo>().First();

        Assert.Multiple(() =>
        {
            Assert.That(xml.Root?.Attribute("ConfVersion")?.Value, Is.EqualTo("2.9"));
            Assert.That(xml.Root?.Attribute("OverrideAliasPort")?.Value, Is.EqualTo("true"));
            Assert.That(restored.OverrideAliasPort, Is.True);
        });
    }

    [Test]
    public void SelectedChildCannotDropInheritedAliasPortIntentFromOmittedParent()
    {
        var parent = new ContainerInfo { OverrideAliasPort = true, Port = 22 };
        var child = new ConnectionInfo { Name = "terminal", Protocol = ProtocolType.Terminal, Port = 22 };
        parent.AddChild(child);
        child.Inheritance.Port = true;

        Assert.That(child.OverrideAliasPort, Is.True);
        Assert.Throws<InvalidOperationException>(() => _serializer.Serialize(child));
    }

    private ConnectionTreeModel SetupConnectionTreeModel()
    {
        /*
         * Root
         * |--- con0
         * |--- folder1
         * |    L--- con1
         * L--- folder2
         *      |--- con2
         *      L--- folder3
         *           |--- con3
         *           L--- con4
         */
        var connectionTreeModel = new ConnectionTreeModel();
        var rootNode = new RootNodeInfo(RootNodeType.Connection);
        var folder1 = new ContainerInfo { Name = "folder1" };
        var folder2 = new ContainerInfo { Name = "folder2" };
        var folder3 = new ContainerInfo { Name = "folder3" };
        var con0 = new ConnectionInfo { Name = "con0" };
        var con1 = new ConnectionInfo { Name = "con1" };
        var con2 = new ConnectionInfo { Name = "con2" };
        var con3 = new ConnectionInfo { Name = "con3" };
        var con4 = new ConnectionInfo { Name = "con4" };
        rootNode.AddChild(folder1);
        rootNode.AddChild(folder2);
        rootNode.AddChild(con0);
        folder1.AddChild(con1);
        folder2.AddChild(con2);
        folder2.AddChild(folder3);
        folder3.AddChild(con3);
        folder3.AddChild(con4);
        connectionTreeModel.AddRootNode(rootNode);
        return connectionTreeModel;
    }
}
