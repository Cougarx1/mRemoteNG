using System.Windows.Forms;
using mRemoteNG.UI.Forms;
using NUnit.Framework;

namespace mRemoteNGTests;

public class SqlConfirmation113WTests
{
    [TestCase(DialogResult.None, false)]
    [TestCase(DialogResult.Yes, true)]
    [TestCase(DialogResult.No, false)]
    [TestCase(DialogResult.Cancel, false)]
    [TestCase(DialogResult.OK, false)]
    [TestCase(DialogResult.Abort, false)]
    [TestCase(DialogResult.Retry, false)]
    [TestCase(DialogResult.Ignore, false)]
    public void OnlyExplicitYesContinues(DialogResult choice, bool expected)
    {
        int calls = 0;
        var actual = SqlWriterActivation.Confirm(null, "synthetic warning",
            (owner, warning, title, buttons, icon, focus) =>
            {
                ++calls;
                Assert.That(warning, Is.EqualTo("synthetic warning"));
                Assert.That(title, Is.EqualTo("Confirm exclusive SQL writing"));
                Assert.That(buttons, Is.EqualTo(MessageBoxButtons.YesNoCancel));
                Assert.That(icon, Is.EqualTo(MessageBoxIcon.Warning));
                Assert.That(focus, Is.EqualTo(MessageBoxDefaultButton.Button2));
                return choice;
            });
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(actual, Is.EqualTo(expected));
    }
}
