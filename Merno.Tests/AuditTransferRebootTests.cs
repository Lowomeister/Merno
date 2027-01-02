// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Regression tests verifying that Transfer import recommends a reboot ONLY when at least one
/// actually applied tweak requires a reboot (never because of skipped, failed, or unstarted tweaks).
/// </summary>
public class AuditTransferRebootTests
{
    private static Tweak MakeTweak(string id, bool reboot) =>
        new()
        {
            Id = id,
            Name = $"Tweak {id}",
            Reboot = reboot
        };

    [Fact]
    public void Transfer_AppliedAWithoutReboot_AndSkippedBWithReboot_DoesNotRecommendReboot()
    {
        var tweakA = MakeTweak("a", reboot: false);
        var tweakB = MakeTweak("b", reboot: true);
        var tweaks = new[] { tweakA, tweakB };

        var appliedIds = new List<string>();
        var states = new Dictionary<int, (QState State, string? Note)>();
        int step = 0;

        var result = MainWindow.ApplyTransferTweaks(
            tweaks,
            isApplied: t => t.Id == "b", // B is already applied -> skipped
            apply: t => appliedIds.Add(t.Id),
            beginStep: () => (true, step++),
            setState: (idx, st, note) => states[idx] = (st, note));

        Assert.Equal(new[] { "a" }, appliedIds);
        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(1, result.SkippedCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(2, result.ProcessedCount);
        Assert.False(result.RebootRequired);
        Assert.Equal(QState.Done, states[0].State);
        Assert.Equal(QState.Skipped, states[1].State);

        string msg = MainWindow.BuildTransferSummaryMessage(
            stopped: false,
            processed: result.ProcessedCount,
            totalSteps: tweaks.Length,
            tweaksApplied: result.AppliedCount,
            tweaksPlanned: tweaks.Length,
            noWinget: false,
            appsInstalled: 0,
            appsFailed: Array.Empty<string>(),
            menuHidden: 0,
            menuFailed: 0,
            rebootRequired: result.RebootRequired);

        Assert.DoesNotContain("перезагрузк", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Transfer_AppliedAWithoutReboot_AndFailedBWithReboot_DoesNotRecommendReboot()
    {
        var tweakA = MakeTweak("a", reboot: false);
        var tweakB = MakeTweak("b", reboot: true);
        var tweaks = new[] { tweakA, tweakB };

        int step = 0;
        var errors = new List<string>();

        var result = MainWindow.ApplyTransferTweaks(
            tweaks,
            isApplied: _ => false,
            apply: t =>
            {
                if (t.Id == "b") throw new InvalidOperationException("Access denied");
            },
            beginStep: () => (true, step++),
            setState: (_, _, _) => { },
            onError: (t, _) => errors.Add(t.Id));

        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(new[] { "b" }, errors);
        Assert.False(result.RebootRequired);

        string msg = MainWindow.BuildTransferSummaryMessage(
            stopped: false,
            processed: result.ProcessedCount,
            totalSteps: tweaks.Length,
            tweaksApplied: result.AppliedCount,
            tweaksPlanned: tweaks.Length,
            noWinget: false,
            appsInstalled: 0,
            appsFailed: Array.Empty<string>(),
            menuHidden: 0,
            menuFailed: 0,
            rebootRequired: result.RebootRequired);

        Assert.DoesNotContain("перезагрузк", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Transfer_AppliedAWithoutReboot_AndStoppedBeforeBWithReboot_DoesNotRecommendReboot()
    {
        var tweakA = MakeTweak("a", reboot: false);
        var tweakB = MakeTweak("b", reboot: true);
        var tweaks = new[] { tweakA, tweakB };

        int step = 0;
        var appliedIds = new List<string>();

        var result = MainWindow.ApplyTransferTweaks(
            tweaks,
            isApplied: _ => false,
            apply: t => appliedIds.Add(t.Id),
            beginStep: () => step == 0 ? (true, step++) : (false, -1), // stop before B
            setState: (_, _, _) => { });

        Assert.Equal(new[] { "a" }, appliedIds);
        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(1, result.ProcessedCount);
        Assert.False(result.RebootRequired);

        string msg = MainWindow.BuildTransferSummaryMessage(
            stopped: true,
            processed: result.ProcessedCount,
            totalSteps: tweaks.Length,
            tweaksApplied: result.AppliedCount,
            tweaksPlanned: tweaks.Length,
            noWinget: false,
            appsInstalled: 0,
            appsFailed: Array.Empty<string>(),
            menuHidden: 0,
            menuFailed: 0,
            rebootRequired: result.RebootRequired);

        Assert.DoesNotContain("перезагрузк", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Transfer_ActuallyAppliedTweakWithReboot_RecommendsReboot()
    {
        var tweakA = MakeTweak("a", reboot: false);
        var tweakB = MakeTweak("b", reboot: true);
        var tweaks = new[] { tweakA, tweakB };

        int step = 0;
        var result = MainWindow.ApplyTransferTweaks(
            tweaks,
            isApplied: t => t.Id == "a", // A skipped, B actually applied
            apply: _ => { },
            beginStep: () => (true, step++),
            setState: (_, _, _) => { });

        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(1, result.SkippedCount);
        Assert.True(result.RebootRequired);

        string msg = MainWindow.BuildTransferSummaryMessage(
            stopped: false,
            processed: result.ProcessedCount,
            totalSteps: tweaks.Length,
            tweaksApplied: result.AppliedCount,
            tweaksPlanned: tweaks.Length,
            noWinget: false,
            appsInstalled: 0,
            appsFailed: Array.Empty<string>(),
            menuHidden: 0,
            menuFailed: 0,
            rebootRequired: result.RebootRequired);

        Assert.Contains("Может потребоваться перезагрузка компьютера.", msg);
    }

    [Fact]
    public void Transfer_AllRebootTweaksSkipped_DoesNotRecommendReboot()
    {
        var tweaks = new[] { MakeTweak("a", reboot: true), MakeTweak("b", reboot: true) };
        int step = 0;

        var result = MainWindow.ApplyTransferTweaks(
            tweaks,
            isApplied: _ => true,
            apply: _ => throw new InvalidOperationException("Must not apply skipped tweaks"),
            beginStep: () => (true, step++),
            setState: (_, _, _) => { });

        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(2, result.SkippedCount);
        Assert.False(result.RebootRequired);
    }
}
