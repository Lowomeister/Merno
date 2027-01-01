// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public sealed class AppUpdateBatchTests
{
    private static Apps.WingetUpdate Package(string id) => new("Same name", id, "1.0", "2.0");

    [Fact]
    public void StopDuringInstaller_VerifiesStartedPackageOnly()
    {
        var first = Package("Vendor.One");
        var second = Package("Vendor.Two");
        bool stopped = false;
        var calls = new List<string>();
        var result = UpgradeBatchRunner.RunItems(
            [first, second],
            upgradeItem: package =>
            {
                calls.Add(package.Id);
                stopped = true;
                return QState.Done;
            },
            isStopRequested: () => stopped,
            verifyPostUpdates: () => [second],
            onVerifying: count => Assert.Equal(1, count));
        Assert.Equal(new[] { first.Id }, calls);
        Assert.Equal(UpgradeItemOutcome.VerifiedSucceeded, result.Items[0].Outcome);
        Assert.Equal(UpgradeItemOutcome.NotStarted, result.Items[1].Outcome);
        Assert.Empty(result.Stuck);
    }

    [Fact]
    public void StopDuringProgressCallback_StartsNoProcess()
    {
        bool stopped = false;
        var states = new List<QState>();
        var result = UpgradeBatchRunner.RunItems(
            [Package("A"), Package("B")],
            upgradeItem: _ => throw new InvalidOperationException(),
            isStopRequested: () => stopped,
            verifyPostUpdates: () => throw new InvalidOperationException(),
            onItemStarting: (_, _) => stopped = true,
            onItemState: (_, _, state, _) => states.Add(state),
            onVerifying: _ => Assert.Fail());
        Assert.Empty(result.Started);
        Assert.All(result.Items, item => Assert.Equal(UpgradeItemOutcome.NotStarted, item.Outcome));
        Assert.Equal(new[] { QState.Cancelled, QState.Cancelled }, states);
        Assert.Empty(result.Stuck);
    }

    [Fact]
    public void SameName_DuplicateId_AndSkippedPackages_DoNotConfuseVerification()
    {
        var packages = new[] { Package("A"), Package("B"), Package("b"), Package("C") };
        var calls = new List<string>();
        var result = UpgradeBatchRunner.RunItems(
            packages,
            upgradeItem: package =>
            {
                calls.Add(package.Id);
                return package.Id switch { "A" => QState.Fail, "C" => QState.Skipped, _ => QState.Done };
            },
            isStopRequested: () => false,
            verifyPostUpdates: () => [packages[0], packages[2], packages[3]],
            onVerifying: count => Assert.Equal(3, count));
        Assert.Equal(new[] { "A", "B", "C" }, calls);
        Assert.Equal(
            new[] { UpgradeItemOutcome.Failed, UpgradeItemOutcome.Stuck, UpgradeItemOutcome.Skipped },
            result.Items.Select(x => x.Outcome));
        Assert.Equal("B", Assert.Single(result.Stuck).Id);
    }

    [Fact]
    public void TimedOutInstaller_SkipsFollowingUpdatesWithoutTreatingThemAsStuck()
    {
        var first = Package("A");
        var second = Package("B");
        var states = new List<(int Index, QState State)>();
        var result = UpgradeBatchRunner.RunItems(
            [first, second],
            upgradeItem: item => item == first ? QState.Unverified : QState.Done,
            isStopRequested: () => false,
            verifyPostUpdates: () => throw new InvalidOperationException("must not verify on timeout"),
            onItemState: (i, _, state, _) => states.Add((i, state)));
        Assert.True(result.InstallerMayBeRunning);
        Assert.Equal(new[] { (0, QState.Unverified), (1, QState.Skipped) }, states);
        Assert.Equal(UpgradeItemOutcome.TimedOut, result.Items[0].Outcome);
        Assert.Equal(UpgradeItemOutcome.NotStarted, result.Items[1].Outcome);
        Assert.Empty(result.Stuck);
    }

    [Fact]
    public void TimeoutAfterSuccess_OnlyLastInstallerTimedOutAndDoesNotTriggerMoreWingetCalls()
    {
        var first = Package("Vendor.A");
        var second = Package("Vendor.B");
        var third = Package("Vendor.C");
        bool refreshed = false, stopped = false;
        var states = new Dictionary<int, QState>();
        var result = UpgradeBatchRunner.RunItems([first, second, third], item =>
        {
            if (item == first) return QState.Done;
            stopped = true;
            return QState.Unverified;
        }, () => stopped, () => { refreshed = true; return []; },
            onItemState: (i, _, state, _) => states[i] = state);
        Assert.False(refreshed);
        Assert.Equal(new[] { UpgradeItemOutcome.UnverifiedSucceeded, UpgradeItemOutcome.TimedOut,
            UpgradeItemOutcome.NotStarted }, result.Items.Select(x => x.Outcome));
        Assert.Equal(first, Assert.Single(result.UnverifiedSucceeded));
        Assert.Equal(QState.Skipped, states[2]);
        Assert.Contains("Vendor.B", result.StatusText);
        Assert.Contains("Не проверены версии", result.StatusText);
    }

    [Fact]
    public void FailedVerification_IsNeitherSuccessNorKnownStuck()
    {
        var transitions = new List<QState>();
        var result = UpgradeBatchRunner.RunItems(
            [Package("A")],
            upgradeItem: _ => QState.Done,
            isStopRequested: () => false,
            verifyPostUpdates: () => null,
            onItemStarting: (_, _) => transitions.Add(QState.Now),
            onItemState: (_, _, state, _) => transitions.Add(state));
        Assert.Equal(new[] { QState.Now, QState.Verifying }, transitions);
        Assert.Equal(UpgradeItemOutcome.UnverifiedSucceeded, Assert.Single(result.Items).Outcome);
        Assert.False(result.VerificationAvailable);
        Assert.Empty(result.Stuck);
    }

    [Fact]
    public void DeferredUpdatesRequireConfirmationAndDeduplicateOnlyTheSamePackages()
    {
        var a = Package("A");
        var b = Package("B");
        Assert.NotEqual(AppUpdateBatch.QueueKey([a]), AppUpdateBatch.QueueKey([b]));
        Assert.Equal(AppUpdateBatch.QueueKey([a, b]), AppUpdateBatch.QueueKey([b, a, b]));
        Assert.True(AppUpdateBatch.RequiresConfirmation(1, deferred: true));
        Assert.False(AppUpdateBatch.RequiresConfirmation(1, deferred: false));
        Assert.True(AppUpdateBatch.RequiresConfirmation(2, deferred: false));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("unchanged")]
    [InlineData("unavailable")]
    public void SelfUpdateNeedsIndependentVerification(string refresh)
    {
        var item = Package("Microsoft.AppInstaller");
        var result = UpgradeBatchRunner.RunItems(
            [item],
            upgradeItem: _ => QState.Verifying,
            isStopRequested: () => false,
            verifyPostUpdates: () => refresh switch { "unavailable" => null, "unchanged" => [item], _ => [] },
            onVerifying: n => Assert.Equal(1, n));
        Assert.Equal(refresh switch
        {
            "unavailable" => UpgradeItemOutcome.UnverifiedSucceeded,
            "unchanged" => UpgradeItemOutcome.Stuck,
            _ => UpgradeItemOutcome.VerifiedSucceeded
        }, Assert.Single(result.Items).Outcome);
        Assert.Equal(refresh == "unchanged", result.Stuck.Count == 1);
    }
}
