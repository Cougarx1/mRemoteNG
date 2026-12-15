using mRemoteNG.Config.Settings.Registry;
using System.Runtime.Versioning;

namespace mRemoteNG.Security
{
    [SupportedOSPlatform("windows")]
    public class SaveFilter
    {
        public SaveFilter(bool disableEverything = false)
        {
            if (disableEverything) return;
            SaveUsername = CommonRegistrySettings.AllowSaveUsernames;
            SavePassword = CommonRegistrySettings.AllowSavePasswords;
            SaveDomain = true;
            SaveCredentialId = true;
            SaveInheritance = true;
        }

        public bool SaveUsername { get; set; }

        public bool SavePassword { get; set; }

        public bool SaveDomain { get; set; }

        public bool SaveCredentialId { get; set; }

        public bool SaveInheritance { get; set; }

        // A closing application persists the post-disconnect state before it
        // closes live connection windows. The in-memory sessions stay intact
        // until the user has accepted the exit.
        public bool ForceDisconnected { get; set; }
    }
}
