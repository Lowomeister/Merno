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
        var result = AppUpdateBatch.Run([first, second], () => stopped, package =>
        {
            calls.Add(package.Id);
            stopped = true;
            return QState.Done;
        }, () => [second], (_, _, _) => { }, count => Assert.Equal(1, count));
        Assert.Equal(new[] { first.Id }, calls);
        Assert.Equal(new[] { QState.Done, QState.Cancelled }, result.States);
        Assert.Empty(result.Unchanged);
    }

    [Fact]
    public void StopDuringProgressCallback_StartsNoProcess()
    {
        bool stopped = false;
        var result = AppUpdateBatch.Run([Package("A"), Package("B")], () => stopped,
            _ => throw new InvalidOperationException(), () => throw new InvalidOperationException(),
            (_, state, _) => stopped |= state == QState.Now, _ => Assert.Fail());
        Assert.All(result.States, s => Assert.Equal(QState.Cancelled, s));
        Assert.Empty(result.Unchanged);
    }

    [Fact]
    public void SameName_DuplicateId_AndSkippedPackages_DoNotConfuseVerification()
    {
        var packages = new[] { Package("A"), Package("B"), Package("b"), Package("C") };
        var calls = new List<string>();
        var result = AppUpdateBatch.Run(packages, () => false, package =>
        {
            calls.Add(package.Id);
            return package.Id switch { "A" => QState.Fail, "C" => QState.Skipped, _ => QState.Done };
        }, () => [packages[0], packages[2], packages[3]], (_, _, _) => { }, count => Assert.Equal(3, count));
        Assert.Equal(new[] { "A", "B", "C" }, calls);
        Assert.Equal(new[] { QState.Fail, QState.Fail, QState.Skipped, QState.Skipped }, result.States);
        Assert.Equal("B", Assert.Single(result.Unchanged).Id);
    }

    [Fact]
    public void TimedOutInstaller_SkipsFollowingUpdatesWithoutTreatingThemAsStuck()
    {
        var first = Package("A");
        var second = Package("B");
        var result = AppUpdateBatch.Run([first, second], () => false,
            item => item == first ? QState.Unverified : QState.Done,
            () => [first, second], (_, _, _) => { }, n => Assert.Equal(1, n));
        Assert.Equal(new[] { QState.Unverified, QState.Skipped }, result.States);
        Assert.Empty(result.Unchanged);
    }

    [Fact]
    public void FailedVerification_IsNeitherSuccessNorKnownStuck()
    {
        var transitions = new List<QState>();
        var result = AppUpdateBatch.Run([Package("A")], () => false, _ => QState.Done,
            () => null, (_, state, _) => transitions.Add(state), _ => { });
        Assert.Equal(new[] { QState.Now, QState.Verifying, QState.Unverified }, transitions);
        Assert.Empty(result.Unchanged);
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
        var result = AppUpdateBatch.Run([item], () => false, _ => QState.Verifying,
            () => refresh switch { "unavailable" => null, "unchanged" => [item], _ => [] },
            (_, _, _) => { }, n => Assert.Equal(1, n));
        Assert.Equal(refresh switch
        {
            "unavailable" => QState.Unverified, "unchanged" => QState.Fail, _ => QState.Done
        }, Assert.Single(result.States));
        Assert.Equal(refresh == "unchanged", result.Unchanged.Count == 1);
    }
}
