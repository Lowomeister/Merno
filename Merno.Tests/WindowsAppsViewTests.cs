// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Регрессии вкладки «Приложения Windows»: статус установленных Store-приложений
/// (match в каталоге хранит префикс appx:) и возврат Edge/OneDrive после удаления.
/// </summary>
public class WindowsAppsViewTests
{
    [Fact]
    public void AppxNamesFromMatch_StripsPrefixAndSplitsAlternatives()
    {
        Assert.Equal(new[] { "Microsoft.WindowsNotepad" }, Uninstall.AppxNamesFromMatch("appx:Microsoft.WindowsNotepad"));
        Assert.Equal(new[] { "MSTeams", "MicrosoftTeams" }, Uninstall.AppxNamesFromMatch("appx:MSTeams|MicrosoftTeams"));
        Assert.Empty(Uninstall.AppxNamesFromMatch("Microsoft.WindowsNotepad"));
        Assert.Empty(Uninstall.AppxNamesFromMatch(null));
    }

    [Fact]
    public void AppxPackageMatches_UsesShortNameOrFullNamePrefix()
    {
        Assert.True(Uninstall.AppxPackageMatches("Microsoft.WindowsNotepad", "Microsoft.WindowsNotepad", null));
        Assert.False(Uninstall.AppxPackageMatches("Microsoft.WindowsNotepad", "Microsoft.WindowsCalculator", null));
        Assert.True(Uninstall.AppxPackageMatches("Microsoft.WindowsNotepad", null,
            "Microsoft.WindowsNotepad_11.2609.11.0_x64__8wekyb3d8bbwe"));
        Assert.False(Uninstall.AppxPackageMatches("Microsoft.WindowsNotepad", null,
            "Microsoft.WindowsNotepadPlus_11.2609.11.0_x64__8wekyb3d8bbwe"));
    }

    [Fact]
    public void StoreAppInstalled_RecognizesNotepadAndCalculatorDespiteAppxPrefixAndProtectedFlag()
    {
        // Как после Uninstall.List: Калькулятор помечен System (он в списке защищённых), Блокнот — нет.
        var removable = new[]
        {
            new InstalledApp
            {
                Name = "WindowsNotepad", Pkg = "Microsoft.WindowsNotepad",
                AppxName = "Microsoft.WindowsNotepad_11.2609.11.0_x64__8wekyb3d8bbwe"
            },
            new InstalledApp
            {
                Name = "WindowsCalculator", Pkg = "Microsoft.WindowsCalculator", System = true,
                AppxName = "Microsoft.WindowsCalculator_11.2607.0.0_x64__8wekyb3d8bbwe"
            }
        };
        var notepad = new AppItem { name = "Блокнот", match = "appx:Microsoft.WindowsNotepad" };
        var calculator = new AppItem { name = "Калькулятор", match = "appx:Microsoft.WindowsCalculator" };
        var news = new AppItem { name = "Новости", match = "appx:Microsoft.BingNews" };

        Assert.True(Uninstall.StoreAppInstalled(notepad, removable));
        Assert.True(Uninstall.StoreAppInstalled(calculator, removable));
        Assert.False(Uninstall.StoreAppInstalled(news, removable));
        Assert.False(Uninstall.StoreAppInstalled(new AppItem { name = "Notepad Plus", match = "appx:Microsoft.WindowsNotepadPlus" }, removable));
    }

    [Fact]
    public void StoreAppInstalled_PrefersFullPackageListSoNonRemovableStoreAppsAreNotCalledDeleted()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft.WindowsCalculator",
            "Microsoft.WindowsStore"
        };
        var calculator = new AppItem { name = "Калькулятор", match = "appx:Microsoft.WindowsCalculator" };
        var news = new AppItem { name = "Новости", match = "appx:Microsoft.BingNews" };

        // Uninstall.List не отдаёт неудаляемые/защищённые пакеты, но они установлены.
        Assert.True(Uninstall.StoreAppInstalled(calculator, Array.Empty<InstalledApp>(), known));
        Assert.False(Uninstall.StoreAppInstalled(news, Array.Empty<InstalledApp>(), known));
    }

    [Fact]
    public void StoreAppInstalled_WithoutShortNameStillMatchesFullPackageName()
    {
        var legacy = new[]
        {
            new InstalledApp
            {
                Name = "WindowsNotepad", Pkg = null,
                AppxName = "Microsoft.WindowsNotepad_11.2609.11.0_x64__8wekyb3d8bbwe"
            }
        };

        Assert.True(Uninstall.StoreAppInstalled(new AppItem { match = "appx:Microsoft.WindowsNotepad" }, legacy));
        Assert.False(Uninstall.StoreAppInstalled(new AppItem { match = "appx:Microsoft.WindowsTerminal" }, legacy));
    }

    [Fact]
    public void BuiltinInstalled_UsesFullListWhenRemovableListWasFiltered()
    {
        var xbox = Uninstall.Builtin.First(b => b.Pkgs.Contains("Microsoft.GamingApp"));
        var known = new[] { "Microsoft.GamingApp" };

        Assert.False(Uninstall.BuiltinInstalled(xbox, Array.Empty<InstalledApp>()));
        Assert.True(Uninstall.BuiltinInstalled(xbox, Array.Empty<InstalledApp>(), known));
    }

    [Fact]
    public void EdgeAndOneDriveCanBeReturnedWithOfficialWingetIds()
    {
        var edge = Uninstall.Builtin.Single(b => b.TweakId == "edge_remove");
        var oneDrive = Uninstall.Builtin.Single(b => b.TweakId == "onedrive");

        Assert.Equal("Microsoft.Edge", edge.RestoreWingetId);
        Assert.Equal("Microsoft.OneDrive", oneDrive.RestoreWingetId);
        Assert.True(Apps.IsWingetId(edge.RestoreWingetId));
        Assert.True(Apps.IsWingetId(oneDrive.RestoreWingetId));
        Assert.All(Uninstall.Builtin.Where(b => b.RestoreWingetId != null),
            b => Assert.False(string.IsNullOrWhiteSpace(b.TweakId)));
    }

    [Fact]
    public void RemovedBuiltinAppsHaveWellFormedIconSources()
    {
        var edge = Uninstall.Builtin.Single(b => b.TweakId == "edge_remove");
        var oneDrive = Uninstall.Builtin.Single(b => b.TweakId == "onedrive");

        Assert.Equal("https://www.microsoft.com/edge", edge.IconUrl);
        Assert.Equal("9WZDNCRFJ1P3", oneDrive.IconStoreId);
        Assert.All(Uninstall.Builtin.Where(b => b.IconStoreId != null),
            b => Assert.Matches("^[A-Z0-9]{12}$", b.IconStoreId));
        Assert.All(Uninstall.Builtin.Where(b => b.IconUrl != null),
            b => Assert.True(Uri.TryCreate(b.IconUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps));

        // У встроенных приложений вне каталога Store нет StoreApp-строки, поэтому значок для удалённой строки
        // должен браться из их собственных метаданных.
        var storeApps = Apps.Load().Where(a => a.tab == "store").ToList();
        var matched = new HashSet<BuiltinApp>();
        foreach (var app in storeApps)
        {
            var b = Uninstall.Builtin.FirstOrDefault(x => !matched.Contains(x) && (
                (!string.IsNullOrWhiteSpace(app.match) && x.Pkgs.Any(p => p.Contains(app.match, StringComparison.OrdinalIgnoreCase) || app.match.Contains(p, StringComparison.OrdinalIgnoreCase))) ||
                string.Equals(x.Name, app.name, StringComparison.OrdinalIgnoreCase)));
            if (b != null) matched.Add(b);
        }
        Assert.All(Uninstall.Builtin.Where(b => !matched.Contains(b)),
            b => Assert.True(!string.IsNullOrWhiteSpace(b.IconStoreId) || !string.IsNullOrWhiteSpace(b.IconUrl), $"Нет источника значка: {b.Name}"));
    }

    [Fact]
    public void EveryStoreCatalogAppHasSourceForItsIcon()
    {
        var storeApps = Apps.Load().Where(a => a.tab == "store").ToList();
        Assert.NotEmpty(storeApps);
        // AppIcon загружает значок из Microsoft Store по winget-Id; без url загрузчик не запустится.
        Assert.All(storeApps, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(a.winget));
            Assert.True(Uri.TryCreate(a.url, UriKind.Absolute, out var uri) && uri.Scheme == "ms-windows-store");
        });
    }

    [Fact]
    public void StorePageIconUriFromHtml_ReadsOpenGraphImageAndDecodesIt()
    {
        const string page = "<html><head><meta content=\"https://images-eds-ssl.xboxlive.com/image?url=abc&amp;format=source\" property=\"og:image\"></head></html>";
        Assert.Equal("https://images-eds-ssl.xboxlive.com/image?url=abc&format=source", Apps.StorePageIconUriFromHtml(page));
        Assert.Null(Apps.StorePageIconUriFromHtml("<html><head><title>No image</title></head></html>"));
        Assert.Null(Apps.StorePageIconUriFromHtml("<meta property=\"og:image\" content=\"http://insecure.example/icon.png\">"));
        Assert.Null(Apps.StorePageIconUriFromHtml(null));
    }
}
