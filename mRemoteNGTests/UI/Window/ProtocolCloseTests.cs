using System;
using System.Linq;
using System.Threading;
using mRemoteNG.App;
using mRemoteNG.Messages;
using System.Windows.Forms;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.UI.Tabs;
using mRemoteNG.UI.Window;
using NUnit.Framework;

namespace mRemoteNGTests.UI.Window;

[Apartment(ApartmentState.STA)]
[NonParallelizable]
public class ProtocolCloseTests
{
    private sealed class TestProtocol : ProtocolBase
    {
        public void Attach(Control widget) => Control = widget;
    }

    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public void BackgroundCleanupDoesNotWaitForClosingControls(bool panelOwnsClose, bool accessible)
    {
        using var tab = new ConnectionTab();
        using var protocol = new TestProtocol();
        using var container = new InterfaceControl(tab, protocol, new ConnectionInfo());
        using var widget = new UserControl { Parent = container, IsAccessible = accessible };
        protocol.InterfaceControl = container;
        protocol.Attach(widget);
        tab.Tag = container;
        _ = widget.Handle;
        var uiThread = Environment.CurrentManagedThreadId;
        var disposeThread = 0;
        widget.Disposed += (_, _) => disposeThread = Environment.CurrentManagedThreadId;
        using var called = new ManualResetEventSlim();
        Thread worker = null;
        protocol.Closed += _ => { worker = Thread.CurrentThread; called.Set(); };
        var previous = Runtime.MessageCollector.Messages.ToArray();

        protocol.Close();
        Assert.That(called.Wait(5000), Is.True);
        // Hold the UI thread until the worker returns, as during a slow FormClosing.
        var returned = worker.Join(2000);
        if (panelOwnsClose) tab.Dispose();
        Application.DoEvents();
        Assert.That(worker.Join(5000), Is.True);
        Assert.That(returned, Is.True, "Cleanup waited for a handle the UI may destroy.");
        Assert.That(container.IsDisposed, Is.True);
        Assert.That(widget.IsDisposed, Is.True);
        Assert.That(disposeThread, Is.EqualTo(uiThread));
        Assert.That(Runtime.MessageCollector.Messages.Except(previous)
            .Where(message => message.Class == MessageClass.ErrorMsg).Select(message => message.Text), Is.Empty);
    }

    [Test]
    public void PanelDisposedDuringPendingCloseDoesNotFaultWorker()
    {
        using var panel = new ConnectionWindow(null);
        using var tab = new ConnectionTab();
        using var protocol = new TestProtocol();
        protocol.InterfaceControl = new InterfaceControl(tab, protocol, new ConnectionInfo());
        _ = panel.Handle;

        // Keep the UI thread out of the message pump until the worker returns.
        Exception failure = null;
        var worker = new Thread(() =>
        {
            try { panel.Prot_Event_Closed(protocol); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        worker.Start();
        Assert.That(worker.Join(5000), Is.True, "Protocol cleanup must not wait for a closing panel.");
        panel.Dispose();
        Application.DoEvents();
        Assert.That(failure, Is.Null);
        Assert.That(tab.protocolClose, Is.False);
    }

    [Test]
    public void WorkerClosesLiveTabOnUiThreadAndIgnoresRepeat()
    {
        using var panel = new ConnectionWindow(null);
        using var tab = new ConnectionTab();
        using var protocol = new TestProtocol();
        protocol.InterfaceControl = new InterfaceControl(tab, protocol, new ConnectionInfo());
        _ = panel.Handle;
        _ = tab.Handle;
        var uiThread = Environment.CurrentManagedThreadId;
        int closeThread = 0, closes = 0;
        tab.FormClosing += (_, _) => { closeThread = Environment.CurrentManagedThreadId; closes++; };
        Exception failure = null;
        var worker = new Thread(() =>
        {
            try { panel.Prot_Event_Closed(protocol); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        worker.Start();
        Assert.That(worker.Join(5000), Is.True);
        Assert.That(failure, Is.Null);
        Assert.That(tab.protocolClose, Is.False);
        Application.DoEvents();
        Assert.That(tab.protocolClose, Is.True);
        Assert.That(tab.IsDisposed, Is.True);
        panel.Prot_Event_Closed(protocol);
        Assert.That(closes, Is.EqualTo(1));
        Assert.That(closeThread, Is.EqualTo(uiThread));
    }

    [Test]
    public void UiReconnectClosesPreviousTabSynchronously()
    {
        using var panel = new ConnectionWindow(null);
        using var tab = new ConnectionTab();
        using var protocol = new TestProtocol();
        protocol.InterfaceControl = new InterfaceControl(tab, protocol, new ConnectionInfo());
        _ = panel.Handle;
        _ = tab.Handle;
        panel.Prot_Event_Closed(protocol);
        Assert.That(tab.IsDisposed, Is.True);
    }

    [Test]
    public void MissingInterfaceOrClosedPanelIsHarmless()
    {
        using var panel = new ConnectionWindow(null);
        using var protocol = new TestProtocol();
        _ = panel.Handle;
        panel.Prot_Event_Closed(protocol);
        panel.Dispose();
        panel.Prot_Event_Closed(protocol);
    }
}
