#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using mRemoteNG.Config.Connections;
using mRemoteNG.Config.Settings;
using NUnit.Framework;

namespace mRemoteNGTests;

public class Servicing113Tests
{
    [TestCase(null)]
    [TestCase("pin")]
    [TestCase("different")]
    public void ClearedManagedBindingCannotFallBackToUser(string? saved)
    {
        Assert.Throws<SqlWriterException>(() => SqlRowVersionLayout.DecideWithPolicy(
            "pin",SqlRowVersionLayout.QualifiedShape,"account",null,saved,true));
    }

    [TestCase(null)]
    [TestCase(2)]
    [TestCase(-1)]
    [TestCase("1")]
    [TestCase(true)]
    public void MalformedPolicyIsNeverInterpretedAsOptOut(object? value)
        => Assert.Throws<SqlWriterException>(() => SqlRowVersionLayout.ValidatePolicy(value));

    [Test]
    public void EnforcedBindingMustMatchAndUnmanagedRetainsInteractiveRoute()
    {
        var shape = SqlRowVersionLayout.QualifiedShape;
        Assert.That(SqlRowVersionLayout.ValidatePolicy(1),Is.True);
        Assert.That(SqlRowVersionLayout.ValidatePolicy(0),Is.False);
        Assert.Throws<SqlWriterException>(() => SqlRowVersionLayout.DecideWithPolicy("pin",shape,"account","different","pin",true));
        var managed = SqlRowVersionLayout.DecideWithPolicy("pin",shape,"account","pin",null,true);
        Assert.That(managed.Binding,Is.EqualTo("managed:pin"));
        Assert.That(managed.Offer,Is.Null);
        Assert.That(SqlRowVersionLayout.DecideWithPolicy("pin",shape,"account",null,null,false).Offer,Is.Not.Null);
        Assert.That(SqlRowVersionLayout.DecideWithPolicy("pin",shape,"account",null,"pin",false).Offer,Is.Null);
        Assert.Throws<SqlWriterException>(() => SqlRowVersionLayout.DecideWithPolicy("pin","unknown","account",null,"pin",false));
    }

    [Test]
    public void PartialOptionsPreserveNewerValuesAndAccountBoundaries()
    {
        string folder=Directory.CreateTempSubdirectory("mrng113-history-").FullName;
        string FileFor(int n) => Path.Combine(folder,$"1.1.{n}.0","user.config");
        void Write(int n,params (string group,string key,string value)[] fields)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileFor(n))!);
            var groups = fields.GroupBy(x=>x.group);
            new XElement("configuration", new XElement("userSettings",
                groups.Select(g=>new XElement("mRemoteNG.Properties."+g.Key,
                    g.Select(x=>new XElement("setting",new XAttribute("name",x.key),
                        new XElement("value",x.value))))))).Save(FileFor(n));
        }
        try
        {
            Write(1,("App","MainFormSize","900, 560"),("App","ResetPanels","True"),
                ("OptionsConnectionsPage","AutoSaveEveryMinutes","17"),("OptionsConnectionsPage","ConnectionFilePath","older.xml"),
                ("OptionsDBsPage","SQLUser","older"),("OptionsDBsPage","SQLWriterApproval","unused"),
                ("OptionsCredentialsPage","DefaultPassword","synthetic"),
                ("OptionsUpdatesPage","UpdateProxyAuthPass","synthetic"),("OptionsUpdatesPage","UpdateChannel","test"));
            Write(2,("App","DoUpgrade","False"),("OptionsConnectionsPage","AutoSaveEveryMinutes","0"),
                ("OptionsConnectionsPage","ConnectionFilePath",""),("OptionsDBsPage","SQLHost","local.invalid"),
                ("OptionsCredentialsPage","DefaultUsername","new"),("OptionsUpdatesPage","UpdateProxyAddress","new.invalid"));
            var before = File.ReadAllBytes(FileFor(2));
            ProfileUpgrade.Migrate(FileFor(3));
            var doc=XDocument.Load(FileFor(3));
            var keys=doc.Descendants("setting").ToDictionary(x=>x.Attribute("name")!.Value,x=>x.Element("value")!.Value);
            Assert.That(keys["MainFormSize"], Is.EqualTo("900, 560"));
            Assert.That(keys["UpdateChannel"],Is.EqualTo("test"));
            Assert.That(keys["AutoSaveEveryMinutes"],Is.EqualTo("0"));
            Assert.That(keys["ConnectionFilePath"],Is.Empty);
            Assert.That(keys.Keys.Intersect(new[]{"ResetPanels","SQLUser","SQLWriterApproval","DefaultPassword","UpdateProxyAuthPass"}),Is.Empty);
            Assert.That(File.ReadAllBytes(FileFor(2)),Is.EqualTo(before));
            var first=File.ReadAllBytes(FileFor(3));
            ProfileUpgrade.Migrate(FileFor(3));
            Assert.That(File.ReadAllBytes(FileFor(3)),Is.EqualTo(first));
        }
        finally
        {
            // Remove only files created by this test under its private, newly allocated directory.
            foreach (int n in new[]{1,2,3})
            {
                string path=FileFor(n);
                if(File.Exists(path))File.Delete(path);
                if(Directory.Exists(Path.GetDirectoryName(path)))Directory.Delete(Path.GetDirectoryName(path)!);
            }
            Directory.Delete(folder);
        }
    }
}

