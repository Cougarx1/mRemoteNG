using System;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace mRemoteNG.Config.Settings;

// LocalFileSettingsProvider keys its per-user directory by executable identity and version.
// Run before reading even the startup options. Never import from another application path.
internal static class ProfileUpgrade
{
    internal static void Run()
    {
#if !PORTABLE
        // Quick Connect and tab navigation use SettingsManageability.Roaming.
        // Each provider has a separate version history and must retain its own current file.
        Migrate(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoaming).FilePath);
        Migrate(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath);
#endif
    }

    // Recover only absent fields in sections that 1.1.2 could leave partially written.
    // Existing values always win, including explicit defaults. Never mix SQL or user credentials.
    private static void RecoverPartialSection(XElement newer, XElement older)
    {
        var section = newer.Name.LocalName;
        if (section is not ("mRemoteNG.Properties.App" or
            "mRemoteNG.Properties.OptionsConnectionsPage" or
            "mRemoteNG.Properties.OptionsUpdatesPage")) return;
        var present = newer.Elements("setting")
            .Select(item => (string?)item.Attribute("name")).ToHashSet(StringComparer.Ordinal);
        // Keep the proxy destination and credentials together. Never splice an older
        // proxy field into a configuration that has any newer proxy choice.
        bool partialProxy = present.Any(key => key?.StartsWith("UpdateProxy", StringComparison.Ordinal) == true
            || key == "UpdateUseProxy");
        foreach (var item in older.Elements("setting"))
        {
            string? key = (string?)item.Attribute("name");
            if (string.IsNullOrEmpty(key) || present.Contains(key)) continue;
            bool recover = section switch
            {
                "mRemoteNG.Properties.App" => key is "MainFormSize" or "MainFormLocation" or "MainFormState"
                    or "MainFormRestoreSize" or "MainFormRestoreLocation" or "MainFormKiosk" or "StartOnScreen",
                "mRemoteNG.Properties.OptionsConnectionsPage" => key is "AutoSaveEveryMinutes"
                    or "ConnectionFilePath" or "cbConnectionsPageInOptionMenu",
                _ => key is "UpdateChannel" or "CheckForUpdatesOnStartup" or "CheckForUpdatesFrequencyDays"
                    or "CheckForUpdatesAsked" or "CheckForUpdatesLastCheck" or "cbUpdatesPageInOptionMenu" ||
                    (!partialProxy && key is ("UpdateProxyAddress" or "UpdateProxyAuthPass" or "UpdateProxyAuthUser"
                    or "UpdateProxyPort" or "UpdateProxyUseAuthentication" or "UpdateUseProxy"))
            };
            if (!recover) continue;
            newer.Add(new XElement(item));
            present.Add(key);
        }
    }

    internal static void Migrate(string destination)
    {
        var current = new FileInfo(destination);
        var root = current.Directory?.Parent;
        if (current.Exists || root == null || !root.Exists ||
            !Version.TryParse(current.Directory!.Name, out var version)) return;

        XDocument? profile = null;
        foreach (var prior in root.EnumerateDirectories()
                     .Select(d => (Directory: d, Version: Version.TryParse(d.Name, out var v) ? v : null))
                     .Where(p => p.Version >= new Version(1, 1, 0, 0) && p.Version < version)
                     .OrderByDescending(p => p.Version))
        {
            if ((prior.Directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var source = new FileInfo(Path.Combine(prior.Directory.FullName, current.Name));
            if (!source.Exists) continue;
            if ((source.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The previous profile is redirected.");

            var document = XDocument.Load(source.FullName, LoadOptions.PreserveWhitespace);
            var settings = document.Root?.Element("userSettings")
                ?? throw new InvalidDataException("Missing user settings.");
            if (profile == null) profile = document;
            else
            {
                // Recover absent groups plus a limited set of absent 1.1.2 preferences.
                var target = profile.Root!.Element("userSettings")!;
                var sections = profile.Root.Element("configSections")?.Elements("sectionGroup")
                    .SingleOrDefault(g => (string?)g.Attribute("name") == "userSettings");
                foreach (var group in settings.Elements())
                {
                    string name = group.Name.LocalName;
                    if (!name.StartsWith("mRemoteNG.Properties.", StringComparison.Ordinal)) continue;
                    if (target.Element(group.Name) is XElement currentGroup)
                    {
                        RecoverPartialSection(currentGroup, group);
                        continue;
                    }
                    var declaration = document.Descendants("section")
                        .SingleOrDefault(s => (string?)s.Attribute("name") == name);
                    // Settings inherits its declaration from mRemoteNG.dll.config.
                    if (declaration != null)
                    {
                        if (sections == null) throw new InvalidDataException("Missing userSettings declaration.");
                        if (!sections.Elements("section").Any(s => (string?)s.Attribute("name") == name))
                            sections.Add(new XElement(declaration));
                    }
                    else if (name != "mRemoteNG.Properties.Settings")
                        throw new InvalidDataException("Missing settings declaration.");
                    target.Add(new XElement(group));
                }
            }
            if (prior.Version >= new Version(1, 1, 3, 0)) break;
        }
        if (profile == null) return;

        current.Directory.Create();
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                profile.Save(file, SaveOptions.DisableFormatting);
                file.Flush(true);
            }
            try { File.Move(temporary, destination); }
            catch (IOException) when (File.Exists(destination)) { /* Another instance finished first. */ }
        }
        finally { File.Delete(temporary); }
    }
}
