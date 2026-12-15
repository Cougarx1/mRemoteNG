using mRemoteNG.App;
using System;
using System.Runtime.Versioning;
using System.Timers;

// ReSharper disable ArrangeAccessorOwnerBody

namespace mRemoteNG.Config.Connections.Multiuser
{
    [SupportedOSPlatform("windows")]
    public class RemoteConnectionsSyncronizer : IConnectionsUpdateChecker
    {
        private volatile bool _stoppedAfterFailure;
        private volatile bool _disposed;
        private volatile bool _enabled;
        private readonly System.Timers.Timer _updateTimer;
        private readonly IConnectionsUpdateChecker _updateChecker;

        public double TimerIntervalInMilliseconds
        {
            get { return _updateTimer.Interval; }
        }

        public RemoteConnectionsSyncronizer(IConnectionsUpdateChecker updateChecker)
        {
            _updateChecker = updateChecker;
            _updateTimer = new System.Timers.Timer(3000) { AutoReset = false };
            SetEventListeners();
        }

        private void SetEventListeners()
        {
            _updateChecker.UpdateCheckStarted += OnUpdateCheckStarted;
            _updateChecker.UpdateCheckFinished += OnUpdateCheckFinished;
            _updateChecker.ConnectionsUpdateAvailable += (sender, args) => ConnectionsUpdateAvailable?.Invoke(sender, args);
            _updateTimer.Elapsed += (sender, args) => _updateChecker.IsUpdateAvailableAsync();
            ConnectionsUpdateAvailable += Load;
        }

        private void Load(object sender, ConnectionsUpdateAvailableEventArgs args)
        {
            if (_disposed || !_enabled || _stoppedAfterFailure) return;
            var service = Runtime.ConnectionsService;
            args.Handled = service.ReloadSqlIfClean(() => !_disposed && _enabled && !_stoppedAfterFailure &&
                service.UsingDatabase && ReferenceEquals(service.RemoteConnectionsSyncronizer, this));
        }

        public void Enable()
        {
            _enabled = true;
            if (!_stoppedAfterFailure && !_disposed) _updateTimer.Start();
        }

        internal void SuspendAfterAuthenticationFailure()
        {
            _stoppedAfterFailure = true;
            Disable();
        }

        public void Disable()
        {
            _enabled = false;
            _updateTimer.Stop();
        }

        public bool IsUpdateAvailable()
        {
            return _updateChecker.IsUpdateAvailable();
        }

        public void IsUpdateAvailableAsync()
        {
            _updateChecker.IsUpdateAvailableAsync();
        }


        private void OnUpdateCheckStarted(object? sender, EventArgs eventArgs)
        {
            _updateTimer.Stop();
            UpdateCheckStarted?.Invoke(sender, eventArgs);
        }

        private void OnUpdateCheckFinished(object sender, ConnectionsUpdateCheckFinishedEventArgs eventArgs)
        {
            if (_disposed) return;
            if (eventArgs.StopPolling)
            {
                _stoppedAfterFailure = true;
                Runtime.ConnectionsService.PauseDatabaseWrites();
            }
            if (_enabled && !_stoppedAfterFailure && !_disposed) _updateTimer.Start();
            UpdateCheckFinished?.Invoke(sender, eventArgs);
        }

        public event EventHandler UpdateCheckStarted;
        public event UpdateCheckFinishedEventHandler UpdateCheckFinished;
        public event ConnectionsUpdateAvailableEventHandler ConnectionsUpdateAvailable;


        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool itIsSafeToAlsoFreeManagedObjects)
        {
            if (!itIsSafeToAlsoFreeManagedObjects) return;
            _disposed = true;
            _enabled = false;
            _updateTimer.Dispose();
            _updateChecker.Dispose();
        }
    }
}
