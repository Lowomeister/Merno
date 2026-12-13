// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Unit tests for DLL-to-runtime resolution, case-insensitive search matching,
/// filter predicates, and catalog integrity against Assets/apps.json.
/// </summary>
public class DllDiagnosticsTests
{
    private static List<AppItem> RuntimeCatalog() =>
        Apps.Load().Where(a => a.tab == "runtime").ToList();

    [Theory]
    [InlineData("MSVCP140.dll", "Visual C++ 2015–2022")]
    [InlineData("msvcp140", "Visual C++ 2015–2022")]
    [InlineData("VCRUNTIME140.dll", "Visual C++ 2015–2022")]
    [InlineData("VCRUNTIME140_1.dll", "Visual C++ 2015–2022")]
    [InlineData("vcruntime140_1", "Visual C++ 2015–2022")]
    [InlineData("CONCRT140.dll", "Visual C++ 2015–2022")]
    [InlineData("MSVCR120.dll", "Visual C++ 2013")]
    [InlineData("msvcp120.dll", "Visual C++ 2013")]
    [InlineData("MSVCR110.dll", "Visual C++ 2012")]
    [InlineData("MSVCP100.dll", "Visual C++ 2010")]
    [InlineData("MSVCR90.dll", "Visual C++ 2008")]
    [InlineData("MSVCR80.dll", "Visual C++ 2005")]
    [InlineData("d3dx9_43.dll", "DirectX (старые компоненты)")]
    [InlineData("d3dx9_29.dll", "DirectX (старые компоненты)")]
    [InlineData("D3DX11_43.DLL", "DirectX (старые компоненты)")]
    [InlineData("XINPUT1_3.dll", "DirectX (старые компоненты)")]
    [InlineData("D3DCompiler_43.dll", "DirectX (старые компоненты)")]
    [InlineData("XAudio2_7.dll", "DirectX (старые компоненты)")]
    [InlineData("PhysXLoader.dll", "NVIDIA PhysX")]
    [InlineData("physxloader", "NVIDIA PhysX")]
    [InlineData("hostfxr.dll", ".NET Desktop Runtime 8")]
    [InlineData("hostfxr", ".NET Desktop Runtime 8")]
    [InlineData(".NET Desktop Runtime", ".NET Desktop Runtime 8")]
    [InlineData("WebView2Loader.dll", "Microsoft Edge WebView2")]
    [InlineData("Microsoft.Xna.Framework.dll", "XNA Framework 4.0")]
    public void ResolveRuntimeName_MapsKnownDllsToExactCatalogNames(string query, string expectedName)
    {
        string resolved = DllDiagnostics.ResolveRuntimeName(query);
        Assert.Equal(expectedName, resolved);

        var catalog = RuntimeCatalog();
        var item = DllDiagnostics.ResolveRuntime(query, catalog);
        Assert.NotNull(item);
        Assert.Equal(expectedName, item.name);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\MSVCP140.dll", "Visual C++ 2015–2022")]
    [InlineData("Не удается продолжить выполнение кода, поскольку система не обнаружила VCRUNTIME140_1.dll.", "Visual C++ 2015–2022")]
    [InlineData("The code execution cannot proceed because d3dx9_43.dll was not found.", "DirectX (старые компоненты)")]
    [InlineData("Ошибка запуска: «MSVCR120.dll» не найден", "Visual C++ 2013")]
    [InlineData("A fatal error occurred. The required library hostfxr.dll could not be found.", ".NET Desktop Runtime 8")]
    public void ResolveRuntimeName_ExtractsDllFromPathsAndErrorMessages(string message, string expectedName)
    {
        Assert.Equal(expectedName, DllDiagnostics.ResolveRuntimeName(message));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("kernel32.dll")]
    [InlineData("totally_unknown_999.dll")]
    public void ResolveRuntimeName_ReturnsNullForUnknownOrEmptyQueries(string query)
    {
        Assert.Null(DllDiagnostics.ResolveRuntimeName(query));
        Assert.Null(DllDiagnostics.ResolveRuntime(query, RuntimeCatalog()));
    }

    [Theory]
    [InlineData("msvcp140", "Visual C++ 2015–2022")]
    [InlineData("MSVCP140.DLL", "Visual C++ 2015–2022")]
    [InlineData("vcruntime140", "Visual C++ 2015–2022")]
    [InlineData("msvcr120", "Visual C++ 2013")]
    [InlineData("d3dx9", "DirectX (старые компоненты)")]
    [InlineData("d3dx11_43", "DirectX (старые компоненты)")]
    [InlineData("xinput1_3", "DirectX (старые компоненты)")]
    [InlineData("physxloader", "NVIDIA PhysX")]
    [InlineData("Visual C++ 2015-2022", "Visual C++ 2015–2022")]
    public void SearchMatch_FindsExactTargetRuntimeWithoutFalsePositives(string query, string expectedName)
    {
        var catalog = RuntimeCatalog();
        var matches = catalog.Where(a => DllDiagnostics.SearchMatch(a, query)).Select(a => a.name).ToList();

        Assert.Single(matches);
        Assert.Equal(expectedName, matches[0]);
    }

    [Fact]
    public void SearchMatch_HostfxrFindsDotNetDesktopRuntimesOnly()
    {
        var catalog = RuntimeCatalog();
        var matches = catalog.Where(a => DllDiagnostics.SearchMatch(a, "hostfxr.dll")).Select(a => a.name).ToList();

        Assert.NotEmpty(matches);
        Assert.Contains(".NET Desktop Runtime 8", matches);
        Assert.All(matches, name => Assert.StartsWith(".NET Desktop Runtime", name));
    }

    [Fact]
    public void SearchMatch_PastedWindowsErrorMatchesTargetRuntime()
    {
        var catalog = RuntimeCatalog();
        const string errorText = "Не удается продолжить выполнение кода, поскольку система не обнаружила MSVCP140.dll";
        var matches = catalog.Where(a => DllDiagnostics.SearchMatch(a, errorText)).Select(a => a.name).ToList();

        Assert.Single(matches);
        Assert.Equal("Visual C++ 2015–2022", matches[0]);
    }

    [Fact]
    public void SearchMatch_HandlesEmptyQueryNullItemAndUnknownQuery()
    {
        var catalog = RuntimeCatalog();
        Assert.NotEmpty(catalog);

        Assert.False(DllDiagnostics.SearchMatch(null, "msvcp140"));
        Assert.All(catalog, item => Assert.True(DllDiagnostics.SearchMatch(item, "")));
        Assert.All(catalog, item => Assert.True(DllDiagnostics.SearchMatch(item, "   ")));
        Assert.DoesNotContain(catalog, item => DllDiagnostics.SearchMatch(item, "nonexistent_dll_xyz_999.dll"));
    }

    [Fact]
    public void MatchesFilter_CombinesInstallStateAndQuery()
    {
        var vc2015 = RuntimeCatalog().Single(a => a.name == "Visual C++ 2015–2022");

        Assert.True(DllDiagnostics.MatchesFilter(vc2015, isInstalled: true, RuntimeFilterMode.All, "msvcp140"));
        Assert.True(DllDiagnostics.MatchesFilter(vc2015, isInstalled: true, RuntimeFilterMode.Installed, "msvcp140"));
        Assert.False(DllDiagnostics.MatchesFilter(vc2015, isInstalled: true, RuntimeFilterMode.Missing, "msvcp140"));

        Assert.True(DllDiagnostics.MatchesFilter(vc2015, isInstalled: false, RuntimeFilterMode.All, "msvcp140"));
        Assert.False(DllDiagnostics.MatchesFilter(vc2015, isInstalled: false, RuntimeFilterMode.Installed, "msvcp140"));
        Assert.True(DllDiagnostics.MatchesFilter(vc2015, isInstalled: false, RuntimeFilterMode.Missing, "msvcp140"));

        Assert.False(DllDiagnostics.MatchesFilter(vc2015, isInstalled: false, RuntimeFilterMode.Missing, "d3dx9"));
        Assert.False(DllDiagnostics.MatchesFilter(null, isInstalled: false, RuntimeFilterMode.All, ""));
    }

    [Fact]
    public void CommonErrors_EveryHintMatchesRealRuntimeEntryInAppsJson()
    {
        var catalog = RuntimeCatalog();
        Assert.NotEmpty(catalog);

        var hints = DllDiagnostics.CommonErrors();
        Assert.InRange(hints.Count, 3, 4);
        Assert.Equal(hints.Count, hints.Select(h => h.TargetAppName).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (var hint in hints)
        {
            Assert.False(string.IsNullOrWhiteSpace(hint.ErrorLabel));
            Assert.False(string.IsNullOrWhiteSpace(hint.Summary));
            Assert.False(string.IsNullOrWhiteSpace(hint.TargetAppName));
            Assert.False(string.IsNullOrWhiteSpace(hint.TargetWinget));
            Assert.False(string.IsNullOrWhiteSpace(hint.ExampleQuery));

            var target = catalog.FirstOrDefault(a => string.Equals(a.name, hint.TargetAppName, StringComparison.Ordinal));
            Assert.NotNull(target);
            Assert.Equal(hint.TargetWinget, target.winget);
            Assert.Equal("runtime", target.tab);

            Assert.Equal(hint.TargetAppName, DllDiagnostics.ResolveRuntimeName(hint.ExampleQuery));
            Assert.True(DllDiagnostics.SearchMatch(target, hint.ExampleQuery));
        }
    }

    [Fact]
    public void DllsFor_ReturnsNonEmptyListForKnownRuntimes()
    {
        var catalog = RuntimeCatalog();
        var vc2015 = catalog.Single(a => a.name == "Visual C++ 2015–2022");
        var dx = catalog.Single(a => a.name == "DirectX (старые компоненты)");

        Assert.Contains("MSVCP140.dll", DllDiagnostics.DllsFor(vc2015));
        Assert.Contains("VCRUNTIME140_1.dll", DllDiagnostics.DllsFor(vc2015));
        Assert.Contains("d3dx9_43.dll", DllDiagnostics.DllsFor(dx));
        Assert.Contains("XINPUT1_3.dll", DllDiagnostics.DllsFor(dx));
        Assert.Empty(DllDiagnostics.DllsFor(null));
    }
}
