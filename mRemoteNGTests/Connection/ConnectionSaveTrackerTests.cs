using mRemoteNG.Connection;
using NUnit.Framework;

namespace mRemoteNGTests.Connection;

public class ConnectionSaveTrackerTests
{
    [Test]
    public void NewDurableMutationRemainsDirtyAfterEarlierSaveCompletes()
    {
        var tracker = new ConnectionSaveTracker();
        tracker.NoteMutation(localOnly: false);
        var inFlightSave = tracker.Capture();

        tracker.NoteMutation(localOnly: false);
        tracker.ConfirmSaved(inFlightSave, durableSaved: true, localSaved: true);

        Assert.Multiple(() =>
        {
            Assert.That(tracker.MutationGeneration, Is.EqualTo(2));
            Assert.That(tracker.DurableSavedGeneration, Is.EqualTo(1));
            Assert.That(tracker.HasUnsavedDurableChanges, Is.True);
            Assert.That(tracker.HasUnsavedChanges, Is.True);
        });
    }

    [Test]
    public void LocalPropertySaveDoesNotAcknowledgeDurableMutation()
    {
        var tracker = new ConnectionSaveTracker();
        tracker.NoteMutation(localOnly: false);
        tracker.NoteMutation(localOnly: true);
        var save = tracker.Capture();

        tracker.ConfirmSaved(save, durableSaved: false, localSaved: true);

        Assert.Multiple(() =>
        {
            Assert.That(tracker.DurableSavedGeneration, Is.Zero);
            Assert.That(tracker.HasUnsavedDurableChanges, Is.True);
            Assert.That(tracker.HasUnsavedChanges, Is.True);
        });

        tracker.ConfirmSaved(save, durableSaved: true, localSaved: false);
        Assert.That(tracker.HasUnsavedChanges, Is.False);
    }

    [Test]
    public void OlderSaveCompletionCannotMoveSavedGenerationBackward()
    {
        var tracker = new ConnectionSaveTracker();
        tracker.NoteMutation(localOnly: false);
        var olderSave = tracker.Capture();
        tracker.NoteMutation(localOnly: false);
        var newerSave = tracker.Capture();

        tracker.ConfirmSaved(newerSave, durableSaved: true, localSaved: true);
        tracker.ConfirmSaved(olderSave, durableSaved: true, localSaved: true);

        Assert.Multiple(() =>
        {
            Assert.That(tracker.DurableSavedGeneration, Is.EqualTo(2));
            Assert.That(tracker.HasUnsavedDurableChanges, Is.False);
            Assert.That(tracker.HasUnsavedChanges, Is.False);
        });
    }

    [Test]
    public void SaveCompletionFromPreviousLoadedTreeCannotAcknowledgeCurrentTree()
    {
        var tracker = new ConnectionSaveTracker();
        tracker.NoteMutation(localOnly: false);
        var previousTreeSave = tracker.Capture();
        tracker.ResetAfterLoad();
        tracker.NoteMutation(localOnly: false);

        tracker.ConfirmSaved(previousTreeSave, durableSaved: true, localSaved: true);

        Assert.Multiple(() =>
        {
            Assert.That(tracker.MutationGeneration, Is.EqualTo(2));
            Assert.That(tracker.DurableSavedGeneration, Is.EqualTo(1));
            Assert.That(tracker.HasUnsavedDurableChanges, Is.True);
        });

        tracker.ConfirmSaved(tracker.Capture(), durableSaved: true, localSaved: true);
        Assert.That(tracker.HasUnsavedChanges, Is.False);
    }

    [Test]
    public void MutationGenerationStaysMonotonicAcrossLoadAndLocalOnlyChanges()
    {
        var tracker = new ConnectionSaveTracker();
        Assert.That(tracker.MutationGeneration, Is.Zero);
        Assert.That(tracker.HasUnsavedChanges, Is.False);

        tracker.NoteMutation(localOnly: true);
        Assert.Multiple(() =>
        {
            Assert.That(tracker.MutationGeneration, Is.EqualTo(1));
            Assert.That(tracker.HasUnsavedChanges, Is.True);
            Assert.That(tracker.HasUnsavedDurableChanges, Is.False);
        });

        tracker.ResetAfterLoad();
        Assert.Multiple(() =>
        {
            Assert.That(tracker.MutationGeneration, Is.EqualTo(1));
            Assert.That(tracker.DurableSavedGeneration, Is.EqualTo(1));
            Assert.That(tracker.HasUnsavedChanges, Is.False);
        });

        tracker.NoteMutation(localOnly: false);
        Assert.That(tracker.MutationGeneration, Is.EqualTo(2));
        Assert.That(tracker.HasUnsavedDurableChanges, Is.True);
    }
}
