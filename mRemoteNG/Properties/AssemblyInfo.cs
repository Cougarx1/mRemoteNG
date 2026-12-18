// Generated from branding/PraetorianSystems/identity.json.
using System.Reflection;
using System.Resources;
using mRemoteNG.App.Info;

[assembly: AssemblyTitle(EditionIdentity.Product)]
[assembly: AssemblyDescription(EditionIdentity.Edition + " · Multi-Remote Next Generation Connection Manager")]
[assembly: AssemblyCompany(EditionIdentity.Publisher)]
[assembly: AssemblyProduct(EditionIdentity.Product)]
[assembly: AssemblyCopyright("(c) 2026 mRemoteNG and contributors")]
[assembly: AssemblyConfiguration("x64")]
[assembly: AssemblyVersion("1.1.3.0")]
[assembly: AssemblyFileVersion("1.1.3.0")]
[assembly: AssemblyInformationalVersion(EditionIdentity.VersionLine + " · " + EditionIdentity.Edition)]
[assembly: AssemblyMetadata("PraetorianBuild", "1.1.3-B4-5054455B")]
[assembly: NeutralResourcesLanguage("en-US")]

namespace mRemoteNG.App.Info
{
    internal static class EditionIdentity
    {
        public const string Product = "mRemoteNG";
        public const string Publisher = "Praetorian Systems";
        public const string Edition = "Praetorian Systems Edition";
        public const string VersionLine = "1.1.3";
        public static bool ManualUpdatesOnly => "manual" == "manual";
    }
}


