using System;
using mRemoteNG.Connection;
using NUnit.Framework;

namespace mRemoteNGTests.Connection;

public class PendingConnectionSaveBarrierTests
{
    [Test]
    public void ExitPreparationRefusesInFlightSaveUntilItCompletes()
    {
        var barrier = new PendingConnectionSaveBarrier();
        Assert.That(barrier.TryStartSave(), Is.True);

        Assert.That(barrier.EnterExitPreparation(TimeSpan.Zero, batchingSaves: false), Is.False);

        barrier.CompleteSave();
        Assert.That(barrier.EnterExitPreparation(TimeSpan.Zero, batchingSaves: false), Is.True);
        Assert.That(barrier.CancelExitPreparation(), Is.False);
    }

    [Test]
    public void SaveRequestedDuringExitPreparationIsDeferred()
    {
        var barrier = new PendingConnectionSaveBarrier();
        Assert.That(barrier.EnterExitPreparation(TimeSpan.Zero, batchingSaves: false), Is.True);

        Assert.That(barrier.TryStartSave(), Is.False);
        Assert.That(barrier.CancelExitPreparation(), Is.True);

        Assert.That(barrier.TryStartSave(), Is.True);
        barrier.CompleteSave();
    }

    [Test]
    public void CanceledExitReplaysMultipleDeferredRequestsExactlyOnce()
    {
        var barrier = new PendingConnectionSaveBarrier();
        Assert.That(barrier.EnterExitPreparation(TimeSpan.Zero, batchingSaves: false), Is.True);
        Assert.That(barrier.TryStartSave(), Is.False);
        Assert.That(barrier.TryStartSave(), Is.False);

        Assert.That(barrier.CancelExitPreparation(), Is.True);
        Assert.That(barrier.CancelExitPreparation(), Is.False);

        Assert.That(barrier.TryStartSave(), Is.True);
        barrier.CompleteSave();
        Assert.That(barrier.EnterExitPreparation(TimeSpan.Zero, batchingSaves: false), Is.True);
        Assert.That(barrier.CancelExitPreparation(), Is.False);
    }

    [Test]
    public void BatchedSavesBlockExitPreparation()
    {
        var barrier = new PendingConnectionSaveBarrier();

        Assert.That(barrier.EnterExitPreparation(TimeSpan.Zero, batchingSaves: true), Is.False);
        Assert.That(barrier.TryStartSave(), Is.False);
        Assert.That(barrier.CancelExitPreparation(), Is.True);
        Assert.That(barrier.TryStartSave(), Is.True);
        barrier.CompleteSave();
    }
}
