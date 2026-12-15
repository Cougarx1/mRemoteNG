using System.Data;
using System.Linq;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;
using mRemoteNG.Connection;
using mRemoteNG.Container;
using mRemoteNG.Connection.Protocol.RDP;
using mRemoteNG.Security;
using mRemoteNG.Security.SymmetricEncryption;
using mRemoteNG.Tree;
using mRemoteNGTests.TestHelpers;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Serializers;

public class DataTableDeserializerTests
{
    private DataTableDeserializer _deserializer;
    private ICryptographyProvider _cryptographyProvider;

    [SetUp]
    public void Setup()
    {
        _cryptographyProvider = new LegacyRijndaelCryptographyProvider();
    }

    [Test]
    public void WeCanDeserializeATree()
    {
        var model = CreateConnectionTreeModel();
        var dataTable = CreateDataTable(model.RootNodes[0]);
        _deserializer = new DataTableDeserializer(_cryptographyProvider, "synthetic-test-key".ConvertToSecureString());
        var output = _deserializer.Deserialize(dataTable);
        Assert.That(output.GetRecursiveChildList().Count, Is.EqualTo(model.GetRecursiveChildList().Count));
    }

    [Test]
    public void WeCanDeserializeASingleEntry()
    {
        var dataTable = CreateDataTable(new ConnectionInfo());
        _deserializer = new DataTableDeserializer(_cryptographyProvider, "synthetic-test-key".ConvertToSecureString());
        var output = _deserializer.Deserialize(dataTable);
        Assert.That(output.GetRecursiveChildList().Count, Is.EqualTo(1));
    }

    [Test]
    public void UnknownLegacyResolutionFallsBackToSmartSize()
    {
        var dataTable = CreateDataTable(new ConnectionInfo());
        dataTable.Rows[0]["Resolution"] = "Res1920x1080";
        _deserializer = new DataTableDeserializer(_cryptographyProvider, "synthetic-test-key".ConvertToSecureString());
        var output = _deserializer.Deserialize(dataTable);
        var connection = (ConnectionInfo)output.GetRecursiveChildList().First();
        Assert.That(connection.Resolution, Is.EqualTo(RDPResolutions.SmartSize));
    }

    [Test]
    public void ExplicitPort22IntentRoundTripsWithTheConnection()
    {
        var source = new ConnectionInfo { Port = 22, OverrideAliasPort = true };
        source.Inheritance.TurnOffInheritanceCompletely();
        DataTable table = CreateDataTable(source);
        _deserializer = new DataTableDeserializer(_cryptographyProvider, "synthetic-test-key".ConvertToSecureString());

        var output = _deserializer.Deserialize(table);
        var connection = (ConnectionInfo)output.GetRecursiveChildList().First();

        Assert.That(connection.Port, Is.EqualTo(22));
        Assert.That(connection.OverrideAliasPort, Is.True);
    }

    [Test]
    public void MissingPortIntentColumnFailsInsteadOfAssumingFalse()
    {
        DataTable table = CreateDataTable(new ConnectionInfo());
        table.Columns.Remove("OverrideAliasPort");
        _deserializer = new DataTableDeserializer(_cryptographyProvider, "synthetic-test-key".ConvertToSecureString());

        Assert.Throws<DataException>(() => _deserializer.Deserialize(table));
    }

    [Test]
    public void InheritedAliasPortIntentRoundTripsThroughAContainer()
    {
        var folder = new ContainerInfo { Port = 22, OverrideAliasPort = true };
        folder.Inheritance.TurnOffInheritanceCompletely();
        var child = new ConnectionInfo { Port = 22 };
        folder.AddChild(child);
        child.Inheritance.Port = true;
        DataTable table = CreateDataTable(folder);
        _deserializer = new DataTableDeserializer(_cryptographyProvider, "synthetic-test-key".ConvertToSecureString());

        var output = _deserializer.Deserialize(table);
        var restored = output.GetRecursiveChildList().OfType<ConnectionInfo>()
            .First(node => node.ConstantID == child.ConstantID);

        Assert.That(restored.Inheritance.Port, Is.True);
        Assert.That(restored.OverrideAliasPort, Is.True);
    }


    private DataTable CreateDataTable(ConnectionInfo tableContent)
    {
        var serializer = new DataTableSerializer(new SaveFilter(), _cryptographyProvider, "synthetic-test-key".ConvertToSecureString());
        return serializer.Serialize(tableContent);
    }

    private ConnectionTreeModel CreateConnectionTreeModel()
    {
        var builder = new ConnectionTreeModelBuilder();
        return builder.Build();
    }
}
