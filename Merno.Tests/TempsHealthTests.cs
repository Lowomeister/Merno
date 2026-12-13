// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>Форматирование состояния SSD/HDD (износ, ошибки SMART, наработка) для карточки температур.</summary>
public class TempsHealthTests
{
    [Fact]
    public void NormalSsdFormatsWearAndPowerOnHours()
    {
        Assert.Equal(
            "износ 4 % · наработка 1240 ч",
            Temps.FormatDiskHealth(wear: 4, readErrors: 0, writeErrors: 0, powerOnHours: 1240));

        Assert.Equal(
            "износ 0 % · наработка 10 ч",
            Temps.FormatDiskHealth(wear: 0, readErrors: null, writeErrors: null, powerOnHours: 10));

        Assert.Equal(
            "износ 79 %",
            Temps.FormatDiskHealth(wear: 79, readErrors: null, writeErrors: null, powerOnHours: null));
    }

    [Theory]
    [InlineData(80, null, "износ 80 % (пора проверить диск)")]
    [InlineData(85, 5000, "износ 85 % (пора проверить диск) · наработка 5000 ч")]
    [InlineData(100, 9999, "износ 100 % (пора проверить диск) · наработка 9999 ч")]
    public void WornSsdAddsCheckWarningAtOrAbove80Percent(int wear, int? hours, string expected) =>
        Assert.Equal(expected, Temps.FormatDiskHealth(wear, readErrors: 0, writeErrors: 0, powerOnHours: hours));

    [Fact]
    public void SmartErrorsSumReadAndWriteCounts()
    {
        Assert.Equal(
            "ошибки SMART: 5",
            Temps.FormatDiskHealth(wear: null, readErrors: 3, writeErrors: 2, powerOnHours: null));

        Assert.Equal(
            "износ 12 % · ошибки SMART: 7 · наработка 300 ч",
            Temps.FormatDiskHealth(wear: 12, readErrors: null, writeErrors: 7, powerOnHours: 300));

        Assert.Equal(
            "ошибки SMART: 4",
            Temps.FormatDiskHealth(wear: null, readErrors: 4, writeErrors: null, powerOnHours: 0));
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData(null, 0L, 0L, 0)]
    [InlineData(-1, -5L, 0L, -10)]
    [InlineData(101, 0L, 0L, 0)]
    public void EmptyNullOrInvalidInputsReturnEmptyString(int? wear, long? readErr, long? writeErr, int? hours) =>
        Assert.Equal(string.Empty, Temps.FormatDiskHealth(wear, readErr, writeErr, hours));
}
