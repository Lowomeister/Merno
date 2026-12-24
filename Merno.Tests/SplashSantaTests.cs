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

    [Fact]
    public void ComputeReindeerGallopPose_KeepsJointsWithinAnatomicalLimitsAndIsPeriodic()
    {
        var start = MainWindow.ComputeReindeerGallopPose(0.0);
        var wrapped = MainWindow.ComputeReindeerGallopPose(1.0);
        Assert.Equal(start.BodyTilt, wrapped.BodyTilt, 6);
        Assert.Equal(start.BodyOffsetY, wrapped.BodyOffsetY, 6);
        Assert.Equal(start.FrontLUpper, wrapped.FrontLUpper, 6);
        Assert.Equal(start.FrontLLower, wrapped.FrontLLower, 6);
        Assert.Equal(start.BackLUpper, wrapped.BackLUpper, 6);
        Assert.Equal(start.BackLLower, wrapped.BackLLower, 6);

        double maxFrontKneeBend = 0;
        double minBackHock = double.PositiveInfinity;
        double maxBackHock = double.NegativeInfinity;

        for (int i = 0; i <= 200; i++)
        {
            var p = MainWindow.ComputeReindeerGallopPose(i / 200.0);
            Assert.InRange(p.BodyTilt, -5.0, 5.0);
            Assert.InRange(p.BodyOffsetY, -1.5, 1.5);

            // Front knees bend backward only (>= 0°)
            Assert.InRange(p.FrontLLower, 0.0, 92.0);
            Assert.InRange(p.FrontRLower, 0.0, 92.0);
            if (p.FrontLLower > maxFrontKneeBend) maxFrontKneeBend = p.FrontLLower;

            // Hind hocks flex forward (< 0°) during swing and extend (> 0°) on push-off
            Assert.InRange(p.BackLLower, -56.0, 22.0);
            Assert.InRange(p.BackRLower, -56.0, 22.0);
            if (p.BackLLower < minBackHock) minBackHock = p.BackLLower;
            if (p.BackLLower > maxBackHock) maxBackHock = p.BackLLower;
        }

        Assert.True(maxFrontKneeBend > 70.0, $"Expected sharp front-knee tuck > 70°, got {maxFrontKneeBend}");
        Assert.True(minBackHock < -35.0, $"Expected forward hind-hock flexion < -35°, got {minBackHock}");
        Assert.True(maxBackHock > 10.0, $"Expected hind push-off extension > 10°, got {maxBackHock}");
    }

    [Fact]
    public void ComputeReindeerGallopPose_ProducesExtendedAndCollectedSuspensions()
    {
        // At extended leap (u = 0.58): leading front leg reaches forward (< -35°), trailing hind pushed back (> 20°)
        var extended = MainWindow.ComputeReindeerGallopPose(0.58);
        Assert.True(extended.FrontLUpper < -35.0, $"FrontL should reach forward at leap, got {extended.FrontLUpper}");
        Assert.True(extended.BackRUpper > 20.0, $"BackR should extend back at leap, got {extended.BackRUpper}");

        // At collected suspension (u = 0.08): front legs swept back (> 25°), hind legs gathered forward (< -25°)
        var collected = MainWindow.ComputeReindeerGallopPose(0.08);
        Assert.True(collected.FrontLUpper > 25.0, $"FrontL should sweep back when gathered, got {collected.FrontLUpper}");
        Assert.True(collected.BackRUpper < -20.0, $"BackR should tuck forward when gathered, got {collected.BackRUpper}");
    }

    [Fact]
    public void ComputeReindeerGallopPose_HandlesNonFiniteInputSafely()
    {
        var nan = MainWindow.ComputeReindeerGallopPose(double.NaN);
        var inf = MainWindow.ComputeReindeerGallopPose(double.PositiveInfinity);
        Assert.Equal(default, nan);
        Assert.Equal(default, inf);
    }
}
