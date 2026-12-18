using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using mRemoteNG.Config.Connections;
using mRemoteNG.Config.Settings;
using NUnit.Framework;

namespace mRemoteNGTests;

public class Upgrade113Tests
{
    private string root;
    private string PathFor(string version) => Path.Combine(root, version, "user.config");

    [SetUp]
    public void Start() => root = Directory.CreateTempSubdirectory("mrng113-").FullName;

    [TearDown]
    public void Finish() => Directory.Delete(root, true);

    private void Seed(string version, params (string name, string text)[] values)
    {
        Directory.CreateDirectory(Path.Combine(root, version));
        var sections = new XElement("sectionGroup", new XAttribute("name", "userSettings"));
        var settings = new XElement("userSettings");
        foreach (var pair in values)
        {
            var name = "mRemoteNG.Properties." + pair.name;
            sections.Add(new XElement("section", new XAttribute("name", name)));
            settings.Add(new XElement(name, new XElement("setting", new XElement("value", pair.text))));
        }
        new XElement("configuration", new XElement("configSections", sections), settings).Save(PathFor(version));
    }

    [Test]
    public void RecoverMissingGroupsWithoutMixingAccountsOrTouchingNewerChoices()
    {
        Seed("1.1.1.0", ("OptionsDBsPage","first"), ("OptionsThemePage","dark"), ("Settings","old"));
        Seed("1.1.2.0", ("OptionsDBsPage","second"), ("Settings","new"));
        Seed("1.1.4.0", ("Settings","future"));
        var dest = PathFor("1.1.3.0");
        var before = File.ReadAllBytes(PathFor("1.1.1.0"));
        ProfileUpgrade.Migrate(dest);
        Assert.That(XDocument.Load(dest).Descendants("value").Select(v => v.Value),
            Is.EquivalentTo(new[] { "dark","second","new" }));
        Assert.That(File.ReadAllBytes(PathFor("1.1.1.0")), Is.EqualTo(before));
        Seed("1.1.3.0", ("Settings","personal"));
        var applied = File.ReadAllBytes(dest);
        ProfileUpgrade.Migrate(dest);
        Assert.That(File.ReadAllBytes(dest), Is.EqualTo(applied));
    }

    [Test]
    public void RecoverGroupDeclaredInApplicationConfig()
    {
        Seed("1.1.1.0", ("Settings","toolbar"));
        var source = PathFor("1.1.1.0");
        var old = XDocument.Load(source);
        old.Root!.Element("configSections")!.Remove();
        old.Save(source);
        Seed("1.1.2.0", ("App","current"));
        var dest = PathFor("1.1.3.0");
        ProfileUpgrade.Migrate(dest);
        Assert.That(XDocument.Load(dest).Descendants("value").Select(v => v.Value),
            Is.EquivalentTo(new[] { "toolbar", "current" }));
    }

    [Test]
    public void ProfilesHaveIndependentVersionHistories()
    {
        Seed("1.1.3.0", ("App","current"));
        var local = PathFor("1.1.3.0");
        root = Path.Combine(root, "Roaming");
        try
        {
            Seed("1.1.2.0", ("Settings","tab shortcut"));
            ProfileUpgrade.Migrate(PathFor("1.1.3.0"));
            ProfileUpgrade.Migrate(local);
            Assert.That(XDocument.Load(PathFor("1.1.3.0")).Descendants("value").Single().Value, Is.EqualTo("tab shortcut"));
            Assert.That(XDocument.Load(local).Descendants("value").Single().Value, Is.EqualTo("current"));
        }
        finally { root = Directory.GetParent(root)!.FullName; }
    }

    [Test]
    public void CorruptLatestProfileCannotCauseAnOlderProfileToBeSelected()
    {
        Seed("1.1.1.0", ("Settings","old"));
        Seed("1.1.2.0", ("Settings","new"));
        File.WriteAllText(PathFor("1.1.2.0"), "<bad");
        Assert.Throws<System.Xml.XmlException>(() => ProfileUpgrade.Migrate(PathFor("1.1.3.0")));
        Assert.That(File.Exists(PathFor("1.1.3.0")), Is.False);
    }

    [Test]
    public void NoImportFromDifferentIdentityOrFuture()
    {
        Seed("1.1.4.0", ("Settings","future"));
        Seed("unrelated", ("Settings","unknown"));
        ProfileUpgrade.Migrate(PathFor("1.1.3.0"));
        Assert.That(File.Exists(PathFor("1.1.3.0")), Is.False);
    }

    [TestCase(null)]
    [TestCase("wrong")]
    public void MissingOrChangedApprovalRequiresInteractiveChoice(string prior)
    {
        var result = SqlRowVersionLayout.Decide("account",SqlRowVersionLayout.QualifiedShape,"login",null,prior);
        Assert.That(result.Offer?.Fingerprint, Is.EqualTo("account"));
    }

    [Test]
    public void OnlyExactContractCanUseInteractiveApproval()
    {
        Assert.Throws<SqlWriterException>(() => SqlRowVersionLayout.Decide("id","different","login",null,"id"));
        Assert.That(SqlRowVersionLayout.Decide("id",SqlRowVersionLayout.QualifiedShape,"login",null,"id").Offer, Is.Null);
    }

    [TestCase("")]
    [TestCase("other")]
    public void LocalApprovalCannotOverrideMachinePolicy(string policy)
        => Assert.Throws<SqlWriterException>(() =>
            SqlRowVersionLayout.Decide("id",SqlRowVersionLayout.QualifiedShape,"login",policy,"id"));

    [Test]
    public void RemovingMachinePolicyInvalidatesExistingManagedWriter()
    {
        var managed = SqlRowVersionLayout.Decide("id",SqlRowVersionLayout.QualifiedShape,"login","id","id");
        var without = SqlRowVersionLayout.Decide("id",SqlRowVersionLayout.QualifiedShape,"login",null,"id");
        Assert.That(managed.Binding, Is.Not.EqualTo(without.Binding));
    }
}
