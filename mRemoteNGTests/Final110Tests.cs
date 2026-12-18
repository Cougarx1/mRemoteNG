using System;
using System.Data;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using mRemoteNG.Config.Connections;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol.RDP;
using mRemoteNG.Properties;
using mRemoteNG.Security;
using mRemoteNG.Security.SymmetricEncryption;
using NUnit.Framework;

namespace mRemoteNGTests;

[NonParallelizable]
public class Final110Tests
{
    [TestCase("False", RDPDiskDrives.None)]
    [TestCase("True", RDPDiskDrives.All)]
    [TestCase("None", RDPDiskDrives.None)]
    [TestCase("Local", RDPDiskDrives.Local)]
    [TestCase("All", RDPDiskDrives.All)]
    [TestCase("Custom", RDPDiskDrives.Custom)]
    [TestCase("999", RDPDiskDrives.None)]
    public void DriveMigration(string saved, RDPDiskDrives expected) =>
        Assert.That(DefaultConnectionInfo.ParseDrives(saved), Is.EqualTo(expected));

    [Test]
    public void StartupSettingsRoundTrip()
    {
        var settings = new Settings { SettingsKey = Guid.NewGuid().ToString("N") };
        var info = DefaultConnectionInfo.Instance;
        var inheritance = DefaultConnectionInheritance.Instance;
        var before = info.GetSerializableProperties().ToDictionary(p => p, p => p.GetValue(info));
        var old = inheritance.GetProperties().ToDictionary(p => p, p => p.GetValue(inheritance));
        try
        {
            foreach (var p in before.Keys)
                Assert.That(typeof(Settings).GetProperty("ConDefault" + p.Name), Is.Not.Null, p.Name);
            foreach (var p in old.Keys)
                Assert.That(typeof(Settings).GetProperty("InhDefault" + p.Name)?.PropertyType, Is.EqualTo(typeof(bool)), p.Name);
            Assert.That(settings.ConDefaultConnectionFrameColor, Is.EqualTo("None"));
            Assert.That(settings.ConDefaultVaultOpenbaoSecretEngine, Is.EqualTo("Kv"));
            settings.ConDefaultRedirectDiskDrives = "True";
            settings.ConDefaultColor = "Blue";
            settings.ConDefaultTabColor = "Red";
            settings.ConDefaultVaultOpenbaoMount = "test";
            settings.ConDefaultVaultOpenbaoRole = "fixture";
            settings.InhDefaultTabColor = true;
            settings.InhDefaultRedirectDiskDrivesCustom = true;
            info.LoadFrom(settings, x => "ConDefault" + x);
            inheritance.LoadFrom(settings, x => "InhDefault" + x);
            Assert.That(info.RedirectDiskDrives, Is.EqualTo(RDPDiskDrives.All));
            Assert.That(info.Color, Is.EqualTo("Blue"));
            Assert.That(info.TabColor, Is.EqualTo("Red"));
            Assert.That(info.VaultOpenbaoMount, Is.EqualTo("test"));
            Assert.That(info.VaultOpenbaoRole, Is.EqualTo("fixture"));
            Assert.That(inheritance.TabColor && inheritance.RedirectDiskDrivesCustom, Is.True);
            info.RedirectDiskDrives = RDPDiskDrives.Custom;
            info.SaveTo(settings, x => "ConDefault" + x);
            Assert.That(settings.ConDefaultRedirectDiskDrives, Is.EqualTo("Custom"));
        }
        finally
        {
            foreach (var item in before) item.Key.SetValue(info, item.Value);
            foreach (var item in old) item.Key.SetValue(inheritance, item.Value);
        }
    }

    [TestCase("   ")]
    [TestCase("synthetic-秘密")]
    public void SharedSecretsRoundTrip(string value)
    {
        var provider = new LegacyRijndaelCryptographyProvider();
        using var key = "fixture-key".ConvertToSecureString();
        var stored = provider.Encrypt(value, key);
        Assert.That(stored, Is.Not.EqualTo(value));
        Assert.That(provider.Decrypt(stored, key), Is.EqualTo(value));
        Assert.That(provider.Encrypt(value, key), Is.Not.EqualTo(stored));
    }

    [Test]
    public void NeverWritePlaintextOnMissingKey() =>
        Assert.Throws<CryptographicException>(() => new LegacyRijndaelCryptographyProvider().Encrypt("fixture", new SecureString()));

    private static DataTable Rows()
    {
        var t = new DataTable();
        foreach (var name in new[] { "ConstantID", "Name", "ParentID", "Type", "LastChange" }) t.Columns.Add(name);
        SqlRowBaseline.SetKey(t);
        t.Rows.Add("a", "First", "0", "Container", "one");
        t.Rows.Add("b", "Second", "a", "Connection", "one");
        t.AcceptChanges();
        return t;
    }

    [Test]
    public void PreserveRemoteEditAndRejectLaterStaleWrite()
    {
        var original = Rows();
        var baseline = new SqlRowBaseline(original, Rows(), "key", "db");
        var server = Rows();
        server.Rows[0]["Name"] = "A";
        var local = Rows();
        local.Rows[0]["LastChange"] = "generated";
        local.Rows[1]["Name"] = "B";
        var next = baseline.Merge(server, local, "key", "db");
        Assert.That(server.Rows[0]["Name"], Is.EqualTo("A"));
        Assert.That(server.Rows[1]["Name"], Is.EqualTo("B"));
        Assert.That(next.NeedsRefresh, Is.True);
        server.AcceptChanges();
        next.ObserveCommitted(server);
        var stale = local.Copy();
        stale.Rows[0]["Name"] = "Lost update";
        Assert.Throws<DBConcurrencyException>(() => next.Merge(server, stale, "key", "db"));
    }

    [TestCase("delete")]
    [TestCase("edit")]
    [TestCase("timestamp")]
    [TestCase("source")]
    [TestCase("orphan")]
    [TestCase("cycle")]
    public void RejectConflicts(string operation)
    {
        var baseline = new SqlRowBaseline(Rows(), Rows(), "key", "db");
        var server = Rows();
        var local = Rows();
        local.Rows[1]["Name"] = "B";
        switch (operation)
        {
            case "delete": server.Rows.RemoveAt(1); break;
            case "edit": server.Rows[1]["Name"] = "remote"; break;
            case "timestamp": server.Rows[1]["LastChange"] = "remote"; break;
            case "orphan": server.Rows.RemoveAt(0); break;
            case "cycle": local.Rows[0]["ParentID"] = "a"; break;
        }
        Assert.Throws<DBConcurrencyException>(() => baseline.Merge(server, local, "key", operation == "source" ? "other" : "db"));
    }
}
