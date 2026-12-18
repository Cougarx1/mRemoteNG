using System.Runtime.Versioning;
using System.Windows.Forms;
using mRemoteNG.App.Info;
using mRemoteNG.Tools.WindowsRegistry;

namespace mRemoteNG.Config.Settings;

[SupportedOSPlatform("windows")]
internal static class AutoSaveInterval
{
    private const int Maximum = 9999;
    private const int LegacyOptionsDefault = 50;

    // 1.1.2 displayed 50 even on profiles that had never enabled the timer.
    // Preserve the previous startup behavior in that ambiguous case. A new
    // explicit choice, including 50 or zero, updates both keys together.
    internal static int Resolve(int startup, int options, int? policy)
    {
        int minutes = policy ?? (options == LegacyOptionsDefault ? startup : options);
        return minutes is >= 0 and <= Maximum ? minutes : 0;
    }

    internal static bool Edited(int? previous, int minutes, int? policy)
        => policy == null && previous.HasValue && previous.Value != minutes &&
           minutes is >= 0 and <= Maximum;

    internal static int? ReadPolicy()
    {
        var entry = new WinRegistryEntry<int>(WindowsRegistryInfo.Hive,
            WindowsRegistryInfo.ConnectionOptions, "AutoSaveEveryMinutes").Read();
        entry.SetValidation(0, Maximum);
        if (!entry.IsSet) return null;
        return entry.IsValid ? entry.Value : 0;
    }

    internal static int Current() => Current(ReadPolicy());

    internal static int Current(int? policy)
        => Resolve(Properties.OptionsConnectionsPage.Default.AutoSaveEveryMinutes,
                   Properties.OptionsBackupPage.Default.AutoSaveEveryMinutes, policy);

    internal static void Apply(Timer timer, int minutes)
    {
        timer.Enabled = false;
        if (minutes is <= 0 or > Maximum) return;
        timer.Interval = checked(minutes * 60000);
        timer.Enabled = true;
    }
}
