using System.Windows.Forms;
using NUnit.Framework;

namespace mRemoteNGTests;

[SetUpFixture]
public class WindowsFormsTestSetup
{
    [OneTimeSetUp]
    public void InitializeWindowsForms()
    {
        // Match application startup before any fixture creates native control handles.
        Application.EnableVisualStyles();
    }
}
