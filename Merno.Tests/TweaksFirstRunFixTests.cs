// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Microsoft.Win32;
using Merno.Core;

namespace Merno.Tests;

public class TweaksFirstRunFixTests
{
    [Fact]
    public void SummarizeApplyResult_WhenAllApplyTweaksFail_ReportsErrorAndNeverReady()
    {
        var summary = MainWindow.SummarizeApplyResult(
            selectedCount: 2,
            appliedCount: 0,
            revertedCount: 0,
            failedApply: new[] { "Tweak A: failed", "Tweak B: failed" },
            failedRevert: Array.Empty<string>(),
            anyReboot: false);

        Assert.NotNull(summary.DialogMessage);
        Assert.StartsWith("Не всё получилось включить:", summary.DialogMessage);
        Assert.Contains("Tweak A: failed", summary.DialogMessage);
        Assert.DoesNotContain("Готово", summary.StatusText);
        Assert.False(summary.ShouldAskReboot);
    }

    [Fact]
    public void SummarizeApplyResult_WhenZeroAppliedWithoutExceptions_NeverReportsReady()
    {
        var summary = MainWindow.SummarizeApplyResult(
            selectedCount: 1,
            appliedCount: 0,
            revertedCount: 0,
            failedApply: Array.Empty<string>(),
            failedRevert: Array.Empty<string>(),
            anyReboot: false);

        Assert.NotNull(summary.DialogMessage);
        Assert.DoesNotContain("Готово", summary.StatusText);
        Assert.False(summary.ShouldAskReboot);
    }

    [Fact]
    public void SummarizeApplyResult_WhenBothApplyAndRevertFail_ReportsMixedHeaderAndNotReady()
    {
        var summary = MainWindow.SummarizeApplyResult(
            selectedCount: 2,
            appliedCount: 1,
            revertedCount: 1,
            failedApply: new[] { "Apply X: err" },
            failedRevert: new[] { "Revert Y: err" },
            anyReboot: true);

        Assert.NotNull(summary.DialogMessage);
        Assert.StartsWith("Не всё получилось изменить:", summary.DialogMessage);
        Assert.Contains("Revert Y: err", summary.DialogMessage);
        Assert.Contains("Apply X: err", summary.DialogMessage);
        Assert.DoesNotContain("Готово", summary.StatusText);
        Assert.True(summary.ShouldAskReboot);
    }

    [Fact]
    public void SummarizeApplyResult_WhenAllSucceed_ReportsReady()
    {
        var summary = MainWindow.SummarizeApplyResult(
            selectedCount: 2,
            appliedCount: 2,
            revertedCount: 0,
            failedApply: Array.Empty<string>(),
            failedRevert: Array.Empty<string>(),
            anyReboot: false);

        Assert.Null(summary.DialogMessage);
        Assert.StartsWith("Готово", summary.StatusText);
        Assert.False(summary.ShouldAskReboot);
    }

    [Fact]
    public void SummarizeElevatedApplyResult_NeverReportsReadyOnFailureOrZeroApplied()
    {
        var failed = MainWindow.SummarizeElevatedApplyResult(2, 0, new ElevatedResult { Ok = false, Message = "Access denied" });
        Assert.Equal("Access denied", failed.DialogMessage);
        Assert.DoesNotContain("Готово", failed.StatusText);

        var partial = MainWindow.SummarizeElevatedApplyResult(2, 0, new ElevatedResult { Ok = true, Applied = 1, Message = "Tweak B: err" });
        Assert.Equal("Tweak B: err", partial.DialogMessage);
        Assert.DoesNotContain("Готово", partial.StatusText);

        var noneApplied = MainWindow.SummarizeElevatedApplyResult(1, 0, new ElevatedResult { Ok = true, Applied = 0 });
        Assert.NotNull(noneApplied.DialogMessage);
        Assert.DoesNotContain("Готово", noneApplied.StatusText);

        var ok = MainWindow.SummarizeElevatedApplyResult(1, 0, new ElevatedResult { Ok = true, Applied = 1 });
        Assert.Null(ok.DialogMessage);
        Assert.StartsWith("Готово", ok.StatusText);
    }

    [Fact]
    public void DisableGpuSoundCore_FailsWhenNoOtherActiveSoundExists()
    {
        var devices = new List<SoundDevice>
        {
            new() { Name = "NVIDIA High Definition Audio", Video = true, Disabled = false, Present = true },
            new()
            {
                Name = "Realtek Audio",
                Video = false,
                Disabled = false,
                Present = true,
                Endpoints = new() { new AudioEndpoint { Id = "ep1", Capture = false, State = 8 } }
            }
        };

        bool called = false;
        var res = MainWindow.DisableGpuSoundCore(devices, _ => { called = true; return (true, false, null); });

        Assert.False(called);
        Assert.False(res.Ok);
        Assert.False(res.Reboot);
        Assert.Contains("другого звука", res.Error);
    }

    [Fact]
    public void DisableGpuSoundCore_PropagatesErrorAndRebootFromSetEnabled()
    {
        var devices = new List<SoundDevice>
        {
            new() { Name = "Speakers", Video = false, Disabled = false, Present = true },
            new() { Name = "NVIDIA Audio", Video = true, Disabled = false, Present = true }
        };

        var failRes = MainWindow.DisableGpuSoundCore(devices, _ => (false, true, "Windows refused"));
        Assert.False(failRes.Ok);
        Assert.True(failRes.Reboot);
        Assert.Contains("Windows refused", failRes.Error);

        var okRes = MainWindow.DisableGpuSoundCore(devices, _ => (true, true, null));
        Assert.True(okRes.Ok);
        Assert.True(okRes.Reboot);
        Assert.Null(okRes.Error);
    }

    [Fact]
    public void EvaluateElevatedGpuSound_DetectsFailuresAndRemainingActiveDevices()
    {
        var msgFail = MainWindow.EvaluateElevatedGpuSound(
            new ElevatedResult { Ok = true, Message = "Звук видеокарты не выключен: другого звука в компьютере нет" },
            () => false);
        Assert.False(msgFail.Ok);

        var notOk = MainWindow.EvaluateElevatedGpuSound(
            new ElevatedResult { Ok = false },
            () => false);
        Assert.False(notOk.Ok);

        var stillActive = MainWindow.EvaluateElevatedGpuSound(
            new ElevatedResult { Ok = true, Reboot = false },
            () => true);
        Assert.False(stillActive.Ok);
        Assert.NotNull(stillActive.ExtraError);

        var okReboot = MainWindow.EvaluateElevatedGpuSound(
            new ElevatedResult { Ok = true, Reboot = true },
            () => true);
        Assert.True(okReboot.Ok);
        Assert.Null(okReboot.ExtraError);
    }

    [Fact]
    public void NeedsAppxRefresh_MatchesWidgetsAndXboxBarOnly()
    {
        Assert.True(MainWindow.NeedsAppxRefresh(new[] { new Tweak { Id = "widgets" } }));
        Assert.True(MainWindow.NeedsAppxRefresh(new[] { new Tweak { Id = "gamemode" } }, new[] { new Tweak { Id = "xbox_bar" } }));
        Assert.False(MainWindow.NeedsAppxRefresh(new[] { new Tweak { Id = "gamemode" } }, new[] { new Tweak { Id = "file_ext" } }));
    }

    [Theory]
    [InlineData("rec")]
    [InlineData("gaming")]
    [InlineData("minimal")]
    public void FirstRunModeAndLookTweaks_DoNotDuplicateFileExtOrThisPc(string mode)
    {
        var all = Catalog.All();
        var win11 = new SysInfo { Build = 22631, Edition = "Professional" };

        var modeTweaks = MainWindow.FilterFirstRunModeTweaks(all, mode, win11);
        var lookTweaks = MainWindow.FilterFirstRunLookTweaks(all, win11);

        var modeIds = modeTweaks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var lookIds = lookTweaks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("file_ext", lookIds);
        Assert.Contains("this_pc", lookIds);
        Assert.DoesNotContain("file_ext", modeIds);
        Assert.DoesNotContain("this_pc", modeIds);
        Assert.DoesNotContain("classic_menu", modeIds);
        Assert.Empty(modeIds.Intersect(lookIds));
    }

    [Fact]
    public void IsTaskXmlEnabled_HandlesSettingsAndTriggersCorrectly()
    {
        const string disabledTask = """
            <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Settings><Enabled>false</Enabled></Settings>
            </Task>
            """;
        const string enabledTaskWithDisabledTrigger = """
            <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><TimeTrigger><Enabled>false</Enabled></TimeTrigger></Triggers>
              <Settings><Enabled>true</Enabled></Settings>
            </Task>
            """;
        const string omittedEnabledElement = """
            <Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Settings><Hidden>true</Hidden></Settings>
            </Task>
            """;

        Assert.False(Tweak.IsTaskXmlEnabled(disabledTask));
        Assert.True(Tweak.IsTaskXmlEnabled(enabledTaskWithDisabledTrigger));
        Assert.True(Tweak.IsTaskXmlEnabled(omittedEnabledElement));
    }

    [Fact]
    public void TweakIsApplied_ChecksScheduledTaskStateAlongsideRegistry()
    {
        string regPath = @"Software\Merno\Tests\TaskIsApplied-" + Guid.NewGuid().ToString("N");
        try
        {
            Reg.SetNoBackup("HKCU", regPath, "Value", 1);
            var tweak = new Tweak
            {
                Id = "test-task-tweak",
                Reg = { new RegOp("HKCU", regPath, "Value", 1) },
                Tasks = { @"\Test\EnabledTask", @"\Test\MissingTask" }
            };

            // Task is enabled -> tweak is NOT applied even though registry matches.
            Assert.False(tweak.IsApplied(new Ctx(), task =>
                task == @"\Test\EnabledTask"
                    ? (0, "<Task><Settings><Enabled>true</Enabled></Settings></Task>")
                    : (1, "ERROR: The system cannot find the file specified.")));

            // Task is disabled (and missing task ignored) -> tweak IS applied.
            Assert.True(tweak.IsApplied(new Ctx(), task =>
                task == @"\Test\EnabledTask"
                    ? (0, "<Task><Settings><Enabled>false</Enabled></Settings></Task>")
                    : (1, "ERROR: The system cannot find the file specified.")));

            // Task-only tweak (no Reg or Svc) also checks Tasks.
            var taskOnly = new Tweak { Id = "test-task-only", Tasks = { @"\Test\TaskOnly" } };
            Assert.False(taskOnly.IsApplied(new Ctx(), _ => (0, "<Task><Settings><Enabled>true</Enabled></Settings></Task>")));
            Assert.True(taskOnly.IsApplied(new Ctx(), _ => (0, "<Task><Settings><Enabled>false</Enabled></Settings></Task>")));
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(regPath, false); } catch { }
        }
    }

    [Fact]
    public void ReplayTweak_LegacyBackupWithNullTweak_InfersCatalogAndRestoresEntries()
    {
        var legacy = new BackupData
        {
            Tweaks = new() { "gamemode", "file_ext" },
            Reg = new()
            {
                new RegEntry { Hive = "HKCU", Path = @"Software\Microsoft\GameBar", Name = "AutoGameModeEnabled", Exists = false, Tweak = null },
                new RegEntry { Hive = "HKCU", Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = "HideFileExt", Exists = true, Kind = "DWord", N = 1, Tweak = null }
            }
        };

        var restored = new List<string>();
        int failed = Backup.ReplayTweak(new[] { legacy }, "gamemode", e => { restored.Add(e.Name!); return true; }, _ => true);

        Assert.Equal(0, failed);
        Assert.Equal(new[] { "AutoGameModeEnabled" }, restored);
    }

    [Fact]
    public void ReplayTweak_LegacyBackupWithEmptyTweaksList_InfersFromCatalog()
    {
        var legacy = new BackupData
        {
            Tweaks = new(),
            Reg = new()
            {
                new RegEntry { Hive = "HKCU", Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", Name = "HideFileExt", Exists = true, Kind = "DWord", N = 1, Tweak = null }
            }
        };

        var restored = new List<string>();
        int failed = Backup.ReplayTweak(new[] { legacy }, "file_ext", e => { restored.Add(e.Name!); return true; }, _ => true);

        Assert.Equal(0, failed);
        Assert.Equal(new[] { "HideFileExt" }, restored);
    }

    [Fact]
    public void ReplayTweak_LegacyBackupWithUnrecognizedNullEntry_FallsBackWhenTweakInTweaksList()
    {
        var legacy = new BackupData
        {
            Tweaks = new() { "legacy_a", "legacy_b" },
            Reg = new()
            {
                new RegEntry { Hive = "HKCU", Path = @"Control Panel\Desktop", Name = "LegacyUnknownVal", Exists = true, Kind = "String", S = "1", Tweak = null }
            }
        };

        var restored = new List<string>();
        int failed = Backup.ReplayTweak(new[] { legacy }, "legacy_a", e => { restored.Add(e.Name!); return true; }, _ => true);

        Assert.Equal(0, failed);
        Assert.Equal(new[] { "LegacyUnknownVal" }, restored);
    }

    [Fact]
    public void Normalize_LegacyMultiTweakBackup_InfersTelemetryTaskTweak()
    {
        var legacy = new BackupData
        {
            Tweaks = new() { "telemetry", "gamemode" },
            Tasks = new() { @"\Microsoft\Windows\Application Experience\ProgramDataUpdater" }
        };

        Backup.Normalize(legacy);

        var extra = Assert.Single(legacy.Extras);
        Assert.Equal("task", extra.Kind);
        Assert.Equal("telemetry", extra.Tweak);
    }
}
