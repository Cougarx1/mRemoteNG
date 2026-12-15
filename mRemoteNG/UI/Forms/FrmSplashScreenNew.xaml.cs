using System.Runtime.Versioning;
using mRemoteNG.App.Info;

namespace mRemoteNG.UI.Forms
{
    [SupportedOSPlatform("windows")]
    public partial class FrmSplashScreenNew
    {
        private static FrmSplashScreenNew? instance;

        public FrmSplashScreenNew()
        {
            InitializeComponent();
            VersionLine.Text = "Version " + EditionIdentity.VersionLine;
            EditionLine.Text = EditionIdentity.Edition;
        }

        public static FrmSplashScreenNew GetInstance() => instance ??= new FrmSplashScreenNew();
    }
}
