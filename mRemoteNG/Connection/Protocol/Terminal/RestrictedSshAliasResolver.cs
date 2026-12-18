using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using mRemoteNG.Resources.Language;

namespace mRemoteNG.Connection.Protocol.Terminal
{
    // SSH config is read only as data. OpenSSH never receives this file: the
    // Terminal launch always supplies -F none and explicit operands instead.
    internal sealed record RestrictedSshAlias(string HostName, int? Port, string? User);

    internal static class RestrictedSshAliasResolver
    {
        internal const int MaximumConfigBytes = 256 * 1024;
        private const int MaximumLines = 1024;
        private const int MaximumLineLength = 4096;

        internal static RestrictedSshAlias? ResolveFromUserConfig(string requestedHost)
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(profile)) throw UnsupportedAlias();
            string directory = Path.Combine(profile, ".ssh");
            string path = Path.Combine(directory, "config");

            try
            {
                if (Directory.Exists(directory) &&
                    (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw UnsupportedAlias();
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw UnsupportedAlias();

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                byte[] bytes = new byte[MaximumConfigBytes + 1];
                int count = 0;
                int received;
                while (count < bytes.Length &&
                       (received = stream.Read(bytes, count, bytes.Length - count)) != 0)
                    count += received;
                if (count > MaximumConfigBytes) throw UnsupportedAlias();

                string text = new UTF8Encoding(false, true).GetString(bytes, 0, count);
                return ResolveText(requestedHost, text.TrimStart('\uFEFF'));
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                throw UnsupportedAlias();
            }
        }

        internal static RestrictedSshAlias? ResolveText(string requestedHost, string text)
        {
            if (Encoding.UTF8.GetByteCount(text) > MaximumConfigBytes) throw UnsupportedAlias();
            string[] lines = text.Split('\n');
            if (lines.Length > MaximumLines) throw UnsupportedAlias();

            bool inHost = false;
            bool selected = false;
            bool found = false;
            bool selectedUnsupported = false;
            bool ambiguousUnmatchedShortName = false;
            bool globalAffectsSelected = false;
            bool patternAffectsSelected = false;
            bool opaqueHostSyntax = false;
            bool dynamicDirective = false;
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? hostName = null;
            string? user = null;
            int? port = null;

            foreach (string rawLine in lines)
            {
                if (rawLine.Length > MaximumLineLength) throw UnsupportedAlias();
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;

                int keywordEnd = 0;
                while (keywordEnd < line.Length && !char.IsWhiteSpace(line[keywordEnd]))
                    keywordEnd++;
                string keyword = line[..keywordEnd];
                string value = line[keywordEnd..].TrimStart();

                // OpenSSH also accepts keyword=value and quoted Host patterns.
                // This small data-only parser cannot safely classify all such
                // patterns, so they block launch instead of becoming DNS fallbacks.
                if (keyword.StartsWith("Host=", StringComparison.OrdinalIgnoreCase))
                {
                    opaqueHostSyntax = true;
                    inHost = true;
                    selected = false;
                    continue;
                }

                if (keyword.Equals("Host", StringComparison.OrdinalIgnoreCase))
                {
                    inHost = true;
                    selected = false;
                    string[] names = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (names.Length != 1 || !IsExactAliasName(names[0]))
                    {
                        if (names.Length == 0 || names.Any(name => name.Any(c =>
                                !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-' or '*' or '?' or '!'))))
                            opaqueHostSyntax = true;
                        if (names.Length == 0 ||
                            names.Any(name => name.Contains('*') || name.Contains('?') || name.StartsWith('!')))
                            ambiguousUnmatchedShortName = true;
                        if (names.Any(name => PatternMayMatch(name, requestedHost)))
                            patternAffectsSelected = true;
                        continue;
                    }
                    if (!seenNames.Add(names[0]) &&
                        names[0].Equals(requestedHost, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedUnsupported = true;
                        ambiguousUnmatchedShortName = true;
                    }
                    // Windows OpenSSH 9.5p2 matches exact Host spellings by case.
                    selected = names[0].Equals(requestedHost, StringComparison.Ordinal);
                    if (selected)
                    {
                        if (found) selectedUnsupported = true;
                        found = true;
                    }
                    continue;
                }

                // Never follow Include or evaluate Match. A selected stanza is
                // rejected; an unrelated exact stanza is discarded as data.
                // Either directive makes an unmatched short name ambiguous.
                if (keyword.Equals("Include", StringComparison.OrdinalIgnoreCase) ||
                    keyword.Equals("Match", StringComparison.OrdinalIgnoreCase))
                {
                    // Include may introduce unknown Host/Match blocks, and Match
                    // can apply after an unrelated Host stanza. Their scope
                    // cannot be proved irrelevant without running OpenSSH's
                    // configuration language, so fail every remote launch.
                    dynamicDirective = true;
                    ambiguousUnmatchedShortName = true;
                    if (selected) selectedUnsupported = true;
                    if (!inHost) globalAffectsSelected = true;
                    if (keyword.Equals("Match", StringComparison.OrdinalIgnoreCase)) selected = false;
                    continue;
                }

                if (!inHost)
                {
                    globalAffectsSelected = true;
                    ambiguousUnmatchedShortName = true;
                    continue;
                }
                if (!selected) continue;

                bool quotedUser = keyword.Equals("User", StringComparison.OrdinalIgnoreCase) &&
                                  value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"');
                if (value.Length == 0 || value.StartsWith('=') ||
                    (value.Contains('#') && !quotedUser) ||
                    value.EndsWith('\\') || value.Any(char.IsControl))
                {
                    selectedUnsupported = true;
                    continue;
                }

                if (keyword.Equals("HostName", StringComparison.OrdinalIgnoreCase))
                {
                    if (hostName != null || value.Any(char.IsWhiteSpace) || value.Contains('"') ||
                        value.Contains('%') || value.Contains("${", StringComparison.Ordinal))
                        selectedUnsupported = true;
                    else hostName = value;
                }
                else if (keyword.Equals("Port", StringComparison.OrdinalIgnoreCase))
                {
                    if (port != null || value.Any(char.IsWhiteSpace) || value.Contains('"'))
                        selectedUnsupported = true;
                    else if (!value.All(char.IsAsciiDigit) ||
                             !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ||
                             parsed is < 1 or > 65535)
                        throw InvalidAliasTarget();
                    else port = parsed;
                }
                else if (keyword.Equals("User", StringComparison.OrdinalIgnoreCase))
                {
                    if (user != null) selectedUnsupported = true;
                    else
                    {
                        if (quotedUser)
                            value = value[1..^1];
                        if ((!quotedUser && value.Any(char.IsWhiteSpace)) ||
                            value.Contains('"') || ContainsSshExpansion(value))
                            selectedUnsupported = true;
                        else user = value;
                    }
                }
                else
                {
                    selectedUnsupported = true;
                }
            }

            if (!found)
            {
                if (opaqueHostSyntax || dynamicDirective || patternAffectsSelected ||
                    globalAffectsSelected ||
                    (IsShortName(requestedHost) && ambiguousUnmatchedShortName))
                    throw UnsupportedAlias();
                return null;
            }
            if (opaqueHostSyntax || dynamicDirective || selectedUnsupported ||
                globalAffectsSelected || patternAffectsSelected)
                throw UnsupportedAlias();
            if (hostName == null) throw InvalidAliasTarget();
            string target = hostName;
            if (!IsSafeAliasTarget(target) ||
                (user != null && !ProtocolTerminal.IsSafeSshUser(user)))
                throw InvalidAliasTarget();
            return new RestrictedSshAlias(target, port, user);
        }

        internal static bool IsShortName(string value) =>
            !value.Contains('.') && !value.Contains(':') && !value.Contains('[');

        private static bool ContainsSshExpansion(string value)
        {
            if (value.Contains("${", StringComparison.Ordinal)) return true;
            const string tokens = "%CdfHhIijkKLlnprTtu";
            for (int i = 0; i + 1 < value.Length; i++)
                if (value[i] == '%' && tokens.Contains(value[i + 1])) return true;
            return false;
        }

        private static bool PatternMayMatch(string pattern, string host)
        {
            if (pattern.StartsWith('!')) return true;
            int p = 0, h = 0, star = -1, retry = 0;
            while (h < host.Length)
            {
                if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == host[h]))
                {
                    p++;
                    h++;
                }
                else if (p < pattern.Length && pattern[p] == '*')
                {
                    star = p++;
                    retry = h;
                }
                else if (star >= 0)
                {
                    p = star + 1;
                    h = ++retry;
                }
                else return false;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        internal static bool IsExactAliasName(string value) =>
            value.Length is >= 1 and <= 255 && char.IsAsciiLetterOrDigit(value[0]) &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

        internal static bool IsSafeAliasTarget(string value)
        {
            if (!ProtocolTerminal.IsSafeSshHost(value) || value.Contains('%')) return false;
            string ip = value.StartsWith('[') && value.EndsWith(']') ? value[1..^1] : value;
            if (IPAddress.TryParse(ip, out _)) return true;
            if (value.Length > 253 || value.Contains(':')) return false;
            return value.Split('.').All(label => label.Length is >= 1 and <= 63 &&
                char.IsAsciiLetterOrDigit(label[0]) && char.IsAsciiLetterOrDigit(label[^1]) &&
                label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
        }

        private static ArgumentException UnsupportedAlias() => new(Language.TerminalUnsupportedSshAlias);
        private static ArgumentException InvalidAliasTarget() => new(Language.TerminalInvalidAliasTarget);
    }
}
