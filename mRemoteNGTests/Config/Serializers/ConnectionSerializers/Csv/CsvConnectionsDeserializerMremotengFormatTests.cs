using System.Collections;
using System.Collections.Generic;
using System.Linq;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Csv;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Connection.Protocol.Http;
using mRemoteNG.Connection.Protocol.RDP;
using mRemoteNG.Connection.Protocol.VNC;
using mRemoteNG.Credential;
using mRemoteNG.Security;
using mRemoteNGTests.TestHelpers;
using NSubstitute;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Serializers.ConnectionSerializers.Csv
{
    public class CsvConnectionsDeserializerMremotengFormatTests
    {
        private CsvConnectionsDeserializerMremotengFormat _deserializer;
        private CsvConnectionsSerializerMremotengFormat _serializer;

        [SetUp]
        public void Setup()
        {
            _deserializer = new CsvConnectionsDeserializerMremotengFormat();
            var credentialRepositoryList = Substitute.For<ICredentialRepositoryList>();
            _serializer = new CsvConnectionsSerializerMremotengFormat(new SaveFilter(), credentialRepositoryList);
        }

        [TestCaseSource(typeof(DeserializationTestSource), nameof(DeserializationTestSource.ConnectionPropertyTestCases))]
        public object ConnectionPropertiesDeserializedCorrectly(string propertyToCheck)
        {
            var csv = _serializer.Serialize(GetTestConnection());
            var deserializedConnections = _deserializer.Deserialize(csv);
            var connection = deserializedConnections.GetRecursiveChildList().FirstOrDefault();
            var propertyValue = typeof(ConnectionInfo).GetProperty(propertyToCheck)?.GetValue(connection);
            return propertyValue;
        }

        [TestCaseSource(typeof(DeserializationTestSource), nameof(DeserializationTestSource.InheritanceTestCases))]
        public object InheritancePropertiesDeserializedCorrectly(string propertyToCheck)
        {
            var csv = _serializer.Serialize(GetTestConnectionWithAllInherited());
            var deserializedConnections = _deserializer.Deserialize(csv);
            var connection = deserializedConnections.GetRecursiveChildList().FirstOrDefault();
            connection?.RemoveParent();
            var propertyValue = typeof(ConnectionInfoInheritance).GetProperty(propertyToCheck)?.GetValue(connection?.Inheritance);
            return propertyValue;
        }

        [Test]
        public void TreeStructureDeserializedCorrectly()
        {
            //Root
            // |- folder1
            // |   |- Con1
            // |- Con2
            var treeModel = new ConnectionTreeModelBuilder().Build();
            var csv = _serializer.Serialize(treeModel);
            var deserializedConnections = _deserializer.Deserialize(csv);
            var con1 = deserializedConnections.GetRecursiveChildList().First(info => info.Name == "Con1");
            var folder1 = deserializedConnections.GetRecursiveChildList().First(info => info.Name == "folder1");
            Assert.That(con1.Parent, Is.EqualTo(folder1));
        }

        [Test]
        public void ReadsOlderCsvWithoutOptionalColorColumns()
        {
            const string csv = "Name;Id;Parent;Hostname;Username;Port\r\n" +
                               "Legacy;legacy-id;;legacy-host;legacy-user;3389";
            var connection = _deserializer.Deserialize(csv).GetRecursiveChildList().Single();
            Assert.That(connection.Name, Is.EqualTo("Legacy"));
            Assert.That(connection.Hostname, Is.EqualTo("legacy-host"));
            Assert.That(connection.Username, Is.EqualTo("legacy-user"));
            Assert.That(connection.Port, Is.EqualTo(3389));
            Assert.That(connection.Color, Is.Empty);
            Assert.That(connection.TabColor, Is.Empty);
        }

        [Test]
        public void LegacyPort22WithoutMarkerLeavesAliasPortChoiceOff()
        {
            const string csv = "Name;Id;Parent;Hostname;Protocol;Port\r\n" +
                               "Legacy;legacy-id;;alias;Terminal;22";
            var connection = _deserializer.Deserialize(csv).GetRecursiveChildList().Single();

            Assert.Multiple(() =>
            {
                Assert.That(connection.Port, Is.EqualTo(22));
                Assert.That(connection.OverrideAliasPort, Is.False);
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExplicitPort22RoundTripsWithOptionalFinalColumn(bool omitInheritance)
        {
            var original = new ConnectionInfo
            {
                Name = "terminal",
                Protocol = ProtocolType.Terminal,
                Port = 22,
                OverrideAliasPort = true
            };
            var serializer = omitInheritance
                ? new CsvConnectionsSerializerMremotengFormat(
                    new SaveFilter(true), Substitute.For<ICredentialRepositoryList>())
                : _serializer;

            var csv = serializer.Serialize(original);
            var restored = _deserializer.Deserialize(csv).GetRecursiveChildList().Single();

            Assert.Multiple(() =>
            {
                Assert.That(csv.Split('\n')[0].TrimEnd('\r'),
                    Is.EqualTo(CsvConnectionsSerializerMremotengFormat.ExplicitAliasPortPreamble));
                Assert.That(csv.Split('\n')[1].TrimEnd('\r').Split(';').Last(), Is.EqualTo("OverrideAliasPort"));
                Assert.That(restored.Port, Is.EqualTo(22));
                Assert.That(restored.OverrideAliasPort, Is.True);
            });
        }

        [Test]
        public void LegacyCompatibleExportHasNoVersionPreamble()
        {
            var connection = new ConnectionInfo
            {
                Name = "terminal",
                Protocol = ProtocolType.Terminal,
                Port = 22,
                OverrideAliasPort = false
            };
            string csv = _serializer.Serialize(connection);
            Assert.That(csv.StartsWith("\"Name\";"), Is.True);
            Assert.That(_deserializer.Deserialize(csv).GetRecursiveChildList().Single().OverrideAliasPort, Is.False);
        }

        [Test]
        public void RootAliasPortChoiceRoundTripsInVersionedExport()
        {
            var root = new mRemoteNG.Tree.Root.RootNodeInfo(mRemoteNG.Tree.Root.RootNodeType.Connection)
            {
                OverrideAliasPort = true
            };
            root.AddChild(new ConnectionInfo { Name = "terminal", Protocol = ProtocolType.Terminal, Port = 22 });

            string csv = _serializer.Serialize(root);
            var restoredRoot = _deserializer.Deserialize(csv).RootNodes.Single();

            Assert.Multiple(() =>
            {
                Assert.That(csv.Split('\n')[0].TrimEnd('\r'),
                    Is.EqualTo(CsvConnectionsSerializerMremotengFormat.ExplicitAliasPortPreamble + ";root=true"));
                Assert.That(restoredRoot.OverrideAliasPort, Is.True);
            });
        }

        [Test]
        public void SelectedChildCannotDropInheritedAliasPortIntentFromOmittedParent()
        {
            var parent = new mRemoteNG.Container.ContainerInfo { OverrideAliasPort = true, Port = 22 };
            var child = new ConnectionInfo { Name = "terminal", Protocol = ProtocolType.Terminal, Port = 22 };
            parent.AddChild(child);
            child.Inheritance.Port = true;

            Assert.That(child.OverrideAliasPort, Is.True);
            Assert.Throws<System.InvalidOperationException>(() => _serializer.Serialize(child));
        }

        [Test]
        public void MixedInheritanceFlagsRemainInTheirOwnColumns()
        {
            var original = GetTestConnection();
            original.Inheritance.TurnOffInheritanceCompletely();
            original.Inheritance.UserViaAPI = true;
            original.Inheritance.RdpVersion = true;
            original.Inheritance.RedirectAudioCapture = false;
            var connection = _deserializer.Deserialize(_serializer.Serialize(original))
                .GetRecursiveChildList().Single();
            connection.RemoveParent();
            Assert.That(connection.Inheritance.UserViaAPI, Is.True);
            Assert.That(connection.Inheritance.RdpVersion, Is.True);
            Assert.That(connection.Inheritance.RedirectAudioCapture, Is.False);
        }

        private static ConnectionInfo GetTestConnection()
        {
            return new ConnectionInfo
            {
                Name = "SomeName",
                Description = "SomeDescription",
                Icon = "SomeIcon",
                Panel = "SomePanel",
                Color = "#123456",
                TabColor = "#654321",
                ConnectionFrameColor = ConnectionFrameColor.Purple,
                Username = "SomeUsername",
                //Password = "SomePassword".ConvertToSecureString(),
                Password = "SomePassword",
                Domain = "SomeDomain",
                Hostname = "SomeHostname",
                PuttySession = "SomePuttySession",
                LoadBalanceInfo = "SomeLoadBalanceInfo",
                OpeningCommand = "SomeOpeningCommand",
                PreExtApp = "SomePreExtApp",
                PostExtApp = "SomePostExtApp",
                MacAddress = "SomeMacAddress",
                UserField = "SomeUserField",
                VmId = "SomeVmId",
                ExtApp = "SomeExtApp",
                VNCProxyUsername = "SomeVNCProxyUsername",
                VNCProxyPassword = "SomeVNCProxyPassword",
                RDGatewayUsername = "SomeRDGatewayUsername",
                RDGatewayPassword = "SomeRDGatewayPassword",
                RDGatewayDomain = "SomeRDGatewayDomain",
                VNCProxyIP = "SomeVNCProxyIP",
                RDGatewayHostname = "SomeRDGatewayHostname",
                RDGatewayExternalCredentialProvider = ExternalCredentialProvider.None,
                RDGatewayUserViaAPI = "123",
                Protocol = ProtocolType.RDP,
                Port = 999,
                Favorite = true,
                UseConsoleSession = true,
                UseCredSsp = true,
                UseRestrictedAdmin = true,
                UseRCG = true,
                UseVmId = false,
                UseEnhancedMode = false,
                RenderingEngine = HTTPBase.RenderingEngine.EdgeChromium,
                RDPAuthenticationLevel = AuthenticationLevel.WarnOnFailedAuth,
                Colors = RDPColors.Colors16Bit,
                Resolution = RDPResolutions.SmartSize,
                AutomaticResize = true,
                DisplayWallpaper = true,
                DisplayThemes = true,
                EnableFontSmoothing = true,
                EnableDesktopComposition = true,
                DisableFullWindowDrag = false,
                DisableMenuAnimations = false,
                DisableCursorShadow = false,
                DisableCursorBlinking = false,
                CacheBitmaps = true,
                RedirectDiskDrives = RDPDiskDrives.None,
                RedirectDiskDrivesCustom = "",
                RedirectPorts = true,
                RedirectPrinters = true,
                RedirectSmartCards = true,
                RedirectSound = RDPSounds.LeaveAtRemoteComputer,
                RedirectAudioCapture = true,
                RedirectKeys = true,
                VNCCompression = ProtocolVNC.Compression.Comp4,
                VNCEncoding = ProtocolVNC.Encoding.EncRRE,
                VNCAuthMode = ProtocolVNC.AuthMode.AuthVNC,
                VNCProxyType = ProtocolVNC.ProxyType.ProxySocks5,
                VNCProxyPort = 123,
                VNCColors = ProtocolVNC.Colors.Col8Bit,
                VNCSmartSizeMode = ProtocolVNC.SmartSizeMode.SmartSAspect,
                VNCViewOnly = true,
                RDGatewayUsageMethod = RDGatewayUsageMethod.Detect,
                RDGatewayUseConnectionCredentials = RDGatewayUseConnectionCredentials.SmartCard,
                UserViaAPI = "456",
                EC2InstanceId = "",
                EC2Region = "eu-central-1",
                ExternalAddressProvider = ExternalAddressProvider.None,
                ExternalCredentialProvider = ExternalCredentialProvider.None
            };
        }

        private static ConnectionInfo GetTestConnectionWithAllInherited()
        {
            var connectionInfo = new ConnectionInfo();
            connectionInfo.Inheritance.TurnOnInheritanceCompletely();
            return connectionInfo;
        }

        private class DeserializationTestSource
        {
            public static IEnumerable ConnectionPropertyTestCases()
            {
                var ignoreProperties = new[]
                {
                    nameof(ConnectionInfo.Inheritance),
                    nameof(ConnectionInfo.ConstantID),
                    nameof(ConnectionInfo.Parent)
                };
                var properties = typeof(ConnectionInfo)
                    .GetProperties()
                    .Where(property => !ignoreProperties.Contains(property.Name));
                var testCases = new List<TestCaseData>();
                var testConnectionInfo = GetTestConnection();

                foreach (var property in properties)
                {
                    if (property.Name == "Password")
                        continue;

                    testCases.Add(
                        new TestCaseData(property.Name)
                        .Returns(property.GetValue(testConnectionInfo)));
                }

                return testCases;
            }

            public static IEnumerable InheritanceTestCases()
            {
                var ignoreProperties = new[]
                {
                    nameof(ConnectionInfoInheritance.EverythingInherited),
                    nameof(ConnectionInfoInheritance.Parent),
                    nameof(ConnectionInfoInheritance.EverythingInherited)
                };
                var properties = typeof(ConnectionInfoInheritance)
                    .GetProperties()
                    .Where(property => !ignoreProperties.Contains(property.Name));
                var testCases = new List<TestCaseData>();
                var testInheritance = GetTestConnectionWithAllInherited().Inheritance;

                return properties
                    .Select(property =>
                        new TestCaseData(property.Name)
                            .Returns(property.GetValue(testInheritance)))
                    .ToList();
            }
        }
    }

}
