using System;
using System.Threading;

namespace mRemoteNG.Connection
{
    /// <summary>
    /// Coordinates queued saves with the close preflight. A close can proceed
    /// only after every started save completes. Requests made while preparing
    /// to close are replayed if the close is canceled.
    /// </summary>
    internal sealed class PendingConnectionSaveBarrier
    {
        private readonly object _gate = new();
        private readonly ManualResetEventSlim _idle = new(true);
        private int _pending;
        private bool _preparingExit;
        private bool _deferred;

        public bool TryStartSave()
        {
            lock (_gate)
            {
                if (_preparingExit)
                {
                    _deferred = true;
                    return false;
                }
                _pending++;
                _idle.Reset();
                return true;
            }
        }

        // The accepted close preflight must be able to start its own final save
        // while ordinary async requests remain deferred by the exit barrier.
        public void StartExitSave()
        {
            lock (_gate)
            {
                _pending++;
                _idle.Reset();
            }
        }

        public void CompleteSave()
        {
            lock (_gate)
            {
                if (_pending <= 0)
                    throw new InvalidOperationException("No connection save is pending.");
                if (--_pending == 0)
                    _idle.Set();
            }
        }

        public bool EnterExitPreparation(TimeSpan timeout, bool batchingSaves)
        {
            lock (_gate)
            {
                _preparingExit = true;
                if (batchingSaves)
                    return false;
            }
            return _idle.Wait(timeout);
        }

        /// <returns>Whether a deferred save should be queued again.</returns>
        public bool CancelExitPreparation()
        {
            lock (_gate)
            {
                _preparingExit = false;
                bool replay = _deferred;
                _deferred = false;
                return replay;
            }
        }
    }
}
