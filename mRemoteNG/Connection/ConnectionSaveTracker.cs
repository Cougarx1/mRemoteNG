using System;

namespace mRemoteNG.Connection
{
    /// <summary>
    /// Tracks which tree changes have actually reached the current connection source.
    /// A save acknowledges only the generation captured before it began; edits made
    /// during the write remain dirty. Loading a new source invalidates old receipts.
    /// </summary>
    internal sealed class ConnectionSaveTracker
    {
        private readonly object _gate = new();
        private long _epoch;
        private long _mutationGeneration;
        private long _durableChangeGeneration;
        private long _localChangeGeneration;
        private long _durableSavedGeneration;
        private long _localSavedGeneration;
        private long _runtimeStateGeneration;

        internal readonly record struct Snapshot(long Epoch, long MutationGeneration,
            long DurableChangeGeneration, long LocalChangeGeneration);

        public long MutationGeneration
        {
            get { lock (_gate) return _mutationGeneration; }
        }

        public long DurableSavedGeneration
        {
            get { lock (_gate) return _durableSavedGeneration; }
        }

        public long RuntimeStateGeneration
        {
            get { lock (_gate) return _runtimeStateGeneration; }
        }

        public void NoteRuntimeStateChanged()
        {
            lock (_gate)
                _runtimeStateGeneration = checked(_runtimeStateGeneration + 1);
        }

        public bool HasUnsavedDurableChanges
        {
            get { lock (_gate) return _durableChangeGeneration > _durableSavedGeneration; }
        }

        public bool HasUnsavedChanges
        {
            get
            {
                lock (_gate)
                    return _durableChangeGeneration > _durableSavedGeneration ||
                           _localChangeGeneration > _localSavedGeneration;
            }
        }

        public void NoteMutation(bool localOnly)
        {
            lock (_gate)
            {
                long generation = checked(++_mutationGeneration);
                if (localOnly)
                    _localChangeGeneration = generation;
                else
                    _durableChangeGeneration = generation;
            }
        }

        public Snapshot Capture()
        {
            lock (_gate)
                return new Snapshot(_epoch, _mutationGeneration,
                    _durableChangeGeneration, _localChangeGeneration);
        }

        public void ConfirmSaved(Snapshot snapshot, bool durableSaved, bool localSaved)
        {
            lock (_gate)
            {
                if (snapshot.Epoch != _epoch)
                    return;

                if (durableSaved)
                    _durableSavedGeneration = Math.Max(_durableSavedGeneration,
                        snapshot.DurableChangeGeneration);
                if (localSaved)
                    _localSavedGeneration = Math.Max(_localSavedGeneration,
                        snapshot.LocalChangeGeneration);
            }
        }

        public bool TryResetClean(Snapshot expected)
        {
            lock (_gate)
            {
                if (expected.Epoch != _epoch || expected.MutationGeneration != _mutationGeneration ||
                    _durableChangeGeneration > _durableSavedGeneration || _localChangeGeneration > _localSavedGeneration)
                    return false;
                ResetAfterLoad();
                return true;
            }
        }

        public void ResetAfterLoad()
        {
            lock (_gate)
            {
                _epoch = checked(_epoch + 1);
                _durableChangeGeneration = _mutationGeneration;
                _localChangeGeneration = _mutationGeneration;
                _durableSavedGeneration = _mutationGeneration;
                _localSavedGeneration = _mutationGeneration;
            }
        }
    }
}
