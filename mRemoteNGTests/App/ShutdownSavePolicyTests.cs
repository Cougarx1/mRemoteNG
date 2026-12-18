using System;
using mRemoteNG.App;
using mRemoteNG.Config.Connections;
using NUnit.Framework;

namespace mRemoteNGTests.App;

public class ShutdownSavePolicyTests
{
    private static readonly DateTime LastSaved = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [TestCase(ConnectionsBackupFrequencyEnum.OnExit, false, false, false, true)]
    [TestCase(ConnectionsBackupFrequencyEnum.OnExit, true, false, false, true)]
    [TestCase(ConnectionsBackupFrequencyEnum.OnEdit, false, false, false, false)]
    [TestCase(ConnectionsBackupFrequencyEnum.OnEdit, true, false, false, true)]
    [TestCase(ConnectionsBackupFrequencyEnum.OnEdit, false, true, false, true)]
    [TestCase(ConnectionsBackupFrequencyEnum.OnEdit, false, false, true, true)]
    [TestCase(ConnectionsBackupFrequencyEnum.Never, false, false, false, false)]
    [TestCase(ConnectionsBackupFrequencyEnum.Never, true, true, true, false)]
    [TestCase(ConnectionsBackupFrequencyEnum.Unassigned, true, false, false, false)]
    public void NonPeriodicPolicyPreservesConfiguredSaveIntent(
        ConnectionsBackupFrequencyEnum policy, bool hasUnsavedChanges,
        bool hasLiveConnections, bool hasPersistedConnectedState, bool expected)
    {
        bool actual = Shutdown.ShouldAutomaticallySave(policy, LastSaved.AddHours(1),
            LastSaved, hasUnsavedChanges, hasLiveConnections, hasPersistedConnectedState);

        Assert.That(actual, Is.EqualTo(expected));
    }

    [TestCase(ConnectionsBackupFrequencyEnum.Daily, 23, false)]
    [TestCase(ConnectionsBackupFrequencyEnum.Daily, 24, true)]
    [TestCase(ConnectionsBackupFrequencyEnum.Weekly, 167, false)]
    [TestCase(ConnectionsBackupFrequencyEnum.Weekly, 168, true)]
    public void PeriodicPolicySavesOnlyWhenItsIntervalHasElapsed(
        ConnectionsBackupFrequencyEnum policy, int hoursAfterLastSave, bool expected)
    {
        bool actual = Shutdown.ShouldAutomaticallySave(policy,
            LastSaved.AddHours(hoursAfterLastSave), LastSaved,
            hasUnsavedChanges: true, hasLiveConnections: false,
            hasPersistedConnectedState: false);

        Assert.That(actual, Is.EqualTo(expected));
    }

    [TestCase(false, false, false)]
    [TestCase(true, false, true)]
    [TestCase(false, true, true)]
    [TestCase(true, true, true)]
    public void UnsavedStateRequiresExplicitDecisionEvenWhenPolicySkipsAutomaticSave(
        bool hasUnsavedChanges, bool hasPersistedConnectedState, bool expected)
    {
        Assert.That(Shutdown.RequiresExplicitExitDecision(hasUnsavedChanges,
            hasPersistedConnectedState), Is.EqualTo(expected));
    }

    [TestCase(ConnectionsBackupFrequencyEnum.Never, 1)]
    [TestCase(ConnectionsBackupFrequencyEnum.Daily, 23)]
    [TestCase(ConnectionsBackupFrequencyEnum.Weekly, 167)]
    public void LiveSessionAloneDoesNotRequestSaveOrDiscard(
        ConnectionsBackupFrequencyEnum policy, int hoursAfterLastSave)
    {
        bool save = Shutdown.ShouldAutomaticallySave(policy,
            LastSaved.AddHours(hoursAfterLastSave), LastSaved,
            hasUnsavedChanges: false, hasLiveConnections: true,
            hasPersistedConnectedState: false);
        bool prompt = Shutdown.RequiresExplicitExitDecision(
            hasUnsavedChanges: false, hasPersistedConnectedState: false);

        Assert.Multiple(() =>
        {
            Assert.That(save, Is.False);
            Assert.That(prompt, Is.False);
        });
    }
}
