// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

namespace Merno.Tests;

public class AutoScaleTests
{
    [Theory]
    [InlineData(800, 600, 0.8)]
    [InlineData(800, 552, 0.8)]
    [InlineData(1024, 768, 0.9)]
    [InlineData(1024, 720, 0.9)]
    [InlineData(1280, 720, 1.0)]
    [InlineData(1280, 672, 1.0)]
    [InlineData(1366, 768, 1.0)]
    [InlineData(1920, 1080, 1.0)]
    [InlineData(2560, 1440, 1.25)]
    [InlineData(3440, 1440, 1.25)]
    [InlineData(3840, 2160, 1.5)]
    [InlineData(3840, 2112, 1.5)]
    public void AutoScaleFor_ReturnsExpectedScale(double width, double height, double expected)
    {
        Assert.Equal(expected, MainWindow.AutoScaleFor(width, height));
    }
}
