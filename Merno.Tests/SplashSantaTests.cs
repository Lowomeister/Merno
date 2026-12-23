// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno;
using Xunit;

namespace Merno.Tests;

public class SplashSantaTests
{
    [Fact]
    public void ComputeSantaSleighTiltAngle_StaysWithinTwoDegreesAcrossEntireCycle()
    {
        double min = double.PositiveInfinity;
        double max = double.NegativeInfinity;

        for (int i = 0; i <= 1200; i++)
        {
            double sec = i * 0.01; // 0..12s (> 2 full 5.8s cycles)
            double angle = MainWindow.ComputeSantaSleighTiltAngle(sec);
            Assert.InRange(angle, -2.0, 2.0);
            if (angle < min) min = angle;
            if (angle > max) max = angle;
        }

        // Verify gentle bobbing is actually active (not stuck at 0)
        Assert.True(max > 1.0, $"Expected gentle positive sway > 1°, got {max}");
        Assert.True(min < -1.0, $"Expected gentle negative sway < -1°, got {min}");
    }

    [Fact]
    public void ComputeSantaSleighTiltAngle_HandlesNonFiniteInputSafely()
    {
        Assert.Equal(0.0, MainWindow.ComputeSantaSleighTiltAngle(double.NaN));
        Assert.Equal(0.0, MainWindow.ComputeSantaSleighTiltAngle(double.PositiveInfinity));
        Assert.Equal(0.0, MainWindow.ComputeSantaSleighTiltAngle(double.NegativeInfinity));
    }
}
