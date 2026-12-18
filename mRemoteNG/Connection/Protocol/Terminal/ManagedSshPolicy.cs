using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using mRemoteNG.Resources.Language;

namespace mRemoteNG.Connection.Protocol.Terminal
{
    internal sealed class ManagedSshPolicyException : InvalidOperationException
    {
        internal ManagedSshPolicyException() : base(Language.TerminalManagedSshPolicyUnavailable) { }
    }

    // Only typed, signed values reach the SSH command line. There is no raw
    // option-name or SSH-config escape hatch in this object.
    internal sealed class ManagedSshPolicy
    {
        private static readonly Dictionary<string, HashSet<string>> ApprovedAlgorithms = new(StringComparer.Ordinal)
        {
            ["ciphers"] = Set("aes128-ctr", "aes256-ctr", "aes128-gcm@openssh.com",
                "aes256-gcm@openssh.com", "chacha20-poly1305@openssh.com"),
            ["kexAlgorithms"] = Set("curve25519-sha256", "curve25519-sha256@libssh.org",
                "ecdh-sha2-nistp256", "ecdh-sha2-nistp384", "ecdh-sha2-nistp521",
                "diffie-hellman-group14-sha256", "diffie-hellman-group16-sha512",
                "diffie-hellman-group18-sha512"),
            ["macs"] = Set("hmac-sha2-256", "hmac-sha2-512", "hmac-sha2-256-etm@openssh.com",
                "hmac-sha2-512-etm@openssh.com", "umac-128-etm@openssh.com"),
            ["hostKeyAlgorithms"] = Set("ssh-ed25519", "ssh-ed25519-cert-v01@openssh.com",
                "ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521",
                "rsa-sha2-256", "rsa-sha2-512"),
            ["pubkeyAcceptedAlgorithms"] = Set("ssh-ed25519", "ssh-ed25519-cert-v01@openssh.com",
                "ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521",
                "rsa-sha2-256", "rsa-sha2-512")
        };

        private readonly Dictionary<string, RestrictedSshAlias> _aliases;
        private readonly List<KeyValuePair<string, string>> _options;

        private ManagedSshPolicy(bool allowUserAliases,
            Dictionary<string, RestrictedSshAlias> aliases,
            List<KeyValuePair<string, string>> options)
        {
            AllowUserAliases = allowUserAliases;
            _aliases = aliases;
            _options = options;
        }

        internal bool AllowUserAliases { get; }
        internal IReadOnlyList<KeyValuePair<string, string>> Options => _options;
        internal bool TryGetAlias(string name, out RestrictedSshAlias? alias) =>
            _aliases.TryGetValue(name, out alias);

        // The pin is the SHA-256 of a DER SubjectPublicKeyInfo, stored with the
        // public key in administrator-protected HKLM. The detached signature is
        // RSA-PSS/SHA-256 over the exact manifest bytes.
        internal static ManagedSshPolicy VerifyAndParse(byte[] bytes, byte[] signature,
            byte[] signerSpki, string pinnedSpkiSha256, DateTimeOffset now,
            Action<string, string, bool> validateMaterial)
        {
            try
            {
                if (bytes.Length is < 1 or > 262144 || signature.Length is < 1 or > 1024 ||
                    signerSpki.Length is < 1 or > 1024 || pinnedSpkiSha256.Length != 64)
                    throw Invalid();
                byte[] expectedPin = Convert.FromHexString(pinnedSpkiSha256);
                byte[] actualPin = SHA256.HashData(signerSpki);
                if (!CryptographicOperations.FixedTimeEquals(expectedPin, actualPin)) throw Invalid();
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(signerSpki, out int consumed);
                if (consumed != signerSpki.Length || rsa.KeySize < 3072 ||
                    signature.Length != rsa.KeySize / 8 ||
                    !rsa.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                    throw Invalid();

                using JsonDocument document = JsonDocument.Parse(bytes,
                    new JsonDocumentOptions { AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 16 });
                return Parse(document.RootElement, now, validateMaterial);
            }
            catch (ManagedSshPolicyException) { throw; }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException or
                FormatException or JsonException or OverflowException or InvalidOperationException)
            {
                throw Invalid();
            }
        }

        private static ManagedSshPolicy Parse(JsonElement root, DateTimeOffset now,
            Action<string, string, bool> validateMaterial)
        {
            ExpectObject(root, "schemaVersion", "policyId", "notBeforeUtc", "notAfterUtc",
                "allowUserAliases", "hostTrust", "authentication", "cryptography", "aliases");
            if (Required(root, "schemaVersion").ValueKind != JsonValueKind.Number ||
                !Required(root, "schemaVersion").TryGetInt32(out int schemaVersion) || schemaVersion != 1)
                throw Invalid();
            string id = RequiredString(root, "policyId");
            if (id.Length is < 1 or > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
                throw Invalid();
            DateTimeOffset from = ParseUtc(RequiredString(root, "notBeforeUtc"));
            DateTimeOffset until = ParseUtc(RequiredString(root, "notAfterUtc"));
            if (from >= until || now < from || now >= until) throw Invalid();
            bool allowUserAliases = RequiredBool(root, "allowUserAliases");

            var options = new List<KeyValuePair<string, string>>();
            ParseHostTrust(Required(root, "hostTrust"), options, validateMaterial);
            if (root.TryGetProperty("authentication", out JsonElement authentication))
                ParseAuthentication(authentication, options, validateMaterial);
            if (root.TryGetProperty("cryptography", out JsonElement cryptography))
                ParseCryptography(cryptography, options);
            var aliases = new Dictionary<string, RestrictedSshAlias>(StringComparer.Ordinal);
            var caseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("aliases", out JsonElement aliasArray))
            {
                if (aliasArray.ValueKind != JsonValueKind.Array || aliasArray.GetArrayLength() > 256)
                    throw Invalid();
                foreach (JsonElement item in aliasArray.EnumerateArray())
                {
                    ExpectObject(item, "name", "hostName", "port", "user");
                    string name = RequiredString(item, "name");
                    string hostName = RequiredString(item, "hostName");
                    if (!RestrictedSshAliasResolver.IsExactAliasName(name) ||
                        !RestrictedSshAliasResolver.IsSafeAliasTarget(hostName) ||
                        !caseNames.Add(name)) throw Invalid();
                    int? port = null;
                    if (item.TryGetProperty("port", out JsonElement portValue))
                    {
                        if (portValue.ValueKind != JsonValueKind.Number ||
                            !portValue.TryGetInt32(out int number) || number is < 1 or > 65535)
                            throw Invalid();
                        port = number;
                    }
                    string? user = null;
                    if (item.TryGetProperty("user", out JsonElement userValue))
                    {
                        if (userValue.ValueKind != JsonValueKind.String) throw Invalid();
                        user = userValue.GetString();
                        // This is emitted only as one -l operand. Punctuation
                        // in a literal username is not SSH-config expansion.
                        if (user == null || !ProtocolTerminal.IsSafeSshUser(user)) throw Invalid();
                    }
                    aliases.Add(name, new RestrictedSshAlias(hostName, port, user));
                }
            }
            return new ManagedSshPolicy(allowUserAliases, aliases, options);
        }

        private static void ParseHostTrust(JsonElement trust,
            List<KeyValuePair<string, string>> options, Action<string, string, bool> validateMaterial)
        {
            ExpectObject(trust, "strictHostKeyChecking", "checkHostIP", "globalKnownHostsFile",
                "revokedHostKeys");
            string checking = RequiredString(trust, "strictHostKeyChecking");
            if (checking is not ("yes" or "ask")) throw Invalid();
            Add(options, "StrictHostKeyChecking", checking);
            AddOptionalBool(trust, "checkHostIP", "CheckHostIP", options);
            AddOptionalFile(trust, "globalKnownHostsFile", "GlobalKnownHostsFile", options,
                validateMaterial, privateKey: false);
            AddOptionalFile(trust, "revokedHostKeys", "RevokedHostKeys", options,
                validateMaterial, privateKey: false);
        }

        private static void ParseAuthentication(JsonElement authentication,
            List<KeyValuePair<string, string>> options, Action<string, string, bool> validateMaterial)
        {
            ExpectObject(authentication, "gssapiAuthentication", "gssapiDelegateCredentials",
                "identitiesOnly", "identityFile", "certificateFile");
            bool? gssapi = OptionalBool(authentication, "gssapiAuthentication");
            bool? delegateCredentials = OptionalBool(authentication, "gssapiDelegateCredentials");
            if (delegateCredentials == true && gssapi != true) throw Invalid();
            if (gssapi.HasValue) Add(options, "GSSAPIAuthentication", YesNo(gssapi.Value));
            if (delegateCredentials.HasValue)
                Add(options, "GSSAPIDelegateCredentials", YesNo(delegateCredentials.Value));
            AddOptionalBool(authentication, "identitiesOnly", "IdentitiesOnly", options);
            AddOptionalFile(authentication, "identityFile", "IdentityFile", options,
                validateMaterial, privateKey: true);
            AddOptionalFile(authentication, "certificateFile", "CertificateFile", options,
                validateMaterial, privateKey: false);
        }

        private static void ParseCryptography(JsonElement cryptography,
            List<KeyValuePair<string, string>> options)
        {
            ExpectObject(cryptography, "ciphers", "kexAlgorithms", "macs", "hostKeyAlgorithms",
                "pubkeyAcceptedAlgorithms");
            foreach ((string jsonName, string sshName) in new[]
            {
                ("ciphers", "Ciphers"), ("kexAlgorithms", "KexAlgorithms"), ("macs", "MACs"),
                ("hostKeyAlgorithms", "HostKeyAlgorithms"),
                ("pubkeyAcceptedAlgorithms", "PubkeyAcceptedAlgorithms")
            })
            {
                if (!cryptography.TryGetProperty(jsonName, out JsonElement list)) continue;
                if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is < 1 or > 16)
                    throw Invalid();
                var values = new List<string>();
                var unique = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonElement item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) throw Invalid();
                    string? value = item.GetString();
                    if (value == null || !ApprovedAlgorithms[jsonName].Contains(value) ||
                        !unique.Add(value)) throw Invalid();
                    values.Add(value);
                }
                Add(options, sshName, string.Join(',', values));
            }
        }

        private static void AddOptionalFile(JsonElement parent, string property, string sshName,
            List<KeyValuePair<string, string>> options, Action<string, string, bool> validateMaterial,
            bool privateKey)
        {
            if (!parent.TryGetProperty(property, out JsonElement file)) return;
            ExpectObject(file, "path", "sha256");
            string path = RequiredString(file, "path");
            string sha256 = RequiredString(file, "sha256");
            if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit)) throw Invalid();
            validateMaterial(path, sha256, privateKey);
            Add(options, sshName, path);
        }

        private static void AddOptionalBool(JsonElement parent, string property, string sshName,
            List<KeyValuePair<string, string>> options)
        {
            bool? value = OptionalBool(parent, property);
            if (value.HasValue) Add(options, sshName, YesNo(value.Value));
        }

        private static void Add(List<KeyValuePair<string, string>> options, string key, string value) =>
            options.Add(new KeyValuePair<string, string>(key, value));

        private static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);
        private static string YesNo(bool value) => value ? "yes" : "no";

        private static DateTimeOffset ParseUtc(string value)
        {
            if (!DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset result) ||
                result.Offset != TimeSpan.Zero) throw Invalid();
            return result;
        }

        private static void ExpectObject(JsonElement value, params string[] allowed)
        {
            if (value.ValueKind != JsonValueKind.Object) throw Invalid();
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in value.EnumerateObject())
                if (!unique.Add(property.Name) || !allowed.Contains(property.Name, StringComparer.Ordinal))
                    throw Invalid();
        }

        private static JsonElement Required(JsonElement parent, string name)
        {
            if (!parent.TryGetProperty(name, out JsonElement value)) throw Invalid();
            return value;
        }

        private static string RequiredString(JsonElement parent, string name)
        {
            JsonElement value = Required(parent, name);
            if (value.ValueKind != JsonValueKind.String) throw Invalid();
            string? text = value.GetString();
            if (string.IsNullOrEmpty(text) || text.Any(char.IsControl)) throw Invalid();
            return text;
        }

        private static bool RequiredBool(JsonElement parent, string name)
        {
            JsonElement value = Required(parent, name);
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid();
            return value.GetBoolean();
        }

        private static bool? OptionalBool(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out JsonElement value) ?
                value.ValueKind is JsonValueKind.True or JsonValueKind.False ?
                    value.GetBoolean() : throw Invalid() : null;

        private static ManagedSshPolicyException Invalid() => new();
    }
}
