using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace mRemoteNG.Connection.Protocol.Terminal
{
    // Managed mode is selected only through administrator-protected HKLM. The
    // fixed ProgramData policy directory is never supplied by a connection.
    [SupportedOSPlatform("windows")]
    internal static class ManagedSshPolicyLoader
    {
        internal const string RegistryPath = @"SOFTWARE\PraetorianSystems\mRemoteNG\TerminalSsh";
        internal const string ManifestName = "ssh-policy.json";
        internal const string SignatureName = "ssh-policy.json.sig";

        private static readonly SecurityIdentifier Administrators =
            new(WellKnownSidType.BuiltinAdministratorsSid, null);
        private static readonly SecurityIdentifier LocalSystem =
            new(WellKnownSidType.LocalSystemSid, null);
        private static readonly SecurityIdentifier CreatorOwner =
            new(WellKnownSidType.CreatorOwnerSid, null);
        private static readonly SecurityIdentifier TrustedInstaller =
            new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

        private const RegistryRights DangerousRegistryRights = RegistryRights.SetValue |
            RegistryRights.CreateSubKey | RegistryRights.Delete | RegistryRights.ChangePermissions |
            RegistryRights.TakeOwnership;
        private const FileSystemRights DangerousFileRights = FileSystemRights.WriteData |
            FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
            FileSystemRights.WriteAttributes | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
            FileSystemRights.TakeOwnership;
        private const FileSystemRights DangerousParentRights = FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
            FileSystemRights.TakeOwnership;

        internal static ManagedSshPolicy? LoadFromMachine()
        {
            try
            {
                string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (string.IsNullOrWhiteSpace(common)) throw Invalid();
                string vendor = Path.Combine(common, "PraetorianSystems");
                string policyDirectory = Path.Combine(vendor, "mRemoteNG");
                string manifestPath = Path.Combine(policyDirectory, ManifestName);
                string signaturePath = Path.Combine(policyDirectory, SignatureName);

                using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
                    RegistryView.Registry64);
                using RegistryKey? modeKey = machine.OpenSubKey(RegistryPath, writable: false);
                bool artifactsPresent = PolicyArtifactsPresent(manifestPath, signaturePath,
                    policyDirectory);
                if (modeKey == null)
                {
                    _ = RequiresManagedPolicy(false, null, artifactsPresent);
                    return null;
                }

                ValidateRegistryHierarchy(machine);
                if (modeKey.GetValueKind("ManagedMode") != RegistryValueKind.DWord) throw Invalid();
                if (!RequiresManagedPolicy(true, modeKey.GetValue("ManagedMode"), artifactsPresent))
                    return null;

                string signerBase64 = RequiredStringValue(modeKey, "SignerPublicKeySpki");
                string signerPin = RequiredStringValue(modeKey, "SignerSpkiSha256");
                byte[] signerSpki = ParseSignerPublicKey(signerBase64);

                ValidateDirectory(common, DangerousParentRights);
                ValidateDirectory(vendor, DangerousFileRights);
                ValidateDirectory(policyDirectory, DangerousFileRights);
                byte[]? manifest = null;
                byte[]? signature = null;
                try
                {
                    manifest = ReadProtectedFile(manifestPath, 262144);
                    signature = ReadProtectedFile(signaturePath, 1024);
                    return ManagedSshPolicy.VerifyAndParse(manifest, signature, signerSpki, signerPin,
                        DateTimeOffset.UtcNow, ValidateMaterial);
                }
                finally
                {
                    if (manifest != null) CryptographicOperations.ZeroMemory(manifest);
                    if (signature != null) CryptographicOperations.ZeroMemory(signature);
                }
            }
            catch (ManagedSshPolicyException) { throw; }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException or
                FormatException or IOException or SecurityException or UnauthorizedAccessException or
                InvalidOperationException or NotSupportedException)
            {
                // No raw path, ACL, signature, or manifest data reaches the UI.
                throw Invalid();
            }
        }

        private static void ValidateRegistryHierarchy(RegistryKey machine)
        {
            foreach (string path in new[] { "SOFTWARE", @"SOFTWARE\PraetorianSystems",
                @"SOFTWARE\PraetorianSystems\mRemoteNG", RegistryPath })
            {
                using RegistryKey key = machine.OpenSubKey(path, writable: false) ?? throw Invalid();
                ValidateRegistryAcl(key.GetAccessControl(AccessControlSections.Owner |
                    AccessControlSections.Access));
            }
        }

        private static bool PolicyArtifactsPresent(string manifestPath, string signaturePath,
            string policyDirectory) => Directory.Exists(policyDirectory) ||
                ExistsOrUnreadable(manifestPath) ||
                ExistsOrUnreadable(signaturePath) ||
                Directory.Exists(Path.Combine(policyDirectory, "ssh-material"));

        internal static bool RequiresManagedPolicy(bool modeKeyPresent, object? modeValue,
            bool policyArtifactsPresent)
        {
            if (!modeKeyPresent)
            {
                if (policyArtifactsPresent) throw Invalid();
                return false;
            }
            if (modeValue is not int mode || mode is not (0 or 1)) throw Invalid();
            if (mode == 0 && policyArtifactsPresent) throw Invalid();
            return mode == 1;
        }

        private static bool ExistsOrUnreadable(string path)
        {
            try
            {
                _ = File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        private static string RequiredStringValue(RegistryKey key, string name)
        {
            if (key.GetValueKind(name) != RegistryValueKind.String ||
                key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value ||
                value.Length is < 1 or > 4096 || value.Any(char.IsControl)) throw Invalid();
            return value;
        }

        internal static byte[] ParseSignerPublicKey(string base64)
        {
            try { return Convert.FromBase64String(base64); }
            catch (FormatException) { throw Invalid(); }
        }

        private static void ValidateMaterial(string path, string expectedSha256, bool privateKey)
        {
            string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string vendor = Path.Combine(common, "PraetorianSystems");
            string policyDirectory = Path.Combine(vendor, "mRemoteNG");
            string materialDirectory = Path.Combine(policyDirectory, "ssh-material");
            if (!IsApprovedMaterialPath(path, materialDirectory)) throw Invalid();
            ValidateDirectory(materialDirectory, DangerousFileRights);
            byte[] expected = Convert.FromHexString(expectedSha256);
            byte[] bytes = ReadProtectedFile(path, 4 * 1024 * 1024, privateKey);
            if (!HashAndClearMaterial(bytes, expected))
                throw Invalid();
        }

        internal static bool HashAndClearMaterial(byte[] bytes, byte[] expectedSha256)
        {
            try
            {
                byte[] actual = SHA256.HashData(bytes);
                return CryptographicOperations.FixedTimeEquals(expectedSha256, actual);
            }
            finally
            {
                // IdentityFile may be a private key. The validator needs only
                // its digest and must not retain the file bytes until GC.
                CryptographicOperations.ZeroMemory(bytes);
            }
        }

        internal static bool IsApprovedMaterialPath(string path, string materialDirectory)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > 1024 ||
                path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.IndexOf(':', 2) >= 0 ||
                path.IndexOfAny(new[] { '%', '$', '~', '*', '?', '"', '\'', ';', '&', '|', '<', '>' }) >= 0 ||
                path.Any(char.IsControl) || path.Any(char.IsWhiteSpace) ||
                !Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            string name = Path.GetFileName(full);
            if (name.Length is < 1 or > 128 || !char.IsAsciiLetterOrDigit(name[0]) ||
                !char.IsAsciiLetterOrDigit(name[^1]) ||
                !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) return false;
            if (!full.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetDirectoryName(full)!.Equals(materialDirectory, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        private static void ValidateDirectory(string path, FileSystemRights dangerousRights)
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw Invalid();
            ValidateFileAcl(FileSystemAclExtensions.GetAccessControl(directory,
                AccessControlSections.Owner | AccessControlSections.Access), dangerousRights);
        }

        private static byte[] ReadProtectedFile(string path, int maximumBytes, bool privateKey = false)
        {
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                file.Length is < 1 || file.Length > maximumBytes) throw Invalid();
            FileSecurity acl = FileSystemAclExtensions.GetAccessControl(file,
                AccessControlSections.Owner | AccessControlSections.Access);
            ValidateFileAcl(acl, DangerousFileRights);
            if (privateKey) ValidatePrivateKeyReadAcl(acl);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out NativeFileIdentity identity) ||
                identity.NumberOfLinks != 1 || stream.Length is < 1 || stream.Length > maximumBytes)
                throw Invalid();
            byte[] bytes = new byte[checked((int)stream.Length)];
            try
            {
                stream.ReadExactly(bytes);
                if (stream.Length != bytes.Length) throw Invalid();
                // The path must still identify the same opened file after the
                // read. FileShare.Read denies concurrent write/delete opens.
                using var second = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!GetFileInformationByHandle(second.SafeFileHandle, out NativeFileIdentity after) ||
                    identity.VolumeSerialNumber != after.VolumeSerialNumber ||
                    identity.FileIndexHigh != after.FileIndexHigh ||
                    identity.FileIndexLow != after.FileIndexLow || after.NumberOfLinks != 1)
                    throw Invalid();
                return bytes;
            }
            catch
            {
                CryptographicOperations.ZeroMemory(bytes);
                throw;
            }
        }

        internal static void ValidateRegistryAcl(RegistrySecurity security)
        {
            ValidateOwnerAndDacl(security);
            foreach (RegistryAccessRule rule in security.GetAccessRules(true, true,
                         typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Allow &&
                    !IsTrustedWriter((SecurityIdentifier)rule.IdentityReference) &&
                    (rule.RegistryRights & DangerousRegistryRights) != 0)
                    throw Invalid();
            }
        }

        internal static void ValidateFileAcl(FileSystemSecurity security, FileSystemRights dangerousRights)
        {
            ValidateOwnerAndDacl(security);
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true,
                         typeof(SecurityIdentifier)))
            {
                if (rule.AccessControlType == AccessControlType.Allow &&
                    !IsTrustedWriter((SecurityIdentifier)rule.IdentityReference) &&
                    (rule.FileSystemRights & dangerousRights) != 0)
                    throw Invalid();
            }
        }

        internal static void ValidatePrivateKeyReadAcl(FileSecurity security)
        {
            SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User ?? throw Invalid();
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true,
                         typeof(SecurityIdentifier)))
            {
                var sid = (SecurityIdentifier)rule.IdentityReference;
                if (rule.AccessControlType == AccessControlType.Allow &&
                    !IsTrustedWriter(sid) && !sid.Equals(currentUser) &&
                    (rule.FileSystemRights & FileSystemRights.ReadData) != 0)
                    throw Invalid();
            }
        }

        private static void ValidateOwnerAndDacl(ObjectSecurity security)
        {
            if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
                !IsTrustedOwner(owner)) throw Invalid();
            var descriptor = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
            if (descriptor.DiscretionaryAcl == null) throw Invalid();
        }

        private static bool IsTrustedOwner(SecurityIdentifier sid) =>
            sid.Equals(Administrators) || sid.Equals(LocalSystem) || sid.Equals(TrustedInstaller);

        private static bool IsTrustedWriter(SecurityIdentifier sid) =>
            IsTrustedOwner(sid) || sid.Equals(CreatorOwner);

        private static ManagedSshPolicyException Invalid() => new();

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeFileTime
        {
            internal uint Low;
            internal uint High;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeFileIdentity
        {
            internal uint Attributes;
            internal NativeFileTime CreationTime;
            internal NativeFileTime LastAccessTime;
            internal NativeFileTime LastWriteTime;
            internal uint VolumeSerialNumber;
            internal uint FileSizeHigh;
            internal uint FileSizeLow;
            internal uint NumberOfLinks;
            internal uint FileIndexHigh;
            internal uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle,
            out NativeFileIdentity information);
    }
}
