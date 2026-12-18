using System;
using mRemoteNG.Config.DatabaseConnectors;
using mRemoteNG.Config.Serializers.Versioning;
using NUnit.Framework;

namespace mRemoteNGTests.Config.Serializers.Versioning;

public class SqlVersion30To31UpgraderTests
{
    [Test]
    public void OnlyVersion30UsesTheAdditivePortIntentMigration()
    {
        using var connector = new MSSqlDatabaseConnector("", "", "", "");
        var upgrader = new SqlVersion30To31Upgrader(connector);

        Assert.That(upgrader.CanUpgrade(new Version(3, 0)), Is.True);
        Assert.That(upgrader.CanUpgrade(new Version(2, 9)), Is.False);
        Assert.That(upgrader.CanUpgrade(new Version(3, 1)), Is.False);
    }
}
