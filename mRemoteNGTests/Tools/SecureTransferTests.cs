using mRemoteNG.Tools;
using NUnit.Framework;
using Renci.SshNet;

namespace mRemoteNGTests.Tools;

internal class SecureTransferTests
{
    [Test]
    [Apartment(System.Threading.ApartmentState.STA)]
    public void TransferWindowOffersQuotingChoicesAndDisablesThemForSftp()
    {
        using var window = new mRemoteNG.UI.Window.SSHTransferWindow();
        var choices = (System.Windows.Forms.ComboBox)window.Controls.Find("cboScpPathQuoting", true)[0];
        Assert.That(choices.Items.Count, Is.EqualTo(3));
        Assert.That(choices.SelectedIndex, Is.EqualTo((int)SecureTransfer.ScpPathQuoting.ShellQuote));
        Assert.That(choices.Enabled, Is.True);
        ((System.Windows.Forms.RadioButton)window.Controls.Find("radProtSFTP", true)[0]).Checked = true;
        Assert.That(choices.Enabled, Is.False);
        ((System.Windows.Forms.RadioButton)window.Controls.Find("radProtSCP", true)[0]).Checked = true;
        Assert.That(choices.Enabled, Is.True);
    }

    [Test]
    public void ScpClient_UsesShellQuotingForRemotePaths()
    {
        using var transfer = new SecureTransfer("example.invalid", "test", "test", 22, SecureTransfer.SSHTransferProtocol.SCP);
        using var client = transfer.CreateScpClient();
        Assert.That(client.RemotePathTransformation, Is.SameAs(RemotePathTransformation.ShellQuote));
        Assert.That(client.RemotePathTransformation.Transform("/tmp/$(command)"), Is.EqualTo("'/tmp/$(command)'"));
    }

    [TestCase(SecureTransfer.ScpPathQuoting.ShellQuote, "'/tmp/a $file'")]
    [TestCase(SecureTransfer.ScpPathQuoting.DoubleQuote, "\"/tmp/a $file\"")]
    [TestCase(SecureTransfer.ScpPathQuoting.None, "/tmp/a $file")]
    public void ScpClient_UsesSelectedQuoting(SecureTransfer.ScpPathQuoting quoting, string expected)
    {
        using var transfer = new SecureTransfer("example.invalid", "test", "test", 22, SecureTransfer.SSHTransferProtocol.SCP)
        { PathQuoting = quoting };
        using var client = transfer.CreateScpClient();
        Assert.That(client.RemotePathTransformation.Transform("/tmp/a $file"), Is.EqualTo(expected));
    }

    [TestCase(SecureTransfer.SSHTransferProtocol.SCP)]
    [TestCase(SecureTransfer.SSHTransferProtocol.SFTP)]
    public void CleanupBeforeConnect_DoesNotThrow(SecureTransfer.SSHTransferProtocol protocol)
    {
        using var transfer = new SecureTransfer("example.invalid", "test", "test", 22, protocol);
        Assert.That(() => transfer.Disconnect(), Throws.Nothing);
        Assert.That(() => transfer.Dispose(), Throws.Nothing);
    }
}
