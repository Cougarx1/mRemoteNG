using mRemoteNG.Connection;
using NUnit.Framework;

namespace mRemoteNGTests.Connection;

public class ConnectionRuntimeStatePersistenceTests
{
    [Test]
    public void DisconnectDuringWriteRequiresPostCloseStateCorrection()
    {
        bool mayHavePersistedConnected = ConnectionsService.CouldHavePersistedConnected(
            forceDisconnected: false,
            openAtStart: true,
            openAtEnd: false,
            runtimeStateAtStart: 4,
            runtimeStateAtEnd: 4);

        Assert.That(mayHavePersistedConnected, Is.True);
    }

    [Test]
    public void TransientConnectAndDisconnectDuringWriteRequiresCorrection()
    {
        var tracker = new ConnectionSaveTracker();
        long runtimeStateAtStart = tracker.RuntimeStateGeneration;
        tracker.NoteRuntimeStateChanged();
        tracker.NoteRuntimeStateChanged();

        bool mayHavePersistedConnected = ConnectionsService.CouldHavePersistedConnected(
            forceDisconnected: false,
            openAtStart: false,
            openAtEnd: false,
            runtimeStateAtStart: runtimeStateAtStart,
            runtimeStateAtEnd: tracker.RuntimeStateGeneration);

        Assert.Multiple(() =>
        {
            Assert.That(tracker.RuntimeStateGeneration, Is.EqualTo(2));
            Assert.That(mayHavePersistedConnected, Is.True);
        });
    }

    [Test]
    public void ForceDisconnectedSaveCannotPersistConnectedState()
    {
        bool mayHavePersistedConnected = ConnectionsService.CouldHavePersistedConnected(
            forceDisconnected: true,
            openAtStart: true,
            openAtEnd: true,
            runtimeStateAtStart: 2,
            runtimeStateAtEnd: 3);

        Assert.That(mayHavePersistedConnected, Is.False);
    }

    [Test]
    public void StableTreeWithoutOpenSessionsNeedsNoCorrection()
    {
        bool mayHavePersistedConnected = ConnectionsService.CouldHavePersistedConnected(
            forceDisconnected: false,
            openAtStart: false,
            openAtEnd: false,
            runtimeStateAtStart: 2,
            runtimeStateAtEnd: 2);

        Assert.That(mayHavePersistedConnected, Is.False);
    }

    [Test]
    public void SessionOpenedByEndOfWriteRequiresCorrection()
    {
        bool mayHavePersistedConnected = ConnectionsService.CouldHavePersistedConnected(
            forceDisconnected: false,
            openAtStart: false,
            openAtEnd: true,
            runtimeStateAtStart: 2,
            runtimeStateAtEnd: 2);

        Assert.That(mayHavePersistedConnected, Is.True);
    }

    [Test]
    public void RuntimeActivityDoesNotMarkConnectionConfigurationDirty()
    {
        var tracker = new ConnectionSaveTracker();

        tracker.NoteRuntimeStateChanged();
        tracker.NoteRuntimeStateChanged();

        Assert.Multiple(() =>
        {
            Assert.That(tracker.RuntimeStateGeneration, Is.EqualTo(2));
            Assert.That(tracker.MutationGeneration, Is.Zero);
            Assert.That(tracker.HasUnsavedDurableChanges, Is.False);
            Assert.That(tracker.HasUnsavedChanges, Is.False);
        });
    }
}
