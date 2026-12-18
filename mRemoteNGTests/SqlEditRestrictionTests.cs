using System;
using System.ComponentModel;
using mRemoteNG.Config.Connections;
using mRemoteNG.Config.Serializers.ConnectionSerializers.Sql;
using mRemoteNG.Connection;
using mRemoteNG.Tree.Root;
using mRemoteNG.UI.Controls.FilteredPropertyGrid;
using NUnit.Framework;

namespace mRemoteNGTests;

public class SqlEditRestrictionTests
{
    [TestCase("3.0", false, false, "3.0 view-only")]
    [TestCase("3.1", true, false, "3.1 view-only")]
    [TestCase("3.2", true, false, "3.2 view-only")]
    [TestCase("3.6", true, false, "3.6 view-only")]
    [TestCase("3.2", true, true, "3.2 view-only")]
    [TestCase("3.1", false, true, "Read only selected")]
    [TestCase("3.1", false, false, "")]
    public void ModeFollowsLoadedSource(string version, bool reduced, bool readOnly, string expected)
    {
        var root = new RootNodeInfo(RootNodeType.Connection);
        SqlConnectionsLoader.ApplyRootMetadata(root, new SqlConnectionListMetaData
        {
            Name = "Test", Protected = "marker", ConfVersion = Version.Parse(version),
            LegacyLayoutRoot = reduced
        });
        var reason = ConnectionsService.EditRestriction(true, root, readOnly);
        if (expected.Length == 0) Assert.That(reason, Is.Empty);
        else Assert.That(reason, Does.Contain(expected));
        Assert.That(ConnectionsService.EditRestriction(false, root, readOnly), Is.Empty);
    }

    [TestCase(true, false, true)]
    [TestCase(true, true, false)]
    [TestCase(false, false, false)]
    public void PreviousSessionCanCloseLocallyOnlyWithoutDurableEdits(bool sql, bool dirty, bool expected)
    {
        Assert.That(ConnectionsService.CanUseLocalSqlExitSave(sql, dirty, true, viewOnly: true),
            Is.EqualTo(expected));
    }

    [Test]
    public void ReadOnlyDescriptorDoesNotMutateSharedMetadata()
    {
        var node = new ConnectionInfo { Name = "Example" };
        var descriptor = TypeDescriptor.GetProperties(node)["Name"];
        var wrapper = new ObjectWrapper(node) { ViewOnly = true };
        wrapper.PropertyDescriptors.Add(descriptor);
        var view = wrapper.GetProperties()["Name"];
        Assert.That(view.IsReadOnly, Is.True);
        Assert.That(view.GetValue(node), Is.EqualTo("Example"));
        wrapper.ViewOnly = false;
        Assert.That(wrapper.GetProperties()["Name"].IsReadOnly, Is.False);
    }
}
