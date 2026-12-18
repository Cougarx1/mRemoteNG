using System;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using mRemoteNG.App;

namespace mRemoteNG.Security.SymmetricEncryption;

// This format is for a local SQL login setting only. Shared data needs a portable key.
[SupportedOSPlatform("windows")]
internal static class SqlLoginSecret
{
    private const string Prefix = "mrng:sql:v2:";
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes(Prefix);

    public static string Write(string password)
    {
        if (string.IsNullOrEmpty(password)) return string.Empty;
        byte[] clear = Encoding.UTF8.GetBytes(password);
        try
        {
            byte[] blob = ProtectedData.Protect(clear, Purpose, DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(blob);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public static string Read(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            if (value.Contains(':')) throw new CryptographicException("Unknown SQL login format.");
            return new LegacyRijndaelCryptographyProvider().Decrypt(value, Runtime.EncryptionKey);
        }
        byte[] blob = Convert.FromBase64String(value.Substring(Prefix.Length));
        byte[] clear = ProtectedData.Unprotect(blob, Purpose, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
}
