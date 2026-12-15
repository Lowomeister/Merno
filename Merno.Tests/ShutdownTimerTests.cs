// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Xunit;

namespace Merno.Tests;

public class ShutdownTimerTests
{
    [Theory]
    [InlineData("45", 45)]
    [InlineData("45 мин", 45)]
    [InlineData("90м", 90)]
    [InlineData("1:30", 90)]
    [InlineData("0:45", 45)]
    [InlineData("2:00", 120)]
    [InlineData("1.5 ч", 90)]
    [InlineData("1,5ч", 90)]
    [InlineData("2 ч", 120)]
    [InlineData("1 ч 25 мин", 85)]
    [InlineData("24:00", 1440)]
    public void TryParseShutdownDuration_AcceptsValidFormats(string input, int expectedMinutes)
    {
        bool ok = MainWindow.TryParseShutdownDuration(input, out int minutes, out string error);
        Assert.True(ok);
        Assert.Equal(expectedMinutes, minutes);
        Assert.Equal("", error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("-15")]
    [InlineData("1:75")]
    [InlineData("1441")]
    [InlineData("25 ч")]
    [InlineData("abc")]
    public void TryParseShutdownDuration_RejectsInvalidInputs(string input)
    {
        bool ok = MainWindow.TryParseShutdownDuration(input, out int minutes, out string error);
        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void FormatShutdownRemaining_FormatsArbitraryDurations()
    {
        Assert.Equal("< 1 мин", MainWindow.FormatShutdownRemaining(TimeSpan.FromSeconds(25)));
        Assert.Equal("45 мин", MainWindow.FormatShutdownRemaining(TimeSpan.FromMinutes(45)));
        Assert.Equal("1 ч 25 мин", MainWindow.FormatShutdownRemaining(TimeSpan.FromMinutes(85)));
        Assert.Equal("2 ч", MainWindow.FormatShutdownRemaining(TimeSpan.FromMinutes(120)));
    }
}
