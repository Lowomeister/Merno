// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Кэширование списка Appx-пакетов (60 с) и принудительный сброс после удаления/установки.
/// </summary>
public class AppxCacheTests
{
    [Fact]
    public void CtxRefreshAppxCachesWithinTtlAndRefreshesOnForceOrExpiry()
    {
        var ctx = new Ctx();
        long now = 10_000;
        int appxCalls = 0;
        int defenderCalls = 0;
        string response = "MicrosoftWindows.Client.WebExperience\nMicrosoft.XboxGamingOverlay\n";
        bool rtEnabled = true;

        (int, string) QueryAppx()
        {
            appxCalls++;
            return (0, response);
        }

        (bool, bool, bool) QueryDef()
        {
            defenderCalls++;
            return (true, rtEnabled, false);
        }

        // 1. Первый вызов — кэш пуст, запрос выполняется
        ctx.RefreshAppxCore(false, QueryAppx, QueryDef, () => now);
        Assert.Equal(1, appxCalls);
        Assert.Equal(1, defenderCalls);
        Assert.True(ctx.AppxKnown);
        Assert.True(ctx.HasAppx("MicrosoftWindows.Client.WebExperience"));
        Assert.False(ctx.DefenderDisabled);

        // 2. Повторный вызов через 30 с — попадание в кэш, PowerShell не вызывается
        now += 30_000;
        rtEnabled = false;
        response = "Microsoft.XboxGamingOverlay\n";
        ctx.RefreshAppxCore(false, QueryAppx, QueryDef, () => now);
        Assert.Equal(1, appxCalls);
        Assert.Equal(2, defenderCalls);
        Assert.True(ctx.HasAppx("MicrosoftWindows.Client.WebExperience"));
        Assert.True(ctx.DefenderDisabled);

        // 3. Принудительное обновление (force: true) — игнорирует кэш, видит удалённый пакет
        now += 1_000;
        ctx.RefreshAppxCore(true, QueryAppx, QueryDef, () => now);
        Assert.Equal(2, appxCalls);
        Assert.False(ctx.HasAppx("MicrosoftWindows.Client.WebExperience"));
        Assert.True(ctx.HasAppx("Microsoft.XboxGamingOverlay"));

        // 4. Явная инвалидация кэша — следующий обычный вызов обновляет список
        response = "Microsoft.Calculator\n";
        ctx.InvalidateAppxCache();
        now += 5_000;
        ctx.RefreshAppxCore(false, QueryAppx, QueryDef, () => now);
        Assert.Equal(3, appxCalls);
        Assert.False(ctx.HasAppx("Microsoft.XboxGamingOverlay"));
        Assert.True(ctx.HasAppx("Microsoft.Calculator"));

        // 5. Истечение 60-секундного TTL — обновляется автоматически
        response = "Microsoft.Paint\n";
        now += (long)Ctx.AppxCacheTtl.TotalMilliseconds;
        ctx.RefreshAppxCore(false, QueryAppx, QueryDef, () => now);
        Assert.Equal(4, appxCalls);
        Assert.True(ctx.HasAppx("Microsoft.Paint"));
    }

    [Fact]
    public void CtxRefreshAppxDoesNotCacheFailedQuery()
    {
        var ctx = new Ctx();
        long now = 50_000;
        int appxCalls = 0;

        ctx.RefreshAppxCore(
            false,
            () => { appxCalls++; return (-1, "timeout"); },
            () => (false, false, false),
            () => now);
        Assert.Equal(1, appxCalls);
        Assert.False(ctx.AppxKnown);

        now += 5_000;
        ctx.RefreshAppxCore(
            false,
            () => { appxCalls++; return (0, "Microsoft.WindowsStore\n"); },
            () => (false, false, false),
            () => now);
        Assert.Equal(2, appxCalls);
        Assert.True(ctx.AppxKnown);
        Assert.True(ctx.HasAppx("Microsoft.WindowsStore"));
    }

    [Fact]
    public void AppsAppxCacheReusesUserListAndInvalidatesCleanly()
    {
        Apps.InvalidateAppxCache();
        try
        {
            long now = 100_000;
            int appxCalls = 0;
            int storeCalls = 0;
            string payload = "Microsoft.WindowsStore\nMicrosoft.GamingApp\nMERNO_APPX_OK\n";

            var first = Apps.GetUserAppxPackages(
                force: false,
                out bool ok1,
                () => { appxCalls++; return (0, payload); },
                () => now);
            Assert.True(ok1);
            Assert.Equal(1, appxCalls);
            Assert.Contains("Microsoft.GamingApp", first);

            // Повторный вызов в пределах 60 с — кэш
            now += 20_000;
            payload = "Microsoft.WindowsStore\nMERNO_APPX_OK\n";
            var second = Apps.GetUserAppxPackages(
                force: false,
                out bool ok2,
                () => { appxCalls++; return (0, payload); },
                () => now);
            Assert.True(ok2);
            Assert.Equal(1, appxCalls);
            Assert.Contains("Microsoft.GamingApp", second);

            // StorePresent использует свежий кэш без отдельного вызова PowerShell
            bool? storeCached = Apps.StorePresentCore(
                force: false,
                () => { storeCalls++; return (0, "MERNO_STORE_NO\n"); },
                () => now);
            Assert.True(storeCached);
            Assert.Equal(0, storeCalls);

            // StorePresent(force: true) обходит кэш
            bool? storeForced = Apps.StorePresentCore(
                force: true,
                () => { storeCalls++; return (0, "MERNO_STORE_NO\n"); },
                () => now);
            Assert.False(storeForced);
            Assert.Equal(1, storeCalls);

            // После InvalidateAppxCache следующий вызов получает свежий список
            Apps.InvalidateAppxCache();
            var third = Apps.GetUserAppxPackages(
                force: false,
                out bool ok3,
                () => { appxCalls++; return (0, payload); },
                () => now);
            Assert.True(ok3);
            Assert.Equal(2, appxCalls);
            Assert.DoesNotContain("Microsoft.GamingApp", third);
        }
        finally
        {
            Apps.InvalidateAppxCache();
        }
    }
}
