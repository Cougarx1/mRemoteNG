using mRemoteNG.Config.Settings;
using NUnit.Framework;

namespace mRemoteNGTests;

public class Interval113UTests
{
    [TestCase(17, 51, null, 51)]
    [TestCase(0, 51, null, 51)]
    [TestCase(17, 0, null, 0)]
    [TestCase(0, 50, null, 0)]
    [TestCase(17, 50, null, 17)]
    [TestCase(50, 50, null, 50)]
    [TestCase(17, 51, 50, 50)]
    [TestCase(17, 51, 0, 0)]
    [TestCase(17, 51, 10000, 0)]
    [TestCase(17, -1, null, 0)]
    [TestCase(17, 9999, null, 9999)]
    [TestCase(17, int.MaxValue, null, 0)]
    public void IntervalAndTimer(int startup, int options, int? policy, int expected)
    {
        var minutes = AutoSaveInterval.Resolve(startup, options, policy);
        Assert.That(minutes, Is.EqualTo(expected));
        using var timer = new System.Windows.Forms.Timer { Enabled = true };
        AutoSaveInterval.Apply(timer, minutes);
        Assert.That(timer.Enabled, Is.EqualTo(expected > 0));
        if (expected > 0) Assert.That(timer.Interval, Is.EqualTo(expected * 60000));
    }

    [TestCase(null, 50, null, false)]
    [TestCase(17, 17, null, false)]
    [TestCase(17, 50, null, true)]
    [TestCase(17, 0, null, true)]
    [TestCase(17, 0, 51, false)]
    [TestCase(17, 0, 0, false)]
    public void OnlySaveUserEdits(int? previous, int minutes, int? policy, bool save)
        => Assert.That(AutoSaveInterval.Edited(previous, minutes, policy), Is.EqualTo(save));
}
