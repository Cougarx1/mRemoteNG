using System;

namespace mRemoteNG.Config.Connections.Multiuser
{
    public delegate void UpdateCheckFinishedEventHandler(object sender, ConnectionsUpdateCheckFinishedEventArgs args);

    public class ConnectionsUpdateCheckFinishedEventArgs : EventArgs
    {
        public bool StopPolling { get; set; }
        public bool UpdateAvailable { get; set; }
    }
}