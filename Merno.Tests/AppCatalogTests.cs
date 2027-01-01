// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class AppCatalogTests
{
    private static HashSet<string> Names(params string[] values) => new(values, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void VisibleApps_RespectsHardwareAndKeepsOtherTabsSeparate()
    {
        var any = new AppItem { name = "Any" };
        var desktop = new AppItem { name = "Desktop", desktopOnly = true };
        var heavy = new AppItem { name = "Heavy", minRam = 16 };
        AppItem[] catalog = [any, new() { tab = "runtime" }, desktop, new() { tab = "store" }, heavy];

        Assert.Equal(new[] { any, desktop, heavy }, AppCatalog.VisibleApps(catalog, null));
        Assert.Same(any, Assert.Single(AppCatalog.VisibleApps(catalog, new SysInfo { Laptop = true, RamGB = 8 })));
    }

    [Fact]
    public void Sections_PreserveFirstAppearanceAndCountInstalledNamesIgnoringCase()
    {
        AppItem[] catalog =
        [
            new() { name = "Z", category = "Tools" },
            new() { name = "B", category = "Audio" },
            new() { name = "A", category = "Tools" },
            new() { name = "C" }
        ];
        var groups = AppCatalog.Sections(catalog, Names("a", "missing"), 0).ToArray();
        Assert.Equal(new[] { "Tools", "Audio", "" }, groups.Select(g => g.Category));
        Assert.Equal(new[] { 1, 0, 0 }, groups.Select(g => g.InstalledCount));
        Assert.Equal(new[] { "Z", "A" }, groups[0].Rows.Select(r => r.App.name));
        Assert.True(groups[0].Rows[1].Installed);
    }

    [Theory]
    [InlineData(1, "a,B,c,D")]
    [InlineData(2, "D,c,B,a")]
    [InlineData(3, "B,D,a,c")]
    public void Sections_SortedViewsUseOneHeaderAndKeepOriginalList(int mode, string expected)
    {
        AppItem[] catalog = [new() { name = "D" }, new() { name = "c" }, new() { name = "B" }, new() { name = "a" }];
        var section = Assert.Single(AppCatalog.Sections(catalog, Names("b", "D"), mode));
        Assert.Null(section.Category);
        Assert.Equal(2, section.InstalledCount);
        Assert.Equal(expected, string.Join(",", section.Rows.Select(r => r.App.name)));
        Assert.Equal("D", catalog[0].name);
    }

    [Fact]
    public void Sections_EmptyCatalogOnlyShowsHeaderInSortedViews()
    {
        Assert.Empty(AppCatalog.Sections([], Names(), 0));
        Assert.Empty(Assert.Single(AppCatalog.Sections([], Names(), 1)).Rows);
    }

    [Fact]
    public void Search_FiltersByNameIdAndHardwareThenKeepsRankWithinTrustGroups()
    {
        var first = new AppItem { name = "Reader", winget = "Vendor.Reader" };
        var trusted = new AppItem { name = "Zoom", winget = "Vendor.Zoom", trusted = true };
        var second = new AppItem { name = "Audio", winget = "Vendor.Audio", trusted = true };
        var local = new AppItem { name = "Local" };
        AppItem[] hits =
        [
            first, new() { name = "Other", winget = "Yandex.Other" }, trusted,
            new() { name = "Duplicate", winget = "vendor.reader" }, local, second,
            new() { name = "Яндекс", winget = "Vendor.Search" }, new() { name = "local" },
            new() { name = "Desktop", desktopOnly = true }
        ];
        var visible = AppCatalog.WingetSearchResults(hits, new SysInfo { Laptop = true });
        Assert.Equal(new[] { trusted, second, first, local }, visible);
    }

    [Fact]
    public void BundleExport_NeverFallsBackToInstalledWhenSelectionLacksIds()
    {
        AppItem[] catalog = [new() { name = "Site" }, new() { name = "Tool", winget = "Vendor.Tool" }];
        var installed = Names("tool");
        Assert.Empty(AppCatalog.BundleIds(catalog, Names("Site"), installed));
        Assert.Equal("Vendor.Tool", Assert.Single(AppCatalog.BundleIds(catalog, Names(), installed)));
        Assert.Equal("Vendor.Tool", Assert.Single(AppCatalog.BundleIds(catalog, Names("Tool"), Names())));
    }

    [Fact]
    public void BundleImport_MatchesEachVisibleMultiPackageAppOnceByExactId()
    {
        AppItem[] catalog =
        [
            new() { name = "Suite", winget = "Vendor.Main; Vendor.Tools ;; " },
            new() { name = "Extra", winget = "Vendor.Tools2" },
            new() { name = "Site" }
        ];
        Assert.Equal("Suite", Assert.Single(AppCatalog.BundleMatches(catalog, ["vendor.TOOLS"])));
        Assert.Equal("Suite", Assert.Single(AppCatalog.BundleMatches(catalog, ["Vendor.Main", "Vendor.Tools"])));
        Assert.Empty(AppCatalog.BundleMatches(catalog, ["Vendor", "Vendor.Unknown"]));
        Assert.Empty(AppCatalog.BundleMatches(catalog, []));
    }
}
