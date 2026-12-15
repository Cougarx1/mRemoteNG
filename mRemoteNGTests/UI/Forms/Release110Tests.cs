using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using mRemoteNG.App;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Container;
using mRemoteNG.Properties;
using mRemoteNG.Tools;
using mRemoteNG.Tree;
using mRemoteNG.Tree.Root;
using mRemoteNG.UI.Forms.OptionsPages;
using mRemoteNG.UI.Window;
using NUnit.Framework;

namespace mRemoteNGTests.UI.Forms;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public class Release110Tests
{
    [TestCase(null, "mRemoteNG")]
    [TestCase("", "mRemoteNG")]
    [TestCase("   ", "mRemoteNG")]
    [TestCase("Custom catalog", "Custom catalog")]
    public void CatalogDefaultsOnlyForMissingNames(string? input, string expected)
    {
        Assert.That(SqlServerPage.DatabaseNameOrDefault(input), Is.EqualTo(expected));
    }

    [Test]
    public void TestButtonValidatesUnsavedFieldsWithoutApplying()
    {
        using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(-20000, -20000), Size = new Size(750, 650) };
        using var page = new SqlServerPage();
        form.Controls.Add(page);
        var settings = OptionsDBsPage.Default;
        var snapshot = (settings.SQLDatabaseName, settings.SQLHost, settings.UseSQLServer);
        page.LoadSettings();
        form.Show();
        ((CheckBox)page.Controls.Find("chkUseSQLServer", true).Single()).Checked = true;
        var button = (Button)page.Controls.Find("btnTestConnection", true).Single();
        var status = page.Controls.Find("lblTestConnectionResults", true).Single();
        page.txtSQLServer.Clear();
        page.txtSQLDatabaseName.Text = "Custom catalog";
        Assert.That(button.CanSelect, Is.True);
        button.PerformClick();
        Assert.That(status.Text, Does.Contain("server name"));
        page.txtSQLServer.Text = "fixture.invalid";
        Assert.That(status.Text, Is.Empty);
        page.txtSQLAuthType.SelectedIndex = 1;
        page.txtSQLUsername.Clear();
        button.PerformClick();
        Assert.That(status.Text, Does.Contain("login name"));
        Assert.That((settings.SQLDatabaseName, settings.SQLHost, settings.UseSQLServer), Is.EqualTo(snapshot));
        Assert.That(page.txtSQLDatabaseName.Text, Is.EqualTo("Custom catalog"));
    }

    [Test]
    public void ImportDestinationUsesSelectedFolderOrParentAndFallsBackToConnections()
    {
        var root = new RootNodeInfo(RootNodeType.Connection);
        var folder = new ContainerInfo();
        var child = new ConnectionInfo();
        root.AddChild(folder);
        folder.AddChild(child);
        Assert.That(PortScanWindow.ImportDestination(null, root), Is.SameAs(root));
        Assert.That(PortScanWindow.ImportDestination(folder, root), Is.SameAs(folder));
        Assert.That(PortScanWindow.ImportDestination(child, root), Is.SameAs(folder));
        Assert.That(PortScanWindow.ImportDestination(new RootPuttySessionsNodeInfo(), root), Is.SameAs(root));
    }

    [Test]
    public void ImportButtonReportsSelectionFilterAndActualAdditions()
    {
        var previous = AppWindows.TreeForm;
        using var destination = new ConnectionTreeWindow();
        try
        {
            AppWindows.TreeForm = destination;
            var model = new ConnectionTreeModel();
            var root = new RootNodeInfo(RootNodeType.Connection) { Name = "Test root" };
            model.AddRootNode(root);
            destination.ConnectionTree.ConnectionTreeModel = model;
            using var window = new PortScanWindow { ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) };
            window.Show();
            var status = window.Controls.Find("lblImportResult", true).Single();
            var fixture = new ScanHost("192.0.2.1") { Rdp = true };
            window.olvHosts.AddObject(fixture);
            window.olvHosts.AddObject(new ScanHost("192.0.2.2") { Rdp = true });
            window.btnImport.PerformClick();
            Assert.That(status.Text, Does.Contain("Select one"));
            window.olvHosts.SelectedObject = fixture;
            window.cbProtocol.SelectedItem = "SSH2";
            window.btnImport.PerformClick();
            Assert.That(status.Text, Does.Contain("No selected rows"));
            Assert.That(root.Children, Is.Empty);
            window.cbProtocol.SelectedItem = "RDP";
            window.btnImport.PerformClick();
            Assert.That(status.Text, Does.Contain("Added 1 of 1 to Test root"));
            var imported = root.Children.Single();
            Assert.That(imported.Hostname, Is.EqualTo(fixture.HostIp));
            Assert.That(imported.Protocol, Is.EqualTo(ProtocolType.RDP));
            Assert.That(imported.Parent, Is.SameAs(root));
        }
        finally { AppWindows.TreeForm = previous; }
    }
}
