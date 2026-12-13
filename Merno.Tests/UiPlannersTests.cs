// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;
using Merno.UI;
using Xunit;

namespace Merno.Tests;

public class UiPlannersTests
{
    [Fact]
    public void HomeFormatterShortensDriverAndBoard()
    {
        Assert.Equal("драйвер 566.36 от 03.12.2024", HomeFormatter.ShortDriver("NVIDIA GeForce RTX 4060: 566.36 (в Windows: 32.0.15.6636) от 03.12.2024"));
        Assert.Null(HomeFormatter.ShortDriver(""));
        Assert.Equal("MSI PRO B550M-P", HomeFormatter.ShortBoard("Micro-Star International Co., Ltd. PRO B550M-P (MS-7D22)"));
        Assert.Equal("ASUS PRIME B650", HomeFormatter.ShortBoard("ASUSTeK COMPUTER INC. PRIME B650"));
    }

    [Fact]
    public void HomeFormatterComputesStateAndPlanSummary()
    {
        Assert.Equal(("Есть проблемы: 2", "Bad"), HomeFormatter.ComputeHomeState(2, 2, 1, true));
        Assert.Equal(("Есть совет", "Warn"), HomeFormatter.ComputeHomeState(1, 0, 1, true));
        Assert.Equal(("Всё в порядке", "Ok"), HomeFormatter.ComputeHomeState(0, 0, 0, true));
        Assert.Equal(("Компьютер ещё не проверен", "Text"), HomeFormatter.ComputeHomeState(0, 0, 0, false));

        var (header, estimate) = HomeFormatter.BuildPlanSummary(3, 2, doClean: true, homeJunk: 2L << 30, doRestorePoint: true);
        Assert.Contains("3 настройки", header);
        Assert.Contains("очистка (2)", header);
        Assert.Contains("сначала точка восстановления", estimate);
    }

    [Fact]
    public void HomeFormatterFormatsRecentActionDates()
    {
        var today = new DateTime(2026, 12, 13);
        var names = new Dictionary<string, string> { ["gamemode"] = "Игровой режим" };
        var data = new BackupData { Date = new DateTime(2026, 12, 13, 14, 30, 0), Tweaks = new() { "gamemode" } };

        var (what, when) = HomeFormatter.FormatRecentAction(data, names, today);
        Assert.Equal("Игровой режим", what);
        Assert.Equal("Сегодня 14:30", when);
    }

    [Fact]
    public void TweaksPlannerRoundTripsPresetAndRestorePointRule()
    {
        string json = TweaksPlanner.SerializePreset(new[] { "gamemode", "power_high", "gamemode" }, "1.0.1");
        var parsed = TweaksPlanner.ParsePreset(json);
        Assert.Equal(new[] { "gamemode", "power_high" }, parsed);

        Assert.False(TweaksPlanner.NeedsRestorePoint(new[] { new Tweak { Id = "a", Risk = 0, CanRevert = true } }));
        Assert.True(TweaksPlanner.NeedsRestorePoint(new[] { new Tweak { Id = "b", Risk = 1, CanRevert = true } }));
        Assert.True(TweaksPlanner.NeedsRestorePoint(new[] { new Tweak { Id = "c", Risk = 0, CanRevert = false } }));

        var job = TweaksPlanner.BuildElevatedJob(
            new[] { new Tweak { Id = "gamemode" } },
            new[] { new Tweak { Id = "power_high" } },
            restorePoint: true,
            report: false);
        Assert.Equal(new[] { "gamemode" }, job.Apply);
        Assert.Equal(new[] { "power_high" }, job.Revert);
        Assert.True(job.RestorePoint);
        Assert.False(job.Report);
    }
}
