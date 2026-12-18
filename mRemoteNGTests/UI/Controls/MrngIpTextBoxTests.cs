using System.Linq;
using System.Threading;
using System.Windows.Forms;
using mRemoteNG.UI.Controls;
using NUnit.Framework;

namespace mRemoteNGTests.UI.Controls;

[Apartment(ApartmentState.STA)]
public class MrngIpTextBoxTests
{
    [Test]
    public void VisibleOctetInputIsReadByThePortScanFields()
    {
        using var ip = new MrngIpTextBox();
        var visibleOctets = ip.Controls.OfType<Panel>().Single()
            .Controls.OfType<MrngTextBox>().OrderBy(octet => octet.Left).ToArray();

        Assert.That(visibleOctets, Has.Length.EqualTo(4));
        visibleOctets[0].Text = "127";
        visibleOctets[1].Text = "0";
        visibleOctets[2].Text = "0";
        visibleOctets[3].Text = "1";

        Assert.That(ip.Text, Is.EqualTo("127.0.0.1"));
        Assert.That(ip.Octet1, Is.SameAs(visibleOctets[0]));
        Assert.That(ip.Octet2, Is.SameAs(visibleOctets[1]));
        Assert.That(ip.Octet3, Is.SameAs(visibleOctets[2]));
        Assert.That(ip.Octet4, Is.SameAs(visibleOctets[3]));
    }

    [Test]
    public void SettingTextUpdatesTheVisibleOctets()
    {
        using var ip = new MrngIpTextBox();
        var visibleOctets = ip.Controls.OfType<Panel>().Single()
            .Controls.OfType<MrngTextBox>().OrderBy(octet => octet.Left).ToArray();

        ip.Text = "192.0.2.1";

        Assert.That(visibleOctets.Select(octet => octet.Text),
            Is.EqualTo(new[] { "192", "0", "2", "1" }));
    }
}
