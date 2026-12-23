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

    [Theory]
    [InlineData(false, RestorePointChoice.CreateAndContinue, true, false)]
    [InlineData(false, RestorePointChoice.Cancel, true, false)]
    [InlineData(true, RestorePointChoice.CreateAndContinue, true, true)]
    [InlineData(true, RestorePointChoice.SkipAndContinue, true, false)]
    [InlineData(true, RestorePointChoice.Cancel, false, false)]
    public void ResolveChoice_ReturnsExpectedProceedAndCreateFlags(
        bool policyRecommends,
        RestorePointChoice choice,
        bool expectedProceed,
        bool expectedCreate)
    {
        var decision = RestorePointPolicy.ResolveChoice(policyRecommends, choice);
        Assert.Equal(expectedProceed, decision.Proceed);
        Assert.Equal(expectedCreate, decision.CreateRestorePoint);
    }

    [Fact]
    public void ResolveChoice_NullChoiceWhenRecommendedCancels()
    {
        var decision = RestorePointPolicy.ResolveChoice(policyRecommends: true, userChoice: null);
        Assert.False(decision.Proceed);
        Assert.False(decision.CreateRestorePoint);
    }

    [Fact]
    public void BuildFailurePrompt_IncludesSpecificReasonWhenProvided()
    {
        string withReason = RestorePointPolicy.BuildFailurePrompt("Отключена служба VSS");
        Assert.Contains("Отключена служба VSS", withReason);
        Assert.Contains("Продолжить без точки восстановления?", withReason);

        Assert.Equal(RestorePointPolicy.FailedAskText, RestorePointPolicy.BuildFailurePrompt(null));
        Assert.Equal(RestorePointPolicy.FailedAskText, RestorePointPolicy.BuildFailurePrompt("   "));
    }
}
