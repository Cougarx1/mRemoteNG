using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using mRemoteNG.Connection;
using mRemoteNG.Connection.Protocol;
using mRemoteNG.Connection.Protocol.RDP;
using mRemoteNG.UI.Tabs;
using NSubstitute;
using NUnit.Framework;

namespace mRemoteNGTests.Connection.Protocol
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class RdpProtocol8ResizeTests
    {
        private TestableRdpProtocol8 _rdpProtocol;
        private ConnectionInfo _connectionInfo;
        private InterfaceControl _interfaceControl;
        private Form _testForm;

        [SetUp]
        public void Setup()
        {
            // Create a test form to simulate the main window
            _testForm = new Form
            {
                WindowState = FormWindowState.Normal,
                Size = new Size(1024, 768)
            };

            // Create connection info with automatic resize enabled
            _connectionInfo = new ConnectionInfo
            {
                Protocol = ProtocolType.RDP,
                Hostname = "test-host",
                Resolution = RDPResolutions.FitToWindow,
                AutomaticResize = true,
                RdpVersion = RdpVersion.Rdc8
            };

            // Create a mock protocol base for InterfaceControl
            var mockProtocol = Substitute.For<ProtocolBase>();

            // Create interface control
            _interfaceControl = new InterfaceControl(_testForm, mockProtocol, _connectionInfo)
            {
                Size = new Size(800, 600)
            };

            // Create testable RDP protocol instance
            _rdpProtocol = new TestableRdpProtocol8(_testForm, _interfaceControl);
        }

        [TearDown]
        public void Teardown()
        {
            _rdpProtocol?.Dispose();
            _interfaceControl?.Dispose();
            _testForm?.Dispose();
        }

        [Test]
        public void Resize_WhenMinimized_DoesNotCallDoResizeClient()
        {
            // Arrange
            _testForm.WindowState = FormWindowState.Minimized;
            _rdpProtocol.ResetResizeCounts();

            // Act
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            // Assert
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(0),
                "DoResizeClient should not be called when window is minimized");
            Assert.That(_rdpProtocol.DoResizeControlCallCount, Is.EqualTo(0),
                "DoResizeControl should not be called when window is minimized");
        }

        [Test]
        public void Resize_WhenNormalState_CallsDoResizeControl()
        {
            // Arrange
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.ResetResizeCounts();

            // Act
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            // Assert
            Assert.That(_rdpProtocol.DoResizeControlCallCount, Is.GreaterThanOrEqualTo(1),
                "DoResizeControl should be called to update control size during resize");
        }

        [Test]
        public void Resize_WhenWindowStateChanges_CallsDoResizeClient()
        {
            // Arrange - Start in Normal state
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);
            _rdpProtocol.ResetResizeCounts();

            // Act - Change to Maximized
            _testForm.WindowState = FormWindowState.Maximized;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            // Assert
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(1),
                "DoResizeClient should be called when window state changes");
        }

        [Test]
        public void Resize_WhenWindowStateUnchangedInNormalState_DoesNotCallDoResizeClient()
        {
            // Arrange - Set initial state
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);
            _rdpProtocol.ResetResizeCounts();

            // Act - Simulate manual resize (state stays Normal)
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            // Assert
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(0),
                "DoResizeClient should not be called during manual drag resize (deferred to ResizeEnd)");
            Assert.That(_rdpProtocol.DoResizeControlCallCount, Is.GreaterThanOrEqualTo(1),
                "DoResizeControl should still be called to update UI");
        }

        [Test]
        public void ResizeEnd_WhenMinimized_DoesNotCallDoResizeClient()
        {
            // Arrange
            _testForm.WindowState = FormWindowState.Minimized;
            _rdpProtocol.ResetResizeCounts();

            // Act
            _rdpProtocol.SimulateResizeEnd(null, EventArgs.Empty);

            // Assert
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(0),
                "DoResizeClient should not be called when window is minimized");
        }

        [Test]
        public void ResizeEnd_WhenNormalState_CallsDoResizeControlAndSchedulesDebounce()
        {
            // Arrange
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.ResetResizeCounts();

            // Act
            _rdpProtocol.SimulateResizeEnd(null, EventArgs.Empty);

            // Assert
            Assert.That(_rdpProtocol.DoResizeControlCallCount, Is.EqualTo(1),
                "DoResizeControl should be called immediately in ResizeEnd");
            Assert.That(_rdpProtocol.DebounceScheduledCount, Is.EqualTo(1),
                "Debounce should be scheduled in ResizeEnd (DoResizeClient will be called after delay)");
        }

        [Test]
        public void ResizeEnd_WithDebounce_CallsDoResizeClientAfterDelay()
        {
            // Arrange
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.ResetResizeCounts();

            // Act
            _rdpProtocol.SimulateResizeEnd(null, EventArgs.Empty);

            // Simulate the debounce timer firing
            _rdpProtocol.SimulateDebounceTimerElapsed();

            // Assert
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(1),
                "DoResizeClient should be called after debounce timer elapses");
        }

        [Test]
        public void ResizeEnd_UpdatesLastWindowState()
        {
            // Arrange
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.SetLastWindowState(FormWindowState.Minimized);

            // Act
            _rdpProtocol.SimulateResizeEnd(null, EventArgs.Empty);

            // Assert
            Assert.That(_rdpProtocol.GetLastWindowState(), Is.EqualTo(FormWindowState.Normal),
                "ResizeEnd should update LastWindowState to current state");
        }

        [Test]
        public void ManualDragResize_Sequence_WorksCorrectly()
        {
            // Arrange - Start with Normal state
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);
            _rdpProtocol.ResetResizeCounts();

            // Act - Simulate drag resize sequence
            // During drag: multiple Resize events (state stays Normal)
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            // After drag completes: ResizeEnd event
            _rdpProtocol.SimulateResizeEnd(null, EventArgs.Empty);

            // Simulate debounce timer firing
            _rdpProtocol.SimulateDebounceTimerElapsed();

            // Assert
            Assert.That(_rdpProtocol.DoResizeControlCallCount, Is.GreaterThanOrEqualTo(4),
                "DoResizeControl should be called during each Resize event and ResizeEnd");
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(1),
                "DoResizeClient should only be called once after debounce, not during drag");
        }

        [Test]
        public void DebounceTimer_MultipleResizeEnds_OnlyLastResizeTakesEffect()
        {
            // Arrange
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.ResetResizeCounts();

            // Act - Simulate rapid ResizeEnd calls (user dragging quickly)
            _rdpProtocol.SimulateResizeEnd(null, EventArgs.Empty);
            _rdpProtocol.SimulateResizeEnd(null, EventArgs.Empty);
            _rdpProtocol.SimulateResizeEnd(null, EventArgs.Empty);

            // Simulate debounce timer firing once
            _rdpProtocol.SimulateDebounceTimerElapsed();

            // Assert
            Assert.That(_rdpProtocol.DebounceScheduledCount, Is.EqualTo(3),
                "Debounce should be scheduled for each ResizeEnd");
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(1),
                "DoResizeClient should only be called once despite multiple ResizeEnd events");
        }

        [Test]
        public void MaximizeRestore_Sequence_WorksCorrectly()
        {
            // Arrange - Start in Normal state
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);
            _rdpProtocol.ResetResizeCounts();

            // Act - Maximize
            _testForm.WindowState = FormWindowState.Maximized;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            var resizeClientCountAfterMaximize = _rdpProtocol.DoResizeClientCallCount;
            _rdpProtocol.ResetResizeCounts();

            // Act - Restore
            _testForm.WindowState = FormWindowState.Normal;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            // Assert
            Assert.That(resizeClientCountAfterMaximize, Is.EqualTo(1),
                "DoResizeClient should be called when maximizing");
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(1),
                "DoResizeClient should be called when restoring");
        }

        [TestCase(FormWindowState.Normal)]
        [TestCase(FormWindowState.Maximized)]
        public void MinimizeRestore_Sequence_WorksCorrectly(FormWindowState restoredState)
        {
            // Arrange - Start in the state to which the window will be restored
            _testForm.WindowState = restoredState;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);
            _rdpProtocol.ResetResizeCounts();

            // Act - Minimize
            _testForm.WindowState = FormWindowState.Minimized;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            var resizeCallsWhileMinimized = _rdpProtocol.DoResizeClientCallCount;
            _rdpProtocol.ResetResizeCounts();

            // Act - Restore from minimize
            _testForm.WindowState = restoredState;
            _rdpProtocol.SimulateResize(null, EventArgs.Empty);

            // Assert
            Assert.That(resizeCallsWhileMinimized, Is.EqualTo(0),
                "DoResizeClient should not be called when minimizing");
            Assert.That(_rdpProtocol.DoResizeClientCallCount, Is.EqualTo(1),
                "DoResizeClient should be called when restoring from minimize");
        }

        // Exercise the production resize state machine and debounce callback without an RDP server.
        private class TestableRdpProtocol8 : RdpProtocol8
        {
            private readonly Form _mainForm;
            private readonly System.Timers.Timer _timer;
            protected override Form ResizeWindow => _mainForm;

            public int DoResizeControlCallCount { get; private set; }
            public int DoResizeClientCallCount { get; private set; }
            public int DebounceScheduledCount { get; private set; }

            public TestableRdpProtocol8(Form mainForm, InterfaceControl interfaceControl)
            {
                _mainForm = mainForm;
                InterfaceControl = interfaceControl;
                Control = new Panel();
                _ = interfaceControl.Handle;
                _timer = (System.Timers.Timer)typeof(RdpProtocol8)
                    .GetField("_resizeDebounceTimer", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(this)!;
                // Fire the callback explicitly to avoid timing-dependent tests.
                _timer.Interval = int.MaxValue;
            }

            public void SimulateResize(object sender, EventArgs e) => Resize(sender, e);
            public void SimulateResizeEnd(object sender, EventArgs e) => ResizeEnd(sender, e);

            protected override void ScheduleDebouncedResize()
            {
                base.ScheduleDebouncedResize();
                _timer.Stop();
                DebounceScheduledCount++;
            }

            public void SimulateDebounceTimerElapsed()
            {
                typeof(RdpProtocol8).GetMethod("ResizeDebounceTimer_Elapsed",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(this, new object[] { null, null });
            }

            protected override bool DoResizeControl()
            {
                DoResizeControlCallCount++;
                return true;
            }

            protected override void DoResizeClient() => DoResizeClientCallCount++;

            public void ResetResizeCounts()
            {
                DoResizeControlCallCount = 0;
                DoResizeClientCallCount = 0;
                DebounceScheduledCount = 0;
            }

            public FormWindowState GetLastWindowState() => LastWindowState;
            public void SetLastWindowState(FormWindowState state) => LastWindowState = state;

            public new void Dispose()
            {
                _timer.Dispose();
                Control.Dispose();
                base.Dispose();
            }
        }
    }
}
