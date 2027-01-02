// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;
using Merno.UI;

namespace Merno.Tests;

public class DefenderControlTests
{
    [Theory]
    [InlineData("mpssvc")]
    [InlineData("MPSSVC")]
    [InlineData("BFE")]
    [InlineData("bfe")]
    [InlineData(" mpssvc ")]
    public void FirewallServicesAreAlwaysProtectedAndRejected(string serviceName)
    {
        Assert.True(DefenderControl.IsFirewallService(serviceName));
        Assert.False(DefenderControl.IsServiceAllowedForDisable(serviceName));
        Assert.False(DefenderControl.IsServiceAllowedForRemoval(serviceName));
    }

    [Theory]
    [InlineData("WinDefend", true, true)]
    [InlineData("WdNisSvc", true, true)]
    [InlineData("WdFilter", true, true)]
    [InlineData("WdBoot", true, true)]
    [InlineData("WdNisDrv", true, true)]
    [InlineData("MDCoreSvc", true, true)]
    [InlineData("Sense", true, true)]
    [InlineData("SecurityHealthService", false, true)]
    [InlineData("wscsvc", false, false)]
    [InlineData("RpcSs", false, false)]
    [InlineData("TrustedInstaller", false, false)]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    public void ServiceAllowlistsMatchDisableAndRemoveScopes(string? serviceName, bool allowDisable, bool allowRemove)
    {
        Assert.Equal(allowDisable, DefenderControl.IsServiceAllowedForDisable(serviceName));
        Assert.Equal(allowRemove, DefenderControl.IsServiceAllowedForRemoval(serviceName));
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(1, true)]
    [InlineData(4, false)]
    [InlineData(0, false)]
    [InlineData("5", true)]
    [InlineData("4", false)]
    [InlineData(99, null)]
    [InlineData("invalid", null)]
    [InlineData(null, null)]
    public void ParseTamperProtectionValueRecognizesWindowsValues(object? raw, bool? expected) =>
        Assert.Equal(expected, DefenderControl.ParseTamperProtectionValue(raw));

    [Theory]
    [InlineData(false, null, true)]
    [InlineData(true, 1, true)]
    [InlineData(true, 1L, true)]
    [InlineData(true, 0, false)]
    [InlineData(true, null, false)]
    public void IsServiceKeyRemovedDetectsMissingOrPendingDelete(bool keyExists, object? deleteFlag, bool expected) =>
        Assert.Equal(expected, DefenderControl.IsServiceKeyRemoved(keyExists, deleteFlag));

    [Theory]
    [InlineData(false, 4, true)]
    [InlineData(false, 2, false)]
    [InlineData(false, null, false)]
    [InlineData(true, 4, false)]
    [InlineData(true, null, false)]
    public void EvaluateDeepDisabledDistinguishesDisableFromRemoval(bool removed, int? winDefendStart, bool expected) =>
        Assert.Equal(expected, DefenderControl.EvaluateDeepDisabled(removed, winDefendStart));

    [Fact]
    public void CatalogAndPreviewEntriesForDefenderDisableAndRemoveMatchInvariants()
    {
        var all = Catalog.All();
        var off = all.Single(t => t.Id == "defender_off");
        var rem = all.Single(t => t.Id == "defender_remove");

        Assert.Equal("Защита Windows", off.Cat);
        Assert.Equal(2, off.Risk);
        Assert.True(off.Reboot);
        Assert.True(off.CanRevert);
        Assert.False(string.IsNullOrWhiteSpace(off.Confirm));

        Assert.Equal("Защита Windows", rem.Cat);
        Assert.Equal(2, rem.Risk);
        Assert.True(rem.Reboot);
        Assert.False(rem.CanRevert);
        Assert.False(string.IsNullOrWhiteSpace(rem.Confirm));

        foreach (var mode in new[] { "rec", "gaming", "minimal" })
        {
            var preset = Catalog.Preset(mode, all);
            Assert.DoesNotContain("defender_off", preset);
            Assert.DoesNotContain("defender_remove", preset);
        }

        Assert.True(TweakPreviewCatalog.TryGet("defender_off", out var offPrev));
        Assert.True(TweakPreviewCatalog.TryGet("defender_remove", out var remPrev));
        Assert.Equal(TweakPreviewSceneKind.Security, offPrev.SceneKind);
        Assert.Equal(TweakPreviewSceneKind.Security, remPrev.SceneKind);
        Assert.DoesNotContain("—", off.Desc);
        Assert.DoesNotContain("—", rem.Desc);
        Assert.DoesNotContain("—", rem.Confirm);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void RestoreReportsAnyFailureAndStillProcessesLaterTasks(bool serviceOk, bool taskOk, bool expected)
    {
        var tasks = DefenderControl.ScheduledTasks.Take(2).ToArray();
        var snapshot = DefenderControl.SerializeServicesSnapshot(
            new Dictionary<string, int> { ["WinDefend"] = 2 }, tasks);
        var attempted = new List<string>();
        bool ok = DefenderControl.RestoreSnapshot(snapshot, (_, _) => serviceOk, task =>
        {
            attempted.Add(task);
            return task != tasks[0] || taskOk;
        });
        Assert.Equal(tasks, attempted);
        Assert.Equal(expected, ok);
        var data = new BackupData { Extras = new() {
            new TweakExtra { Kind = "defender_svc", Value = snapshot, Tweak = "defender_off" }
        }};
        Assert.Equal(expected ? 0 : 1, Backup.ReplayTweak(new[] { data }, "defender_off", _ => true, _ => ok));
    }

    [Fact]
    public void BackupEntryAllowedAcceptsValidDefenderSvcSnapshotAndRejectsUnsafeTargets()
    {
        string validJson = DefenderControl.SerializeServicesSnapshot(
            new Dictionary<string, int>
            {
                ["WinDefend"] = 2,
                ["WdFilter"] = 0,
                ["WdNisSvc"] = 3
            },
            new[] { @"\Microsoft\Windows\Windows Defender\Windows Defender Scheduled Scan" });

        Assert.True(Backup.EntryAllowed(new TweakExtra { Kind = "defender_svc", Value = validJson, Tweak = "defender_off" }));

        // Firewall services, non-allowlisted services, arbitrary tasks, invalid Start values and malformed JSON must be rejected.
        string[] rejectedSnapshots =
        {
            "{\"services\":{\"mpssvc\":2},\"tasks\":[]}",
            "{\"services\":{\"BFE\":2},\"tasks\":[]}",
            "{\"services\":{\"RpcSs\":2},\"tasks\":[]}",
            "{\"services\":{\"SecurityHealthService\":3},\"tasks\":[]}",
            "{\"services\":{\"WinDefend\":9},\"tasks\":[]}",
            "{\"services\":{\"WinDefend\":-1},\"tasks\":[]}",
            "{\"services\":{},\"tasks\":[\"\\\\Microsoft\\\\Windows\\\\WindowsUpdate\\\\Scheduled Start\"]}",
            "{\"services\":{},\"tasks\":[]}",
            "{\"services\":{\"WinDefend\":2},\"extra\":1}",
            "{}",
            "not-json",
            ""
        };

        foreach (string bad in rejectedSnapshots)
            Assert.False(Backup.EntryAllowed(new TweakExtra { Kind = "defender_svc", Value = bad, Tweak = "defender_off" }), $"Should reject: {bad}");
    }

    [Fact]
    public void BackupRegEntryAllowlistCoversDefenderPoliciesWhileBlockingCriticalServices()
    {
        foreach (var policy in DefenderControl.PolicyValues)
            Assert.True(Backup.EntryAllowed(new RegEntry { Hive = policy.Hive, Path = policy.Path, Name = policy.Name }));

        // Generic registry rollback must still refuse critical services directly.
        Assert.False(Backup.EntryAllowed(new RegEntry { Hive = "HKLM", Path = @"SYSTEM\CurrentControlSet\Services\WinDefend", Name = "Start" }));
        Assert.False(Backup.EntryAllowed(new RegEntry { Hive = "HKLM", Path = @"SYSTEM\CurrentControlSet\Services\mpssvc", Name = "Start" }));
        Assert.False(Backup.EntryAllowed(new RegEntry { Hive = "HKLM", Path = @"SYSTEM\CurrentControlSet\Services\BFE", Name = "Start" }));
        Assert.False(Backup.EntryAllowed(new RegEntry { Hive = "HKLM", Path = @"SOFTWARE\Microsoft\Windows Defender", Name = "DisableAntiSpyware" }));
    }
}
