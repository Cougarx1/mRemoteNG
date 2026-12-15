using System;
using System.Threading;
using Microsoft.Data.SqlClient;
using mRemoteNG.Config.DatabaseConnectors;
using mRemoteNG.Properties;
using mRemoteNG.UI.Forms.OptionsPages;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Connections;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public class SqlAuthenticationSelectionTests
{
    [Test]
    public void SelectingWindowsInTheSettingsPageUsesTheWindowsToken()
    {
        using var page = new SqlServerPage();
        page.txtSQLType.SelectedIndex = 0;
        page.txtSQLAuthType.SelectedIndex = 1;
        page.txtSQLUsername.Text = "priorLogin";
        page.txtSQLPassword.Text = "synthetic";
        page.txtSQLAuthType.SelectedIndex = 0;
        Assert.That(page.txtSQLUsername.Enabled, Is.False);
        Assert.That(page.txtSQLUsername.Text, Is.Not.Empty);
        var (user, password) = page.SelectedCredentials();
        Assert.That((user, password), Is.EqualTo(("", "")));
        Assert.That(page.txtSQLPassword.Text, Is.Empty);
        using var connector = new MSSqlDatabaseConnector(@"fixture.invalid\named", "fixture", user, password);
        var cs = new SqlConnectionStringBuilder(connector.DbConnection().ConnectionString);
        Assert.That(cs.IntegratedSecurity, Is.True);
        Assert.That(cs.ShouldSerialize("User ID"), Is.False);
        Assert.That(cs.ShouldSerialize("Password"), Is.False);
        Assert.That(cs.DataSource, Is.EqualTo(@"fixture.invalid\named"));
        Assert.That(cs.TrustServerCertificate, Is.False);
    }

    [TestCase(@"fixture.invalid\named", @"fixture.invalid\named")]
    [TestCase("fixture.invalid:1544", "fixture.invalid,1544")]
    [TestCase("tcp:fixture.invalid,1544", "tcp:fixture.invalid,1544")]
    public void SqlLoginPreservesEndpointAndChecksServerIdentity(string input, string endpoint)
    {
        using var page = new SqlServerPage();
        page.txtSQLType.SelectedIndex = 0;
        page.txtSQLAuthType.SelectedIndex = 1;
        Assert.Throws<InvalidOperationException>(() => page.SelectedCredentials());
        page.txtSQLUsername.Text = "lab_login";
        page.txtSQLPassword.Text = "synthetic";
        var (user, password) = page.SelectedCredentials();
        using var connector = new MSSqlDatabaseConnector(input, "fixture", user, password);
        var cs = new SqlConnectionStringBuilder(connector.DbConnection().ConnectionString);
        Assert.That(cs.IntegratedSecurity, Is.False);
        Assert.That(cs.UserID, Is.EqualTo("lab_login"));
        Assert.That(cs.DataSource, Is.EqualTo(endpoint));
        Assert.That(cs.TrustServerCertificate, Is.False);
        Assert.That(cs.Encrypt, Is.EqualTo(SqlConnectionEncryptOption.Mandatory));
    }
}
