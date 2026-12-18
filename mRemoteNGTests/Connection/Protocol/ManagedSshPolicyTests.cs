using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol.Terminal;
using mRemoteNG.Resources.Language;
using NUnit.Framework;

#nullable enable

namespace mRemoteNGTests.Connection.Protocol;

public class ManagedSshPolicyTests
{
    [Test]
    public void ManagedPolicyUsesEditionRegistryPath()
    {
        Assert.That(ManagedSshPolicyLoader.RegistryPath,
            Is.EqualTo(@"SOFTWARE\PraetorianSystems\mRemoteNG\TerminalSsh"));
    }

    private static readonly RSA Signer = RSA.Create(3072);
    private static readonly DateTimeOffset ReviewTime = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private const string ValidJson = """
        {
          "schemaVersion": 1,
          "policyId": "synthetic-policy-1",
          "notBeforeUtc": "2026-01-01T00:00:00Z",
          "notAfterUtc": "2027-01-01T00:00:00Z",
          "allowUserAliases": false,
          "hostTrust": {
            "strictHostKeyChecking": "yes",
            "checkHostIP": true
          },
          "authentication": {
            "gssapiAuthentication": false,
            "identitiesOnly": true
          },
          "cryptography": {
            "ciphers": ["aes256-gcm@openssh.com"],
            "hostKeyAlgorithms": ["ssh-ed25519"]
          },
          "aliases": [
            {"name": "lab-alias", "hostName": "example.invalid", "port": 2201,
             "user": "O'Brien % & Sons"}
          ]
        }
        """;

    private static ManagedSshPolicy Parse(string json = ValidJson,
        DateTimeOffset? now = null, Action<string, string, bool>? validateMaterial = null,
        bool alterSignature = false, bool alterPin = false)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        byte[] spki = Signer.ExportSubjectPublicKeyInfo();
        byte[] signature = Signer.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        if (alterSignature) signature[0] ^= 1;
        string pin = Convert.ToHexString(SHA256.HashData(spki));
        if (alterPin) pin = new string('0', 64);
        return ManagedSshPolicy.VerifyAndParse(bytes, signature, spki, pin,
            now ?? ReviewTime, validateMaterial ?? ((_, _, _) => { }));
    }

    [Test]
    public void ValidSignedPolicyProducesOnlyTypedStaticOptionsAndLiteralAlias()
    {
        ManagedSshPolicy policy = Parse();
        Assert.That(policy.AllowUserAliases, Is.False);
        Assert.That(policy.Options.Select(x => x.Key), Is.EqualTo(new[]
        {
            "StrictHostKeyChecking", "CheckHostIP", "GSSAPIAuthentication", "IdentitiesOnly",
            "Ciphers", "HostKeyAlgorithms"
        }));
        Assert.That(policy.Options.Single(x => x.Key == "Ciphers").Value,
            Is.EqualTo("aes256-gcm@openssh.com"));
        Assert.That(policy.TryGetAlias("lab-alias", out RestrictedSshAlias? alias), Is.True);
        Assert.That(alias, Is.EqualTo(new RestrictedSshAlias("example.invalid", 2201, "O'Brien % & Sons")));
    }

    [Test]
    public void SignatureAndPinTamperingFailWithStaticDiagnostic()
    {
        AssertStaticFailure(() => Parse(alterSignature: true));
        AssertStaticFailure(() => Parse(alterPin: true));
        AssertStaticFailure(() => ManagedSshPolicyLoader.ParseSignerPublicKey("not-base64!!"));
    }

    [Test]
    public void MissingOrExpiredValidityFailsClosed()
    {
        AssertStaticFailure(() => Parse(now: new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        AssertStaticFailure(() => Parse(ValidJson.Replace("2026-01-01T00:00:00Z", "2028-01-01T00:00:00Z")));
    }

    [TestCase("\"strictHostKeyChecking\": \"no\"")]
    [TestCase("\"ProxyCommand\": \"echo SYNTHETIC_MARKER\"")]
    [TestCase("\"unknownOption\": \"value\"")]
    public void UnsafeOrUnknownHostTrustSettingsFailClosed(string replacement)
    {
        string json = ValidJson.Replace("\"strictHostKeyChecking\": \"yes\"", replacement);
        AssertStaticFailure(() => Parse(json));
    }

    [Test]
    public void DuplicateJsonPropertyAndCryptoFragmentFailClosed()
    {
        string duplicate = ValidJson.Replace("\"schemaVersion\": 1,",
            "\"schemaVersion\": 1, \"schemaVersion\": 1,");
        AssertStaticFailure(() => Parse(duplicate));
        string fragment = ValidJson.Replace("aes256-gcm@openssh.com", "+aes256-gcm@openssh.com");
        AssertStaticFailure(() => Parse(fragment));
    }

    [Test]
    public void MaterialReferenceIsValidatedBeforeItCanBecomeAnOption()
    {
        string json = ValidJson.Replace("\"checkHostIP\": true",
            "\"globalKnownHostsFile\": {\"path\": \"C:\\\\ProgramData\\\\PraetorianSystems\\\\mRemoteNG\\\\ssh-material\\\\hosts.txt\", " +
            "\"sha256\": \"" + new string('A', 64) + "\"}");
        bool called = false;
        ManagedSshPolicy policy = Parse(json, validateMaterial: (path, hash, privateKey) =>
        {
            called = true;
            Assert.That(path, Does.EndWith("hosts.txt"));
            Assert.That(hash, Is.EqualTo(new string('A', 64)));
            Assert.That(privateKey, Is.False);
        });
        Assert.That(called, Is.True);
        Assert.That(policy.Options.Any(x => x.Key == "GlobalKnownHostsFile"), Is.True);
        AssertStaticFailure(() => Parse(json, validateMaterial: (_, _, _) => throw new ManagedSshPolicyException()));
    }

    [Test]
    public void MaterialPathRejectsAlternateDataStreamsAndTraversal()
    {
        const string root = @"C:\ProgramData\PraetorianSystems\mRemoteNG\ssh-material";
        Assert.That(ManagedSshPolicyLoader.IsApprovedMaterialPath(root + @"\hosts.txt", root), Is.True);
        Assert.That(ManagedSshPolicyLoader.IsApprovedMaterialPath(root + @"\hosts.txt:evil", root), Is.False);
        Assert.That(ManagedSshPolicyLoader.IsApprovedMaterialPath(root + @"\..\ssh-policy.json", root), Is.False);
        Assert.That(ManagedSshPolicyLoader.IsApprovedMaterialPath(root + @"\bad name.txt", root), Is.False);
    }

    [Test]
    public void ProtectedModeRejectsOrphanedPolicyAndInvalidRegistryValues()
    {
        Assert.That(ManagedSshPolicyLoader.RequiresManagedPolicy(false, null, false), Is.False);
        Assert.That(ManagedSshPolicyLoader.RequiresManagedPolicy(true, 0, false), Is.False);
        Assert.That(ManagedSshPolicyLoader.RequiresManagedPolicy(true, 1, false), Is.True);
        AssertStaticFailure(() => ManagedSshPolicyLoader.RequiresManagedPolicy(false, null, true));
        AssertStaticFailure(() => ManagedSshPolicyLoader.RequiresManagedPolicy(true, 0, true));
        AssertStaticFailure(() => ManagedSshPolicyLoader.RequiresManagedPolicy(true, "1", true));
    }

    [Test]
    public void AclValidatorRejectsUserWritesAndUntrustedOwner()
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var safe = new FileSecurity();
        safe.SetOwner(admins);
        safe.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Read, AccessControlType.Allow));
        Assert.DoesNotThrow(() => ManagedSshPolicyLoader.ValidateFileAcl(safe,
            FileSystemRights.WriteData | FileSystemRights.Delete | FileSystemRights.ChangePermissions));

        safe.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.WriteData,
            AccessControlType.Allow));
        AssertStaticFailure(() => ManagedSshPolicyLoader.ValidateFileAcl(safe,
            FileSystemRights.WriteData | FileSystemRights.Delete | FileSystemRights.ChangePermissions));

        var badOwner = new FileSecurity();
        badOwner.SetOwner(users);
        badOwner.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Read,
            AccessControlType.Allow));
        AssertStaticFailure(() => ManagedSshPolicyLoader.ValidateFileAcl(badOwner,
            FileSystemRights.WriteData));
    }

    [Test]
    public void RegistryAndPrivateKeyAclRejectNonAdminModificationOrBroadKeyRead()
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var registry = new RegistrySecurity();
        registry.SetOwner(admins);
        registry.AddAccessRule(new RegistryAccessRule(users, RegistryRights.ReadKey,
            AccessControlType.Allow));
        Assert.DoesNotThrow(() => ManagedSshPolicyLoader.ValidateRegistryAcl(registry));
        registry.AddAccessRule(new RegistryAccessRule(users, RegistryRights.SetValue,
            AccessControlType.Allow));
        AssertStaticFailure(() => ManagedSshPolicyLoader.ValidateRegistryAcl(registry));

        var privateKey = new FileSecurity();
        privateKey.SetOwner(admins);
        privateKey.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadData,
            AccessControlType.Allow));
        AssertStaticFailure(() => ManagedSshPolicyLoader.ValidatePrivateKeyReadAcl(privateKey));
        privateKey.PurgeAccessRules(users);
        var current = WindowsIdentity.GetCurrent().User!;
        privateKey.AddAccessRule(new FileSystemAccessRule(current, FileSystemRights.ReadData,
            AccessControlType.Allow));
        Assert.DoesNotThrow(() => ManagedSshPolicyLoader.ValidatePrivateKeyReadAcl(privateKey));
    }

    [Test]
    public void SyntheticPrivateMaterialIsClearedAfterHashComparison()
    {
        byte[] material = Encoding.UTF8.GetBytes("SYNTHETIC_PRIVATE_MARKER");
        byte[] expected = SHA256.HashData(material);
        Assert.That(ManagedSshPolicyLoader.HashAndClearMaterial(material, expected), Is.True);
        Assert.That(material.All(value => value == 0), Is.True);
    }

    [Test]
    public void ManagedLaunchKeepsFixedFNoneAndStructuredApprovedOptions()
    {
        ManagedSshPolicy policy = Parse();
        var connection = new ConnectionInfo { Hostname = "lab-alias", Port = 22 };
        connection.Inheritance.TurnOffInheritanceCompletely();
        string system = Environment.SystemDirectory;
        string trusted = Path.Combine(system, "OpenSSH", "ssh.exe");
        var start = ProtocolTerminal.BuildStartInfo(connection, system, path => path == trusted,
            _ => null, () => policy);
        Assert.That(start.FileName, Is.EqualTo(trusted));
        Assert.That(start.UseShellExecute, Is.False);
        Assert.That(start.Arguments, Is.Empty);
        Assert.That(start.ArgumentList, Is.EqualTo(new[]
        {
            "-F", "none", "-o", "StrictHostKeyChecking=yes", "-o", "CheckHostIP=yes",
            "-o", "GSSAPIAuthentication=no", "-o", "IdentitiesOnly=yes",
            "-o", "Ciphers=aes256-gcm@openssh.com", "-o", "HostKeyAlgorithms=ssh-ed25519",
            "-o", "HostName=example.invalid", "-p", "2201", "-l", "O'Brien % & Sons", "lab-alias"
        }));
    }

    [Test]
    public void ManagedPolicyRefusesUserAliasCollisionAndUnmappedShortName()
    {
        ManagedSshPolicy policy = Parse();
        string system = Environment.SystemDirectory;
        var alias = new ConnectionInfo { Hostname = "lab-alias", Port = 22 };
        alias.Inheritance.TurnOffInheritanceCompletely();
        AssertStaticFailure(() => ProtocolTerminal.BuildStartInfo(alias, system, _ => true,
            _ => new RestrictedSshAlias("other.example", 2202, null), () => policy));

        var shortName = new ConnectionInfo { Hostname = "unmapped", Port = 22 };
        shortName.Inheritance.TurnOffInheritanceCompletely();
        AssertStaticFailure(() => ProtocolTerminal.BuildStartInfo(shortName, system, _ => true,
            _ => null, () => policy));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ProductionConnectRefusesMissingManagedPolicyBeforeProcessStart()
    {
        var info = new ConnectionInfo { Hostname = "example.invalid", Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var terminal = new InterceptedTerminal(info, () => throw new ManagedSshPolicyException());
        Assert.That(terminal.Connect(), Is.False);
        Assert.That(terminal.StartRequests, Is.Zero);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ProductionConnectUsesVerifiedManagedOptionsBeforeStartHook()
    {
        Assert.That(File.Exists(Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe")), Is.True);
        var info = new ConnectionInfo { Hostname = "example.invalid", Port = 22 };
        info.Inheritance.TurnOffInheritanceCompletely();
        var terminal = new InterceptedTerminal(info, () => Parse());
        Assert.That(terminal.Connect(), Is.False); // The hook deliberately does not start a child.
        Assert.That(terminal.StartRequests, Is.EqualTo(1));
        Assert.That(terminal.Captured!.ArgumentList.Take(4), Is.EqualTo(new[]
        {
            "-F", "none", "-o", "StrictHostKeyChecking=yes"
        }));
    }

    private sealed class InterceptedTerminal(ConnectionInfo info, Func<ManagedSshPolicy?> load)
        : ProtocolTerminal(info)
    {
        internal int StartRequests { get; private set; }
        internal System.Diagnostics.ProcessStartInfo? Captured { get; private set; }
        internal override ManagedSshPolicy? LoadManagedPolicy() => load();
        internal override RestrictedSshAlias? ResolveUserAlias(string _) => null;
        protected override void StartConsoleProcess(System.Diagnostics.ProcessStartInfo startInfo)
        {
            Captured = startInfo;
            StartRequests++;
        }
    }

    private static void AssertStaticFailure(Action action)
    {
        ManagedSshPolicyException? error = Assert.Throws<ManagedSshPolicyException>(action);
        Assert.That(error!.Message, Is.EqualTo(Language.TerminalManagedSshPolicyUnavailable));
        Assert.That(error.Message, Does.Not.Contain("SYNTHETIC_MARKER"));
    }
}
