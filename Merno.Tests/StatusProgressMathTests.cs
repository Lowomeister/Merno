// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno;

namespace Merno.Tests;

public class StatusProgressMathTests
{
    [Fact]
    public void RemainingByRate_ReturnsNullUntilThereIsEnoughData()
    {
        Assert.Null(StatusProgressMath.RemainingByRate(0, 10, TimeSpan.FromSeconds(5)));
        Assert.Null(StatusProgressMath.RemainingByRate(2, 0, TimeSpan.FromSeconds(5)));
        Assert.Null(StatusProgressMath.RemainingByRate(2, 10, TimeSpan.Zero));
        Assert.Null(StatusProgressMath.RemainingByRate(double.NaN, 10, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void RemainingByRate_UsesElapsedPerCompletedUnit()
    {
        Assert.Equal(TimeSpan.FromSeconds(90), StatusProgressMath.RemainingByRate(1, 4, TimeSpan.FromSeconds(30)));
        Assert.Equal(TimeSpan.FromSeconds(30), StatusProgressMath.RemainingByRate(2, 4, TimeSpan.FromSeconds(30)));
        Assert.Equal(TimeSpan.Zero, StatusProgressMath.RemainingByRate(4, 4, TimeSpan.FromSeconds(30)));
        Assert.Equal(TimeSpan.Zero, StatusProgressMath.RemainingByRate(5, 4, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void CurrentFraction_CannotClaimTheWholeCurrentStepBeforeItFinishes()
    {
        Assert.Equal(0, StatusProgressMath.CurrentFraction(TimeSpan.FromSeconds(5), null));
        Assert.Equal(0, StatusProgressMath.CurrentFraction(TimeSpan.FromSeconds(-1), 10));
        Assert.Equal(0.5, StatusProgressMath.CurrentFraction(TimeSpan.FromSeconds(5), 10), 6);
        Assert.Equal(StatusProgressMath.CurrentStepMaxFraction,
            StatusProgressMath.CurrentFraction(TimeSpan.FromMinutes(10), 10), 6);
    }

    [Fact]
    public void EffectiveStepSeconds_GrowsWhenAStepRunsLongerThanUsual()
    {
        Assert.Null(StatusProgressMath.EffectiveStepSeconds(TimeSpan.FromSeconds(5), null));
        Assert.Equal(10, StatusProgressMath.EffectiveStepSeconds(TimeSpan.FromSeconds(5), 10));
        Assert.Equal(300, StatusProgressMath.EffectiveStepSeconds(TimeSpan.FromSeconds(300), 10));
    }

    [Fact]
    public void BlendAverage_SoftensTheNewSample()
    {
        Assert.Equal(12, StatusProgressMath.BlendAverage(null, 12));
        Assert.Equal(10, StatusProgressMath.BlendAverage(0, 10));
        Assert.Equal(11.4, StatusProgressMath.BlendAverage(10, 14)!.Value, 6);
        Assert.Equal(10, StatusProgressMath.BlendAverage(10, double.NaN)!.Value, 6);
        Assert.Equal(10, StatusProgressMath.BlendAverage(10, -3)!.Value, 6);
    }

    [Fact]
    public void RemainingByAverage_HandlesUnknownAverageAndFinishedWork()
    {
        Assert.Null(StatusProgressMath.RemainingByAverage(3, null));
        Assert.Null(StatusProgressMath.RemainingByAverage(3, 0));
        Assert.Equal(TimeSpan.FromSeconds(35), StatusProgressMath.RemainingByAverage(3.5, 10));
        Assert.Equal(TimeSpan.Zero, StatusProgressMath.RemainingByAverage(0, 10));
        Assert.Equal(TimeSpan.Zero, StatusProgressMath.RemainingByAverage(-1, 10));
    }

    [Theory]
    [InlineData(0, true, "0\u00A0%")]
    [InlineData(33.4, true, "33\u00A0%")]
    [InlineData(99.6, true, "99\u00A0%")]
    [InlineData(100, true, "99\u00A0%")]
    [InlineData(99.6, false, "100\u00A0%")]
    [InlineData(150, false, "100\u00A0%")]
    [InlineData(-10, false, "0\u00A0%")]
    public void FormatPercent_RoundsAndNeverShowsHundredWhileRunning(double percent, bool running, string expected)
    {
        Assert.Equal(expected, StatusProgressMath.FormatPercent(percent, running));
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(7, "0:07")]
    [InlineData(65, "1:05")]
    [InlineData(3729, "1:02:09")]
    public void FormatElapsed_UsesCompactClock(int seconds, string expected)
    {
        Assert.Equal(expected, StatusProgressMath.FormatElapsed(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void FormatElapsed_DoesNotShowNegativeTime()
    {
        Assert.Equal("0:00", StatusProgressMath.FormatElapsed(TimeSpan.FromSeconds(-8)));
    }

    [Theory]
    [InlineData(-1, "")]
    [InlineData(0, "почти готово")]
    [InlineData(5, "почти готово")]
    [InlineData(7, "осталось ~10 с")]
    [InlineData(56, "осталось ~1 мин")]
    [InlineData(80, "осталось ~1 мин 20 с")]
    [InlineData(545, "осталось ~9 мин 5 с")]
    [InlineData(596, "осталось ~10 мин")]
    [InlineData(640, "осталось ~11 мин")]
    [InlineData(3600, "осталось ~1 ч")]
    [InlineData(4500, "осталось ~1 ч 15 мин")]
    [InlineData(86_400, "осталось ~1 день")]
    [InlineData(172_800, "осталось ~2 дн.")]
    public void FormatEta_ProducesStableHumanText(int seconds, string expected)
    {
        TimeSpan? eta = seconds < 0 ? null : TimeSpan.FromSeconds(seconds);
        Assert.Equal(expected, StatusProgressMath.FormatEta(eta));
    }

    [Fact]
    public void FormatEtaOrElapsed_FallsBackToStopwatchWithoutEstimate()
    {
        Assert.Equal("идёт 0:07", StatusProgressMath.FormatEtaOrElapsed(null, TimeSpan.FromSeconds(7)));
        Assert.Equal("идёт 0:00", StatusProgressMath.FormatEtaOrElapsed(TimeSpan.FromSeconds(-2), TimeSpan.Zero));
        Assert.Equal("осталось ~10 с", StatusProgressMath.FormatEtaOrElapsed(TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(30)));
    }
}
