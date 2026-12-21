// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Regression tests for Apps, Builtin apps, Runtime, and Uninstall fixes (#8, #22, #23, #24, #37).
/// </summary>
public class AppsUninstallFixTests
{
    // ---------- #8: non-admin install (InstallWingetIds vs InstallApps) ----------

    [Fact]
    public void NonAdminInstall_CatalogAppUsesInstallApps()
    {
        var catalog = new[]
        {
            new AppItem { name = "Google Chrome", winget = "Google.Chrome" },
            new AppItem { name = "Spotify", loader = "spotify" },
            new AppItem { name = "Visual C++ 2015–2022", winget = "Microsoft.VCRedist.2015+.x64;Microsoft.VCRedist.2015+.x86" }
        };

        var chromeJob = Apps.BuildNonAdminInstallJob(new AppItem { name = "Google Chrome", winget = "Google.Chrome" }, catalog);
        Assert.Equal(new[] { "Google Chrome" }, chromeJob.InstallApps);
        Assert.Empty(chromeJob.InstallWingetIds);

        var spotifyJob = Apps.BuildNonAdminInstallJob(new AppItem { name = "Spotify", loader = "spotify" }, catalog);
        Assert.Equal(new[] { "Spotify" }, spotifyJob.InstallApps);
        Assert.Empty(spotifyJob.InstallWingetIds);

        var vcJob = Apps.BuildNonAdminInstallJob(catalog[2], catalog);
        Assert.Equal(new[] { "Visual C++ 2015–2022" }, vcJob.InstallApps);
        Assert.Empty(vcJob.InstallWingetIds);
    }

    [Fact]
    public void NonAdminInstall_SearchOrTopicAppNotInCatalogUsesInstallWingetIds()
    {
        var catalog = new[]
        {
            new AppItem { name = "Google Chrome", winget = "Google.Chrome" }
        };

        var zoomJob = Apps.BuildNonAdminInstallJob(new AppItem { name = "Zoom", winget = "Zoom.Zoom" }, catalog);
        Assert.Empty(zoomJob.InstallApps);
        Assert.Equal(new[] { "Zoom.Zoom" }, zoomJob.InstallWingetIds);

        var sameNameDifferentId = Apps.BuildNonAdminInstallJob(new AppItem { name = "Google Chrome", winget = "Google.Chrome.Beta" }, catalog);
        Assert.Empty(sameNameDifferentId.InstallApps);
        Assert.Equal(new[] { "Google.Chrome.Beta" }, sameNameDifferentId.InstallWingetIds);
    }

    // ---------- #8: non-admin multi-package builtin uninstall ----------

    [Fact]
    public void NonAdminBuiltinUninstall_SendsAllPackagesViaUninstallAppxPackages()
    {
        var xbox = Uninstall.Builtin.First(b => b.Name == "Xbox");
        var teams = Uninstall.Builtin.First(b => b.Name == "Teams");
        var edge = Uninstall.Builtin.First(b => b.TweakId == "edge_remove");

        var job = Uninstall.BuildRemoveBuiltinJob(
            new[] { xbox, teams, edge },
            tweakId => tweakId == "edge_remove");

        Assert.True(job.RestorePoint);
        Assert.Equal(new[] { "edge_remove" }, job.Apply);
        Assert.Empty(job.UninstallApps);
        Assert.Contains("Microsoft.GamingApp", job.UninstallAppxPackages);
        Assert.Contains("Microsoft.XboxApp", job.UninstallAppxPackages);
        Assert.Contains("MicrosoftTeams", job.UninstallAppxPackages);
        Assert.Contains("MSTeams", job.UninstallAppxPackages);
    }

    // ---------- #22: runtime missing count when winget is absent ----------

    [Fact]
    public void RuntimeSummary_CountsMissingRecommendedEvenWithoutWinget()
    {
        var runtime = new[]
        {
            new AppItem { name = "DirectX", tab = "runtime", rec = true, winget = "Microsoft.DirectX" },
            new AppItem { name = "VC++ 2015–2022", tab = "runtime", rec = true, winget = "Microsoft.VCRedist.2015+.x64" },
            new AppItem { name = "Java 21", tab = "runtime", rec = false, winget = "EclipseAdoptium.Temurin.21.JRE" }
        };
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DirectX" };

        var noWinget = Apps.SummarizeRuntime(runtime, installed, wingetOk: false);
        Assert.Equal(1, noWinget.MissingRecommended);
        Assert.False(noWinget.CanAutoInstall);
        Assert.False(noWinget.ButtonEnabled);
        Assert.Equal("Установка недоступна", noWinget.ButtonText);
        Assert.Contains("Не хватает 1 компонента", noWinget.NoteText);
        Assert.Contains("winget", noWinget.NoteText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Всё нужное уже установлено", noWinget.NoteText);

        var withWinget = Apps.SummarizeRuntime(runtime, installed, wingetOk: true);
        Assert.Equal(1, withWinget.MissingRecommended);
        Assert.True(withWinget.CanAutoInstall);
        Assert.True(withWinget.ButtonEnabled);
        Assert.Equal("Установить рекомендованные", withWinget.ButtonText);
    }

    [Fact]
    public void RuntimeSummary_ReportsAllInstalledOnlyWhenZeroMissing()
    {
        var runtime = new[]
        {
            new AppItem { name = "DirectX", tab = "runtime", rec = true, winget = "Microsoft.DirectX" }
        };
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "DirectX" };

        var summary = Apps.SummarizeRuntime(runtime, installed, wingetOk: false);
        Assert.Equal(0, summary.MissingRecommended);
        Assert.False(summary.ButtonEnabled);
        Assert.Equal("Рекомендованные установлены", summary.ButtonText);
        Assert.Equal("Все рекомендованные компоненты уже установлены.", summary.NoteText);
    }

    [Theory]
    [InlineData(1, "Не хватает 1 компонента.")]
    [InlineData(2, "Не хватает 2 компонентов.")]
    [InlineData(5, "Не хватает 5 компонентов.")]
    [InlineData(11, "Не хватает 11 компонентов.")]
    [InlineData(21, "Не хватает 21 компонента.")]
    public void RuntimeSummaryCount_FormatsRussianPluralization(int count, string expectedPrefix)
    {
        var summary = Apps.SummarizeRuntimeCount(count, wingetOk: true);
        Assert.StartsWith(expectedPrefix, summary.NoteText);
    }

    // ---------- #23: admin uninstall confirmation & registry fallback ----------

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public void IsUninstallConfirmed_RequiresOkAndNotStillInstalled(bool uninstallOk, bool stillInstalled, bool expected) =>
        Assert.Equal(expected, Apps.IsUninstallConfirmed(uninstallOk, stillInstalled));

    [Fact]
    public void UninstallRegistryMatches_UsesNameMatchesAndExtraDetect()
    {
        var java8 = new AppItem { name = "Java 8", winget = "EclipseAdoptium.Temurin.8.JRE", match = "with Hotspot 8." };
        Assert.True(Apps.UninstallRegistryMatches(java8, "Eclipse Temurin JRE with Hotspot 8.0.402"));
        Assert.True(Apps.UninstallRegistryMatches(java8, "Java 8 Update 401"));
        Assert.False(Apps.UninstallRegistryMatches(java8, "JavaScript Runtime"));

        var physx = new AppItem { name = "NVIDIA PhysX", winget = "Nvidia.PhysX", match = "NVIDIA PhysX" };
        Assert.True(Apps.UninstallRegistryMatches(physx, "NVIDIA® PhysX™ System Software"));
        Assert.True(Apps.UninstallRegistryMatches(physx, "NVIDIA Системное программное обеспечение PhysX"));
        Assert.False(Apps.UninstallRegistryMatches(physx, "NVIDIA Graphics Driver 566.36"));

        var git = new AppItem { name = "Git", winget = "Git.Git", match = "Git" };
        Assert.True(Apps.UninstallRegistryMatches(git, "Git"));
        Assert.True(Apps.UninstallRegistryMatches(git, "Git 2.44.0"));
        Assert.False(Apps.UninstallRegistryMatches(git, "GitHub Desktop"));

        var versioned = new AppItem { name = "App", match = "App", detectVersion = "2.0.0" };
        Assert.True(Apps.UninstallRegistryMatches(versioned, "App 2", "2.0.0"));
        Assert.False(Apps.UninstallRegistryMatches(versioned, "App 1", "1.0.0"));
    }

    // ---------- #24: Appx cache invalidation on removal ----------

    [Fact]
    public void ConfirmAppxRemoval_InvalidatesCacheOnlyWhenRemovalConfirmed()
    {
        int invalidations = 0;

        var ok = Uninstall.ConfirmAppxRemoval(false, () => invalidations++);
        Assert.True(ok.Ok);
        Assert.Equal(1, invalidations);

        var stillPresent = Uninstall.ConfirmAppxRemoval(true, () => invalidations++);
        Assert.False(stillPresent.Ok);
        Assert.Equal(1, invalidations);

        var unknown = Uninstall.ConfirmAppxRemoval(null, () => invalidations++);
        Assert.False(unknown.Ok);
        Assert.Equal(1, invalidations);
    }

    [Fact]
    public void RemoveBuiltinPackages_InvalidatesCacheWhenAnyPackageRemoved()
    {
        var pkgs = new[]
        {
            new InstalledApp { Name = "Xbox", AppxName = "Microsoft.GamingApp_1.0", Pkg = "Microsoft.GamingApp" },
            new InstalledApp { Name = "Xbox", AppxName = "Microsoft.XboxApp_1.0", Pkg = "Microsoft.XboxApp" }
        };

        int invalidations = 0;
        var partial = Uninstall.RemoveBuiltinPackages(
            pkgs,
            a => a.Pkg == "Microsoft.GamingApp" ? (true, null) : (false, "fail"),
            () => invalidations++);
        Assert.False(partial.Ok);
        Assert.Equal("fail", partial.Error);
        Assert.Equal(1, invalidations);

        var none = Uninstall.RemoveBuiltinPackages(pkgs, _ => (false, "fail"), () => invalidations++);
        Assert.False(none.Ok);
        Assert.Equal(1, invalidations);

        var all = Uninstall.RemoveBuiltinPackages(pkgs, _ => (true, null), () => invalidations++);
        Assert.True(all.Ok);
        Assert.Null(all.Error);
        Assert.Equal(2, invalidations);
    }

    // ---------- #37: RunningFor process enumeration ----------

    [Fact]
    public void RunningFor_ReturnsEmptyForNonexistentAppWithoutThrowing()
    {
        var list = Uninstall.RunningFor("merno-nonexistent-app-xyz-999");
        Assert.Empty(list);
    }
}
