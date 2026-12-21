// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class MemoryCleanerTests
{
    [Fact]
    public void GetSnapshot_ReturnsValidPhysicalMemoryMetrics()
    {
        var snap = MemoryCleaner.GetSnapshot();
        Assert.True(snap.IsValid);
        Assert.True(snap.TotalPhysicalBytes > 0);
        Assert.InRange(snap.AvailablePhysicalBytes, 0, snap.TotalPhysicalBytes);
        Assert.Equal(snap.TotalPhysicalBytes - snap.AvailablePhysicalBytes, snap.UsedPhysicalBytes);
        Assert.InRange(snap.LoadPercent, 0, 100);
        Assert.True(snap.SystemCacheBytes >= 0);
        Assert.True(snap.CommitLimitBytes >= 0);
    }

    [Fact]
    public void SanitizeAreas_StripsUnknownBitsAndHandlesDefaults()
    {
        Assert.Equal(MemoryCleanAreas.Default, MemoryCleaner.SanitizeAreas(0));
        Assert.Equal(MemoryCleanAreas.None, MemoryCleaner.SanitizeAreas(0, fallbackToDefault: false));
        Assert.False(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.ModifiedPageList));
        Assert.False(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.StandbyList));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.WorkingSets));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.SystemFileCache));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.StandbyListLowPriority));
        Assert.True(MemoryCleanAreas.Default.HasFlag(MemoryCleanAreas.RegistryCache));

        int withGarbage = (int)(MemoryCleanAreas.WorkingSets | MemoryCleanAreas.SystemFileCache) | (1 << 20);
        Assert.Equal(MemoryCleanAreas.WorkingSets | MemoryCleanAreas.SystemFileCache, MemoryCleaner.SanitizeAreas(withGarbage));
        Assert.Equal(MemoryCleanAreas.Default, MemoryCleaner.SanitizeAreas(1 << 20));
    }

    [Fact]
    public void GetAutoCleanAreas_StripsFreezeProneFlags()
    {
        var all = MemoryCleanAreas.All;
        var auto = MemoryCleaner.GetAutoCleanAreas(all);
        Assert.False(auto.HasFlag(MemoryCleanAreas.StandbyList));
        Assert.False(auto.HasFlag(MemoryCleanAreas.ModifiedPageList));
        Assert.True(auto.HasFlag(MemoryCleanAreas.WorkingSets));
        Assert.True(auto.HasFlag(MemoryCleanAreas.SystemFileCache));
        Assert.True(auto.HasFlag(MemoryCleanAreas.StandbyListLowPriority));
        Assert.True(auto.HasFlag(MemoryCleanAreas.RegistryCache));

        // If user selected only freeze-prone areas, auto-clean falls back to safe Default
        Assert.Equal(MemoryCleanAreas.Default, MemoryCleaner.GetAutoCleanAreas(MemoryCleanAreas.StandbyList | MemoryCleanAreas.ModifiedPageList));
        Assert.Equal(MemoryCleanAreas.None, MemoryCleaner.GetAutoCleanAreas(MemoryCleanAreas.None));
    }

    [Fact]
    public void ComputeFreedBytes_ClampsNegativeAndInvalidSnapshots()
    {
        var before = new MemorySnapshot(16_000, 6_000, 10_000, 62, 2_000, 12_000, 20_000);
        var afterLess = new MemorySnapshot(16_000, 8_500, 7_500, 46, 1_000, 10_000, 20_000);
        var afterMore = new MemorySnapshot(16_000, 5_000, 11_000, 68, 2_100, 12_500, 20_000);

        Assert.Equal(2_500, MemoryCleaner.ComputeFreedBytes(before, afterLess));
        Assert.Equal(0, MemoryCleaner.ComputeFreedBytes(before, afterMore));
        Assert.Equal(0, MemoryCleaner.ComputeFreedBytes(MemorySnapshot.Empty, afterLess));
        Assert.Equal(0, MemoryCleaner.ComputeFreedBytes(before, MemorySnapshot.Empty));
    }

    [Fact]
    public void Clean_WithNoAreas_ReturnsFailure()
    {
        var res = MemoryCleaner.Clean(MemoryCleanAreas.None);
        Assert.False(res.Ok);
        Assert.Equal(0, res.FreedBytes);
        Assert.False(string.IsNullOrWhiteSpace(res.Error));
    }

    [Fact]
    public void ElevatedJob_WithZeroCleanMemoryMask_ReturnsFailure()
    {
        var res = ElevatedJobRunner.Execute(new ElevatedJob { CleanMemoryMask = 0 });
        Assert.False(res.Ok);
        Assert.Contains("Очистка ОЗУ", res.Message ?? "");
    }

    [Fact]
    public void RamCleanMask_PersistsInUserUiSettings()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-ram-mask-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string userPath = Path.Combine(root, "ui-settings.json");

            int customMask = (int)(MemoryCleanAreas.WorkingSets | MemoryCleanAreas.StandbyListLowPriority);
            var user = new AppSettings
            {
                RamCleanMask = customMask,
                UiUpdatedUtc = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc)
            };
            user.SaveUserTo(userPath);

            var loaded = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: false, warning: m => throw new Exception(m));
            Assert.Equal(customMask, loaded.RamCleanMask);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void SanitizeAutoCleanOptions_AcceptsValidAndFallsBackOnInvalid()
    {
        foreach (int mins in new[] { 0, 5, 15, 30, 60 })
            Assert.Equal(mins, MemoryCleaner.SanitizeAutoCleanInterval(mins));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanIntervalMinutes, MemoryCleaner.SanitizeAutoCleanInterval(1, allowDevInterval: false));
        Assert.Equal(1, MemoryCleaner.SanitizeAutoCleanInterval(1, allowDevInterval: true));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanIntervalMinutes, MemoryCleaner.SanitizeAutoCleanInterval(-1));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanIntervalMinutes, MemoryCleaner.SanitizeAutoCleanInterval(42, allowDevInterval: true));

        foreach (int pct in new[] { 0, 70, 80, 90 })
            Assert.Equal(pct, MemoryCleaner.SanitizeAutoCleanThreshold(pct));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanThresholdPercent, MemoryCleaner.SanitizeAutoCleanThreshold(50));
        Assert.Equal(MemoryCleaner.DefaultAutoCleanThresholdPercent, MemoryCleaner.SanitizeAutoCleanThreshold(101));
    }

    [Fact]
    public void EvaluateAutoCleanTrigger_RespectsIntervalThresholdAndCooldown()
    {
        var t0 = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        var lowSnap = new MemorySnapshot(32_000, 20_000, 12_000, 38, 2_000, 14_000, 36_000);
        var highSnap = new MemorySnapshot(32_000, 4_000, 28_000, 88, 2_000, 30_000, 36_000);

        // Disabled -> never triggers
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(false, 5, 70, highSnap, t0.AddHours(1), t0, DateTime.MinValue));

        // Both interval and threshold off -> never triggers
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 0, 0, highSnap, t0.AddHours(1), t0, DateTime.MinValue));

        // Before interval on low load -> None
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, lowSnap, t0.AddMinutes(29), t0, DateTime.MinValue));

        // At interval on low load -> Interval
        Assert.Equal(RamAutoCleanTrigger.Interval,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, lowSnap, t0.AddMinutes(30), t0, DateTime.MinValue));

        // High load with no previous clean -> Threshold immediately
        Assert.Equal(RamAutoCleanTrigger.Threshold,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, highSnap, t0.AddSeconds(15), t0, DateTime.MinValue));

        // High load within 2-min cooldown -> None
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, highSnap, t0.AddSeconds(90), t0, t0));

        // High load after 2-min cooldown -> Threshold
        Assert.Equal(RamAutoCleanTrigger.Threshold,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, highSnap, t0.AddMinutes(2), t0, t0));

        // Invalid snapshot does not trigger threshold, still allows interval
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, MemorySnapshot.Empty, t0.AddMinutes(5), t0, DateTime.MinValue));
        Assert.Equal(RamAutoCleanTrigger.Interval,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 30, 80, MemorySnapshot.Empty, t0.AddMinutes(30), t0, DateTime.MinValue));

        // 1-minute dev interval works only when allowDevInterval is true
        Assert.Equal(RamAutoCleanTrigger.None,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 1, 0, lowSnap, t0.AddMinutes(1), t0, DateTime.MinValue, allowDevInterval: false));
        Assert.Equal(RamAutoCleanTrigger.Interval,
            MemoryCleaner.EvaluateAutoCleanTrigger(true, 1, 0, lowSnap, t0.AddMinutes(1), t0, DateTime.MinValue, allowDevInterval: true));
    }

    [Fact]
    public void RamAutoCleanSettings_PersistInUserUiSettings()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-ram-auto-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string userPath = Path.Combine(root, "ui-settings.json");

            var user = new AppSettings
            {
                RamAutoCleanEnabled = true,
                RamAutoCleanIntervalMinutes = 15,
                RamAutoCleanThresholdPercent = 90,
                UiUpdatedUtc = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc)
            };
            user.SaveUserTo(userPath);

            var loaded = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: false, warning: m => throw new Exception(m));
            Assert.True(loaded.RamAutoCleanEnabled);
            Assert.Equal(15, loaded.RamAutoCleanIntervalMinutes);
            Assert.Equal(90, loaded.RamAutoCleanThresholdPercent);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void RamLastCleanFields_PersistInAppSettingsAndUserUiSettings()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-test-ram-last-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string sysPath = Path.Combine(root, "settings.json");
            string userPath = Path.Combine(root, "ui-settings.json");
            var cleanUtc = new DateTime(2026, 12, 19, 11, 25, 0, DateTimeKind.Utc);
            long freedBytes = 512L * 1024 * 1024;

            var sys = new AppSettings
            {
                RamLastCleanUtc = cleanUtc,
                RamLastCleanFreedBytes = freedBytes,
                RamLastCleanAuto = true,
                UiUpdatedUtc = new DateTime(2026, 12, 19, 11, 26, 0, DateTimeKind.Utc)
            };
            sys.SaveTo(sysPath);

            var loadedSys = AppSettings.LoadFrom(sysPath, warning: m => throw new Exception(m));
            Assert.Equal(cleanUtc, loadedSys.RamLastCleanUtc);
            Assert.Equal(freedBytes, loadedSys.RamLastCleanFreedBytes);
            Assert.True(loadedSys.RamLastCleanAuto);

            var newerCleanUtc = new DateTime(2026, 12, 19, 14, 10, 0, DateTimeKind.Utc);
            long newerFreedBytes = 256L * 1024 * 1024;
            var user = new AppSettings
            {
                RamLastCleanUtc = newerCleanUtc,
                RamLastCleanFreedBytes = newerFreedBytes,
                RamLastCleanAuto = false,
                UiUpdatedUtc = new DateTime(2026, 12, 19, 14, 11, 0, DateTimeKind.Utc)
            };
            user.SaveUserTo(userPath);

            var merged = AppSettings.LoadMerged(sysPath, userPath, isPrivileged: false, warning: m => throw new Exception(m));
            Assert.Equal(newerCleanUtc, merged.RamLastCleanUtc);
            Assert.Equal(newerFreedBytes, merged.RamLastCleanFreedBytes);
            Assert.False(merged.RamLastCleanAuto);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void FormatLastCleanStatus_NeverCleanedAndDateBuckets()
    {
        var nowLocal = new DateTime(2026, 12, 19, 15, 30, 0, DateTimeKind.Local);
        long freed = 128L * 1024 * 1024;
        string expectedFreed = Sh.Size(freed);

        // Never cleaned
        string never = MemoryCleaner.FormatLastCleanStatus(
            default, 0, false, nowLocal, autoEnabled: false, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: default);
        Assert.Equal("Очистка памяти ещё не выполнялась.", never);

        // Today, manual, freed > 0
        var todayLocal = new DateTime(2026, 12, 19, 14, 5, 0, DateTimeKind.Local);
        string todayManual = MemoryCleaner.FormatLastCleanStatus(
            todayLocal.ToUniversalTime(), freed, wasAuto: false, nowLocal,
            autoEnabled: false, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: default);
        Assert.Equal($"Последняя очистка прошла сегодня в 14:05 вручную: освободилось {expectedFreed}.", todayManual);

        // DateTimeKind.Unspecified treated as UTC
        var unspecifiedUtc = DateTime.SpecifyKind(todayLocal.ToUniversalTime(), DateTimeKind.Unspecified);
        string fromUnspecified = MemoryCleaner.FormatLastCleanStatus(
            unspecifiedUtc, freed, wasAuto: false, nowLocal,
            autoEnabled: false, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: default);
        Assert.Equal(todayManual, fromUnspecified);

        // Yesterday, auto, freed == 0
        var yesterdayLocal = new DateTime(2026, 12, 18, 22, 40, 0, DateTimeKind.Local);
        string yesterdayAutoZero = MemoryCleaner.FormatLastCleanStatus(
            yesterdayLocal.ToUniversalTime(), 0, wasAuto: true, nowLocal,
            autoEnabled: false, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: default);
        Assert.Equal("Последняя очистка прошла вчера в 22:40 автоматически: свободной памяти не прибавилось.", yesterdayAutoZero);

        // Older date, auto, freed > 0
        var olderLocal = new DateTime(2026, 12, 5, 8, 9, 0, DateTimeKind.Local);
        string olderAuto = MemoryCleaner.FormatLastCleanStatus(
            olderLocal.ToUniversalTime(), freed, wasAuto: true, nowLocal,
            autoEnabled: false, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: default);
        Assert.Equal($"Последняя очистка прошла 05.12 в 08:09 автоматически: освободилось {expectedFreed}.", olderAuto);
    }

    [Fact]
    public void FormatLastCleanStatus_AppendsNextScheduleOnlyWhenEligible()
    {
        var nowLocal = new DateTime(2026, 12, 19, 15, 30, 0, DateTimeKind.Local);
        var nowUtc = nowLocal.ToUniversalTime();
        var lastUtc = new DateTime(2026, 12, 19, 15, 0, 0, DateTimeKind.Local).ToUniversalTime();

        // Interval only: 14m 10s remaining -> exact clock time 15:44 + ceiling to 15 min
        var base15 = nowUtc.AddMinutes(-15).AddSeconds(-50);
        string withCountdown = MemoryCleaner.FormatLastCleanStatus(
            lastUtc, 0, wasAuto: true, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: base15);
        Assert.Equal("Последняя очистка прошла сегодня в 15:00 автоматически: свободной памяти не прибавилось. Следующая очистка — примерно в 15:44 (через ~15 мин). Автоочистка работает, пока программа запущена от имени администратора.", withCountdown);

        // Interval only: <= 1 min remaining -> "скоро (в HH:mm)"
        var baseSoon = nowUtc.AddMinutes(-29);
        string soon = MemoryCleaner.FormatLastCleanStatus(
            default, 0, wasAuto: false, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: baseSoon);
        Assert.Equal("Очистка памяти ещё не выполнялась. Следующая очистка — скоро (в 15:31). Автоочистка работает, пока программа запущена от имени администратора.", soon);

        // Interval only: overdue (remaining < 0) -> "скоро (в HH:mm)"
        var baseOverdue = nowUtc.AddMinutes(-45);
        string overdue = MemoryCleaner.FormatLastCleanStatus(
            lastUtc, 0, wasAuto: true, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: baseOverdue);
        Assert.Equal("Последняя очистка прошла сегодня в 15:00 автоматически: свободной памяти не прибавилось. Следующая очистка — скоро (в 15:15). Автоочистка работает, пока программа запущена от имени администратора.", overdue);

        // Interval only: default intervalBaseUtc uses nowLocal
        string defaultBase = MemoryCleaner.FormatLastCleanStatus(
            default, 0, wasAuto: false, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: default);
        Assert.Equal("Очистка памяти ещё не выполнялась. Следующая очистка — примерно в 16:00 (через ~30 мин). Автоочистка работает, пока программа запущена от имени администратора.", defaultBase);

        // Interval only: Unspecified intervalBaseUtc treated as UTC
        var baseUnspecified = DateTime.SpecifyKind(base15, DateTimeKind.Unspecified);
        string fromUnspecifiedBase = MemoryCleaner.FormatLastCleanStatus(
            lastUtc, 0, wasAuto: true, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: baseUnspecified);
        Assert.Equal(withCountdown, fromUnspecifiedBase);

        // Interval only: midnight crossing -> "завтра в HH:mm (через ~N мин)"
        var lateLocal = new DateTime(2026, 12, 19, 23, 45, 0, DateTimeKind.Local);
        var lateUtc = lateLocal.ToUniversalTime();
        string midnight = MemoryCleaner.FormatLastCleanStatus(
            default, 0, wasAuto: false, lateLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: lateUtc);
        Assert.Equal("Очистка памяти ещё не выполнялась. Следующая очистка — примерно завтра в 00:15 (через ~30 мин). Автоочистка работает, пока программа запущена от имени администратора.", midnight);

        // Interval only: midnight crossing with <= 1 min -> "скоро (завтра в HH:mm)" without double "в"
        var justBeforeMidnightLocal = new DateTime(2026, 12, 19, 23, 59, 30, DateTimeKind.Local);
        var justBeforeMidnightBaseUtc = justBeforeMidnightLocal.ToUniversalTime().AddMinutes(-29).AddSeconds(-30);
        string midnightSoon = MemoryCleaner.FormatLastCleanStatus(
            default, 0, wasAuto: false, justBeforeMidnightLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: justBeforeMidnightBaseUtc);
        Assert.Equal("Очистка памяти ещё не выполнялась. Следующая очистка — скоро (завтра в 00:00). Автоочистка работает, пока программа запущена от имени администратора.", midnightSoon);

        // Threshold only: interval off, threshold on
        string thresholdOnly = MemoryCleaner.FormatLastCleanStatus(
            lastUtc, 0, wasAuto: true, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 0, intervalBaseUtc: base15, thresholdPercent: 70);
        Assert.Equal("Последняя очистка прошла сегодня в 15:00 автоматически: свободной памяти не прибавилось. Следующая очистка — когда загрузка памяти достигнет 70\u00A0%. Автоочистка работает, пока программа запущена от имени администратора.", thresholdOnly);

        // Interval + threshold
        string intervalAndThreshold = MemoryCleaner.FormatLastCleanStatus(
            lastUtc, 0, wasAuto: true, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: base15, thresholdPercent: 70);
        Assert.Equal("Последняя очистка прошла сегодня в 15:00 автоматически: свободной памяти не прибавилось. Следующая очистка — примерно в 15:44 (через ~15 мин) или раньше, если загрузка памяти достигнет 70\u00A0%. Автоочистка работает, пока программа запущена от имени администратора.", intervalAndThreshold);

        // Interval + threshold with <= 1 min
        string soonAndThreshold = MemoryCleaner.FormatLastCleanStatus(
            default, 0, wasAuto: false, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: baseSoon, thresholdPercent: 80);
        Assert.Equal("Очистка памяти ещё не выполнялась. Следующая очистка — скоро (в 15:31) или раньше, если загрузка памяти достигнет 80\u00A0%. Автоочистка работает, пока программа запущена от имени администратора.", soonAndThreshold);

        // Interval + threshold across midnight
        string midnightAndThreshold = MemoryCleaner.FormatLastCleanStatus(
            default, 0, wasAuto: false, lateLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: lateUtc, thresholdPercent: 80);
        Assert.Equal("Очистка памяти ещё не выполнялась. Следующая очистка — примерно завтра в 00:15 (через ~30 мин) или раньше, если загрузка памяти достигнет 80\u00A0%. Автоочистка работает, пока программа запущена от имени администратора.", midnightAndThreshold);

        // Not eligible: autoEnabled == false (no suffix even with interval + threshold)
        string autoOff = MemoryCleaner.FormatLastCleanStatus(
            lastUtc, 0, wasAuto: true, nowLocal,
            autoEnabled: false, isAdmin: true, intervalMinutes: 30, intervalBaseUtc: base15, thresholdPercent: 70);
        Assert.Equal("Последняя очистка прошла сегодня в 15:00 автоматически: свободной памяти не прибавилось.", autoOff);

        // Not eligible: isAdmin == false (no suffix even with interval + threshold)
        string nonAdmin = MemoryCleaner.FormatLastCleanStatus(
            lastUtc, 0, wasAuto: true, nowLocal,
            autoEnabled: true, isAdmin: false, intervalMinutes: 30, intervalBaseUtc: base15, thresholdPercent: 70);
        Assert.Equal("Последняя очистка прошла сегодня в 15:00 автоматически: свободной памяти не прибавилось.", nonAdmin);

        // Not eligible: intervalMinutes == 0 and thresholdPercent == 0
        string bothOff = MemoryCleaner.FormatLastCleanStatus(
            lastUtc, 0, wasAuto: true, nowLocal,
            autoEnabled: true, isAdmin: true, intervalMinutes: 0, intervalBaseUtc: base15, thresholdPercent: 0);
        Assert.Equal("Последняя очистка прошла сегодня в 15:00 автоматически: свободной памяти не прибавилось.", bothOff);
    }
}
