// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public sealed class ApplyAndSearchUiTests
{
    [Theory]
    [InlineData("BtnApply")]
    [InlineData("BtnTweakDockApply")]
    [InlineData("BtnMenuApply")]
    [InlineData("BtnMenuDockApply")]
    public void ApplyNeedsSelectionAndIdleWindow(string name)
    {
        Assert.True(MainWindow.ActionEnabled(name, available: true, busy: false));
        Assert.False(MainWindow.ActionEnabled(name, available: true, busy: true));
        Assert.False(MainWindow.ActionEnabled(name, available: false, busy: true));
        Assert.False(MainWindow.ActionEnabled(name, available: false, busy: false));
    }

    [Theory]
    [InlineData("BtnAppSearch")]
    [InlineData("BtnUnDockRemove")]
    [InlineData("BtnStartApply")]
    public void BusyWindowKeepsAvailableSearchAndQueueActionsEnabled(string name)
    {
        Assert.True(MainWindow.ActionEnabled(name, available: true, busy: true));
        Assert.False(MainWindow.ActionEnabled(name, available: false, busy: true));
    }

    [Theory]
    [InlineData("")]
    [InlineData("V")]
    public void ShortenedQueryClearsRowsAndInvalidatesLateResult(string query)
    {
        var coordinator = new AppSearchCoordinator();
        using var previous = new CancellationTokenSource();
        var run = coordinator.TryBegin("VLC", previous);
        var rows = new List<string> { "VLC" };
        Assert.True(MainWindow.ResetShortAppSearch(query, coordinator, rows.Clear));
        Assert.Empty(rows);
        Assert.True(previous.IsCancellationRequested);
        Assert.False(coordinator.IsCurrent(run.Generation));
        Assert.Null(coordinator.ActiveQuery);

        using var current = new CancellationTokenSource();
        var retry = coordinator.TryBegin("VL", current);
        rows.Add("VLC");
        Assert.False(MainWindow.ResetShortAppSearch("VL", coordinator, rows.Clear));
        Assert.Single(rows);
        Assert.True(coordinator.IsCurrent(retry.Generation));
        Assert.False(current.IsCancellationRequested);
    }
}
