using System;
using System.IO;
using System.Linq;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Csv;
using mRemoteNG.Connection;
using mRemoteNG.Credential;
using mRemoteNG.Security;
using NSubstitute;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Serializers.ConnectionSerializers.Csv;

public class CsvCompatibilityTests
{
    private static string ReadLegacyFixture(string revision = "964d7c2")
    {
        using var stream = typeof(CsvCompatibilityTests).Assembly.GetManifestResourceStream(
            $"mRemoteNGTests.Fixtures.legacy-export-{revision}.csv")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Test]
    public void RealLegacyExportRestoresPasswordsAndInheritanceToTheirOwnFields()
    {
        var connection = new CsvConnectionsDeserializerMremotengFormat().Deserialize(ReadLegacyFixture())
            .GetRecursiveChildList().Single();
        connection.RemoveParent();
        Assert.Multiple(() =>
        {
            Assert.That(connection.Password, Is.EqualTo("legacy-password"));
            Assert.That(connection.VNCProxyPassword, Is.EqualTo("legacy-vnc-secret"));
            Assert.That(connection.RDGatewayPassword, Is.EqualTo("legacy-gateway-secret"));
            Assert.That(connection.RDGatewayDomain, Is.EqualTo("gateway-domain"));
            Assert.That(connection.RDGatewayUsername, Is.EqualTo("gateway-user"));
            Assert.That(connection.RedirectDiskDrivesCustom, Is.EqualTo("C:"));
            Assert.That(connection.Description, Is.EqualTo("\"literal old quotes\""));
            Assert.That(connection.UserViaAPI, Is.EqualTo("user-api"));
            Assert.That(connection.Inheritance.RedirectAudioCapture, Is.True);
            Assert.That(connection.Inheritance.RdpVersion, Is.False);
            Assert.That(connection.Inheritance.UserViaAPI, Is.True);
        });
    }

    [Test]
    public void OlderNightlyInheritanceTailIsRepairedWithoutMergedRedirectHeader()
    {
        var csv = ReadLegacyFixture("05b418e9");
        Assert.That(csv, Does.Not.Contain("RedirectDiskDrivesCustomRedirectPorts"));
        var connection = new CsvConnectionsDeserializerMremotengFormat().Deserialize(csv).GetRecursiveChildList().Single();
        connection.RemoveParent();
        Assert.Multiple(() =>
        {
            Assert.That(connection.Inheritance.RedirectAudioCapture, Is.True);
            Assert.That(connection.Inheritance.RdpVersion, Is.False);
            Assert.That(connection.Inheritance.UserViaAPI, Is.True);
            Assert.That(connection.RDGatewayPassword, Is.EqualTo("legacy-gateway-secret"));
            Assert.That(connection.RDGatewayDomain, Is.EqualTo("gateway-domain"));
        });
    }

    [Test]
    public void LegacyPasswordWithUnquotedDelimiterIsRejectedWithoutLeakingItsValue()
    {
        var csv = ReadLegacyFixture().Replace("legacy-password;", "legacy;password;");
        var error = Assert.Throws<FormatException>(() => new CsvConnectionsDeserializerMremotengFormat().Deserialize(csv));
        Assert.That(error!.Message, Does.Not.Contain("legacy;password"));
    }

    [TestCase("secret;with;delimiters")]
    [TestCase("secret\"with\"quotes")]
    [TestCase("secret\r\nwith\nnewlines\rand;delimiters")]
    [TestCase("  whitespace  ")]
    [TestCase("")]
    public void QuotedExportPreservesSecretsAndAdjacentFields(string value)
    {
        var original = new ConnectionInfo
        {
            Name = "CSV round trip", Password = value, VNCProxyPassword = value,
            RDGatewayPassword = value, Description = value, Domain = "domain-after-password",
            RDGatewayDomain = "gateway-domain", Hostname = "example.invalid"
        };
        original.Inheritance.TurnOffInheritanceCompletely();
        var serializer = new CsvConnectionsSerializerMremotengFormat(new SaveFilter
        { SavePassword = true, SaveUsername = true, SaveDomain = true, SaveInheritance = true },
            Substitute.For<ICredentialRepositoryList>());
        var csv = serializer.Serialize(original);
        Assert.That(csv, Does.StartWith("\"Name\";"));
        var actual = new CsvConnectionsDeserializerMremotengFormat().Deserialize(csv).GetRecursiveChildList().Single();
        actual.RemoveParent();
        Assert.Multiple(() =>
        {
            Assert.That(actual.Password, Is.EqualTo(value));
            Assert.That(actual.VNCProxyPassword, Is.EqualTo(value));
            Assert.That(actual.RDGatewayPassword, Is.EqualTo(value));
            Assert.That(actual.Description, Is.EqualTo(value));
            Assert.That(actual.Domain, Is.EqualTo("domain-after-password"));
            Assert.That(actual.RDGatewayDomain, Is.EqualTo("gateway-domain"));
            Assert.That(actual.Hostname, Is.EqualTo("example.invalid"));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ExportWithoutOptionalColumnsStillImports(bool inheritance)
    {
        var serializer = new CsvConnectionsSerializerMremotengFormat(new SaveFilter(true)
        { SaveInheritance = inheritance }, Substitute.For<ICredentialRepositoryList>());
        var original = new ConnectionInfo { Name = "Filtered", Hostname = "example.invalid", Password = "excluded" };
        var csv = serializer.Serialize(original);
        var connection = new CsvConnectionsDeserializerMremotengFormat().Deserialize(csv).GetRecursiveChildList().Single();
        Assert.That(connection.Hostname, Is.EqualTo("example.invalid"));
        Assert.That(csv, Does.Not.Contain("excluded"));
    }
}
