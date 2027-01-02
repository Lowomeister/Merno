// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Audit item 4 tests: consistent status text, log summary, queue row text, and
/// distinct already-up-to-date accounting for Skipped winget upgrade outcomes.
/// </summary>
public sealed class AuditWingetSkippedStatusTests
{
    [Fact]
    public void SingleSkipped_ReportsAlreadyUpToDateEverywhere_AndNeverSaysUpdated()
    {
        var alpha = new Apps.WingetUpdate("Alpha", "Vendor.Alpha", "1.0.0", "2.0.0");
        var stuckMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Vendor.Alpha"] = "1.0.0"
        };
        var liveQueueStates = new List<(int Index, QState State, string? Note)>();
        bool verified = false;

        var result = UpgradeBatchRunner.RunItems(
            new[] { alpha },
            upgradeItem: _ => QState.Skipped,
            isStopRequested: () => false,
            verifyPostUpdates: () =>
            {
                verified = true;
                return new List<Apps.WingetUpdate> { alpha };
            },
            stuckMap: stuckMap,
            onItemState: (i, _, st, note) => liveQueueStates.Add((i, st, note)));

        // No errors, but nothing was actually updated.
        Assert.True(result.IsFullSuccess);
        Assert.True(result.HasNoErrors);
        Assert.False(result.HasActualUpdates);
        Assert.False(result.IsErrorStatus);
        Assert.True(result.VerificationAvailable);
        Assert.False(verified);

        Assert.Empty(result.VerifiedSucceeded);
        Assert.Single(result.AlreadyUpToDate);
        Assert.Equal(1, result.AlreadyUpToDateCount);
        Assert.Equal("Vendor.Alpha", result.AlreadyUpToDate[0].Id);
        Assert.Empty(result.Stuck);
        Assert.Empty(stuckMap);
        Assert.True(result.StuckMapChanged);

        // Status, log, and queue row all agree on "Уже актуально" and never claim "Обновлено".
        Assert.Equal("Уже актуально: Alpha", result.StatusText);
        Assert.DoesNotContain("Обновлено", result.StatusText, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("уже актуально 1 из 1", result.LogSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Alpha", result.LogSummary);
        Assert.DoesNotContain("обновлено", result.LogSummary, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(new[] { (0, QState.Skipped, (string?)UpgradeBatchRunner.AlreadyUpToDateText) }, liveQueueStates);
        var finalRow = UpgradeBatchRunner.GetQueueRowUpdate(result.Items[0], result.InstallerMayBeRunning);
        Assert.Equal((QState.Skipped, UpgradeBatchRunner.AlreadyUpToDateText), finalRow);
    }

    [Fact]
    public void AllSkippedBatch_UsesAlreadyUpToDateCountAndNoUpdatedClaim()
    {
        var alpha = new Apps.WingetUpdate("Alpha", "Vendor.Alpha", "1.0", "2.0");
        var beta = new Apps.WingetUpdate("Beta", "Vendor.Beta", "3.0", "4.0");

        var result = UpgradeBatchRunner.RunItems(
            new[] { alpha, beta },
            upgradeItem: _ => QState.Skipped,
            isStopRequested: () => false,
            verifyPostUpdates: () => throw new InvalidOperationException("verify must not run when all items are Skipped"));

        Assert.True(result.IsFullSuccess);
        Assert.False(result.HasActualUpdates);
        Assert.False(result.IsErrorStatus);
        Assert.Empty(result.VerifiedSucceeded);
        Assert.Equal(new[] { "Vendor.Alpha", "Vendor.Beta" }, result.AlreadyUpToDate.Select(x => x.Id));

        Assert.Contains("Уже актуально (2)", result.StatusText);
        Assert.Contains("Alpha", result.StatusText);
        Assert.Contains("Beta", result.StatusText);
        Assert.DoesNotContain("Обновлено", result.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("обновлены", result.StatusText, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("уже актуально 2 из 2", result.LogSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Alpha", result.LogSummary);
        Assert.Contains("Beta", result.LogSummary);

        Assert.All(result.Items, item =>
        {
            Assert.Equal(UpgradeItemOutcome.Skipped, item.Outcome);
            Assert.Equal((QState.Skipped, "Уже актуально"), UpgradeBatchRunner.GetQueueRowUpdate(item, result.InstallerMayBeRunning));
        });
    }

    [Fact]
    public void MixedDoneAndSkipped_CountsActualUpdatesSeparatelyFromAlreadyUpToDate()
    {
        var alpha = new Apps.WingetUpdate("Alpha", "Vendor.Alpha", "1.0", "2.0");
        var beta = new Apps.WingetUpdate("Beta", "Vendor.Beta", "1.0", "2.0");

        var result = UpgradeBatchRunner.RunItems(
            new[] { alpha, beta },
            upgradeItem: u => u.Id == "Vendor.Alpha" ? QState.Done : QState.Skipped,
            isStopRequested: () => false,
            // Alpha upgraded (gone from post list); Beta stayed skipped.
            verifyPostUpdates: () => new List<Apps.WingetUpdate> { beta });

        Assert.True(result.IsFullSuccess);
        Assert.True(result.HasActualUpdates);
        Assert.False(result.IsErrorStatus);
        Assert.Equal(new[] { "Vendor.Alpha" }, result.VerifiedSucceeded.Select(x => x.Id));
        Assert.Equal(new[] { "Vendor.Beta" }, result.AlreadyUpToDate.Select(x => x.Id));
        Assert.Empty(result.Stuck);

        Assert.Contains("Обновлено: Alpha", result.StatusText);
        Assert.Contains("Уже актуально: Beta", result.StatusText);
        Assert.DoesNotContain("Программы обновлены (2)", result.StatusText);

        Assert.Contains("обновлено 1 из 2", result.LogSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("уже актуально 1: Beta", result.LogSummary, StringComparison.OrdinalIgnoreCase);

        Assert.Equal((QState.Done, (string?)null), UpgradeBatchRunner.GetQueueRowUpdate(result.Items[0], result.InstallerMayBeRunning));
        Assert.Equal((QState.Skipped, "Уже актуально"), UpgradeBatchRunner.GetQueueRowUpdate(result.Items[1], result.InstallerMayBeRunning));
    }

    [Fact]
    public void MixedDoneAndSkipped_WhenVerificationUnavailable_ReportsBothUnverifiedAndAlreadyUpToDate()
    {
        var alpha = new Apps.WingetUpdate("Alpha", "Vendor.Alpha", "1.0", "2.0");
        var beta = new Apps.WingetUpdate("Beta", "Vendor.Beta", "1.0", "2.0");

        var result = UpgradeBatchRunner.RunItems(
            new[] { alpha, beta },
            upgradeItem: u => u.Id == "Vendor.Alpha" ? QState.Done : QState.Skipped,
            isStopRequested: () => false,
            verifyPostUpdates: () => null);

        Assert.False(result.VerificationAvailable);
        Assert.False(result.IsFullSuccess);
        Assert.False(result.HasActualUpdates);
        Assert.False(result.IsErrorStatus);
        Assert.Equal(new[] { "Vendor.Alpha" }, result.UnverifiedSucceeded.Select(x => x.Id));
        Assert.Equal(new[] { "Vendor.Beta" }, result.AlreadyUpToDate.Select(x => x.Id));

        Assert.Contains("проверить", result.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Уже актуально: Beta", result.StatusText);
        Assert.DoesNotContain("Обновлено", result.StatusText, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("без проверки версий: 1", result.LogSummary);
        Assert.Contains("уже актуально 1: Beta", result.LogSummary);
        Assert.Contains("Проверка версий недоступна", result.LogSummary);

        Assert.Equal((QState.Unverified, "не удалось проверить версию"), UpgradeBatchRunner.GetQueueRowUpdate(result.Items[0], result.InstallerMayBeRunning));
        Assert.Equal((QState.Skipped, "Уже актуально"), UpgradeBatchRunner.GetQueueRowUpdate(result.Items[1], result.InstallerMayBeRunning));
    }

    [Fact]
    public void StoppedRunWithSkipped_AlignsStatusLogAndQueueRows()
    {
        var alpha = new Apps.WingetUpdate("Alpha", "Vendor.Alpha", "1.0", "2.0");
        var beta = new Apps.WingetUpdate("Beta", "Vendor.Beta", "1.0", "2.0");
        bool stop = false;

        var result = UpgradeBatchRunner.RunItems(
            new[] { alpha, beta },
            upgradeItem: _ =>
            {
                stop = true;
                return QState.Skipped;
            },
            isStopRequested: () => stop,
            verifyPostUpdates: () => throw new InvalidOperationException("verify must not run when only Skipped ran"));

        Assert.False(result.IsFullSuccess);
        Assert.False(result.HasActualUpdates);
        Assert.False(result.IsErrorStatus);
        Assert.Equal(new[] { "Vendor.Alpha" }, result.AlreadyUpToDate.Select(x => x.Id));
        Assert.Equal(new[] { "Vendor.Beta" }, result.NotStarted.Select(x => x.Id));
        Assert.Empty(result.Stuck);

        Assert.Contains("Остановлено", result.StatusText);
        Assert.Contains("уже актуально 1 из 2", result.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Alpha", result.StatusText);
        Assert.Contains("Beta", result.StatusText);
        Assert.DoesNotContain("Обновлено", result.StatusText, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("уже актуально 1 из 2", result.LogSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Alpha", result.LogSummary);
        Assert.Contains("Beta", result.LogSummary);

        Assert.Equal((QState.Skipped, "Уже актуально"), UpgradeBatchRunner.GetQueueRowUpdate(result.Items[0], result.InstallerMayBeRunning));
        Assert.Equal((QState.Cancelled, "остановлено"), UpgradeBatchRunner.GetQueueRowUpdate(result.Items[1], result.InstallerMayBeRunning));

        // Also check Skipped + Cancelled (single-item cancel without unstarted tail).
        var skippedThenCancelled = UpgradeBatchRunner.RunItems(
            new[] { alpha, beta },
            upgradeItem: u => u.Id == "Vendor.Alpha" ? QState.Skipped : QState.Cancelled,
            isStopRequested: () => false,
            verifyPostUpdates: () => new List<Apps.WingetUpdate> { beta });

        Assert.False(skippedThenCancelled.IsFullSuccess);
        Assert.False(skippedThenCancelled.HasActualUpdates);
        Assert.Contains("Уже актуально: Alpha", skippedThenCancelled.StatusText);
        Assert.Contains("отменено: Beta", skippedThenCancelled.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Обновлено", skippedThenCancelled.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("уже актуально 1 из 2", skippedThenCancelled.LogSummary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CollidingAppNamesWithDifferentIds_DisambiguatesSkippedAndUpdatedById()
    {
        var py311 = new Apps.WingetUpdate("Python", "Python.Python.3.11", "3.11.8", "3.11.9");
        var py312 = new Apps.WingetUpdate("Python", "Python.Python.3.12", "3.12.4", "3.12.5");
        var py313 = new Apps.WingetUpdate("Python", "Python.Python.3.13", "3.13.0", "3.13.1");

        var mixed = UpgradeBatchRunner.RunItems(
            new[] { py311, py312, py313 },
            upgradeItem: u => u.Id switch
            {
                "Python.Python.3.11" => QState.Done,
                "Python.Python.3.12" => QState.Skipped,
                _ => QState.Fail
            },
            isStopRequested: () => false,
            verifyPostUpdates: () => new List<Apps.WingetUpdate> { py312, py313 });

        Assert.False(mixed.IsFullSuccess);
        Assert.True(mixed.IsErrorStatus);
        Assert.True(mixed.HasActualUpdates);
        Assert.Equal(new[] { "Python.Python.3.11" }, mixed.VerifiedSucceeded.Select(x => x.Id));
        Assert.Equal(new[] { "Python.Python.3.12" }, mixed.AlreadyUpToDate.Select(x => x.Id));
        Assert.Equal(new[] { "Python.Python.3.13" }, mixed.Failed.Select(x => x.Id));
        Assert.Empty(mixed.Stuck);

        Assert.Contains("Python (Python.Python.3.13)", mixed.StatusText);
        Assert.Contains("Уже актуально: Python (Python.Python.3.12)", mixed.StatusText);
        Assert.Contains("уже актуально 1: Python (Python.Python.3.12)", mixed.LogSummary);
        Assert.Contains("ошибок: Python (Python.Python.3.13)", mixed.LogSummary);

        // Colliding names where both are Skipped -> still disambiguated by ID, never says Updated.
        var bothSkipped = UpgradeBatchRunner.RunItems(
            new[] { py311, py312 },
            upgradeItem: _ => QState.Skipped,
            isStopRequested: () => false,
            verifyPostUpdates: () => throw new InvalidOperationException("verify must not run"));

        Assert.True(bothSkipped.IsFullSuccess);
        Assert.False(bothSkipped.HasActualUpdates);
        Assert.Contains("Уже актуально (2)", bothSkipped.StatusText);
        Assert.Contains("Python (Python.Python.3.11)", bothSkipped.StatusText);
        Assert.Contains("Python (Python.Python.3.12)", bothSkipped.StatusText);
        Assert.DoesNotContain("Обновлено", bothSkipped.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Python (Python.Python.3.11)", bothSkipped.LogSummary);
        Assert.Contains("Python (Python.Python.3.12)", bothSkipped.LogSummary);
    }
}
