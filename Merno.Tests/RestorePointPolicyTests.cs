// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class RestorePointPolicyTests
{
    [Theory]
    [InlineData(RestorePointOperation.DriverRemove, true)]
    [InlineData(RestorePointOperation.DriverUpdate, true)]
    [InlineData(RestorePointOperation.IrreversibleBuiltinRemove, true)]
    [InlineData(RestorePointOperation.TransferImport, true)]
    [InlineData(RestorePointOperation.WindowsUpdate, false)]
    [InlineData(RestorePointOperation.RegularAppAction, false)]
    [InlineData(RestorePointOperation.DiskClean, false)]
    [InlineData(RestorePointOperation.StartupChange, false)]
    [InlineData(RestorePointOperation.ContextMenuChange, false)]
    public void ShouldCreate_MatchesPolicyMatrix(RestorePointOperation op, bool expected)
    {
        Assert.Equal(expected, RestorePointPolicy.ShouldCreate(op));
    }

    [Fact]
    public void ShouldCreate_ForTweaks_DependsOnRiskOrIrreversible()
    {
        var safeTweak = new Tweak { Id = "safe", Risk = 0, CanRevert = true };
        var riskTweak = new Tweak { Id = "risk", Risk = 1, CanRevert = true };
        var irrevTweak = new Tweak { Id = "irrev", Risk = 0, CanRevert = false };

        Assert.False(RestorePointPolicy.ShouldCreate(RestorePointOperation.Tweaks, new[] { safeTweak }));
        Assert.True(RestorePointPolicy.ShouldCreate(RestorePointOperation.Tweaks, new[] { safeTweak, riskTweak }));
        Assert.True(RestorePointPolicy.ShouldCreate(RestorePointOperation.Tweaks, new[] { safeTweak, irrevTweak }));
        Assert.False(RestorePointPolicy.ShouldCreate(RestorePointOperation.Tweaks, Array.Empty<Tweak>()));
    }
}
