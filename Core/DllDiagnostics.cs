// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.RegularExpressions;

namespace Merno.Core;

/// <summary>Filter mode for the Runtime ("Компоненты") screen.</summary>
public enum RuntimeFilterMode
{
    All = 0,
    Installed = 1,
    Missing = 2,
}

/// <summary>Quick-fix diagnostic hint mapping a common missing-DLL error to a runtime catalog component.</summary>
public sealed record DllErrorHint(
    string ErrorLabel,
    string Summary,
    string TargetAppName,
    string TargetWinget,
    string ExampleQuery);

/// <summary>
/// Truthful mapping of common Windows game/app missing-DLL errors to runtime components in Assets/apps.json.
/// Pure logic without WPF dependencies so it is fully unit-testable.
/// </summary>
public static class DllDiagnostics
{
    private sealed record RuntimeEntry(
        string AppName,
        string Winget,
        string[] Dlls,
        string[] Aliases,
        bool PrimaryResolve = true);

    private static readonly RuntimeEntry[] Catalog =
    {
        new(
            AppName: "Visual C++ 2015–2022",
            Winget: "Microsoft.VCRedist.2015+.x64;Microsoft.VCRedist.2015+.x86",
            Dlls: new[]
            {
                "MSVCP140.dll",
                "MSVCP140_1.dll",
                "MSVCP140_2.dll",
                "MSVCP140_ATOMIC_WAIT.dll",
                "MSVCP140_CODECVT_IDS.dll",
                "VCRUNTIME140.dll",
                "VCRUNTIME140_1.dll",
                "CONCRT140.dll",
                "VCCORLIB140.dll",
                "VCOMP140.dll",
                "MFC140.dll",
                "MFC140U.dll",
                "MFCM140.dll",
                "MFCM140U.dll",
            },
            Aliases: new[] { "vcredist 2015", "vcredist 2017", "vcredist 2019", "vcredist 2022", "vc++ 2015", "vc++ 2022" }),
        new(
            AppName: "Visual C++ 2013",
            Winget: "Microsoft.VCRedist.2013.x64;Microsoft.VCRedist.2013.x86",
            Dlls: new[]
            {
                "MSVCR120.dll",
                "MSVCP120.dll",
                "VCOMP120.dll",
                "MFC120.dll",
                "MFC120U.dll",
                "VCCORLIB120.dll",
            },
            Aliases: new[] { "vcredist 2013", "vc++ 2013" }),
        new(
            AppName: "Visual C++ 2012",
            Winget: "Microsoft.VCRedist.2012.x64;Microsoft.VCRedist.2012.x86",
            Dlls: new[]
            {
                "MSVCR110.dll",
                "MSVCP110.dll",
                "VCOMP110.dll",
                "MFC110.dll",
                "MFC110U.dll",
            },
            Aliases: new[] { "vcredist 2012", "vc++ 2012" }),
        new(
            AppName: "Visual C++ 2010",
            Winget: "Microsoft.VCRedist.2010.x64;Microsoft.VCRedist.2010.x86",
            Dlls: new[]
            {
                "MSVCR100.dll",
                "MSVCP100.dll",
                "VCOMP100.dll",
                "MFC100.dll",
                "MFC100U.dll",
                "ATL100.dll",
            },
            Aliases: new[] { "vcredist 2010", "vc++ 2010" }),
        new(
            AppName: "Visual C++ 2008",
            Winget: "Microsoft.VCRedist.2008.x64;Microsoft.VCRedist.2008.x86",
            Dlls: new[]
            {
                "MSVCR90.dll",
                "MSVCP90.dll",
                "VCOMP90.dll",
                "MFC90.dll",
                "MFC90U.dll",
                "ATL90.dll",
            },
            Aliases: new[] { "vcredist 2008", "vc++ 2008" }),
        new(
            AppName: "Visual C++ 2005",
            Winget: "Microsoft.VCRedist.2005.x64;Microsoft.VCRedist.2005.x86",
            Dlls: new[]
            {
                "MSVCR80.dll",
                "MSVCP80.dll",
                "VCOMP80.dll",
                "MFC80.dll",
                "MFC80U.dll",
                "ATL80.dll",
            },
            Aliases: new[] { "vcredist 2005", "vc++ 2005" }),
        new(
            AppName: "DirectX (старые компоненты)",
            Winget: "Microsoft.DirectX",
            Dlls: new[]
            {
                "d3dx9_43.dll",
                "d3dx9_42.dll",
                "d3dx9_41.dll",
                "d3dx9_40.dll",
                "d3dx9_39.dll",
                "d3dx9_38.dll",
                "d3dx9_36.dll",
                "d3dx9_35.dll",
                "d3dx9_34.dll",
                "d3dx9_33.dll",
                "d3dx9_32.dll",
                "d3dx9_31.dll",
                "d3dx9_30.dll",
                "d3dx9_27.dll",
                "d3dx9_26.dll",
                "d3dx9_25.dll",
                "d3dx9_24.dll",
                "d3dx10_43.dll",
                "d3dx10_42.dll",
                "d3dx10_41.dll",
                "d3dx10_40.dll",
                "d3dx10_39.dll",
                "d3dx11_43.dll",
                "d3dx11_42.dll",
                "D3DCompiler_43.dll",
                "D3DCompiler_42.dll",
                "D3DCompiler_41.dll",
                "XINPUT1_3.dll",
                "XINPUT1_2.dll",
                "XINPUT1_1.dll",
                "X3DAudio1_7.dll",
                "XAPOFX1_5.dll",
                "XAudio2_7.dll",
                "d3dcsx_43.dll",
            },
            Aliases: new[] { "directx 9", "directx 10", "directx 11", "dx9", "dx11", "xinput", "xaudio" }),
        new(
            AppName: "NVIDIA PhysX",
            Winget: "Nvidia.PhysX",
            Dlls: new[]
            {
                "PhysXLoader.dll",
                "PhysXLoader64.dll",
                "PhysXCore.dll",
                "PhysXDevice.dll",
                "PhysXDevice64.dll",
                "PhysXCooking.dll",
                "PhysXExtensions.dll",
            },
            Aliases: new[] { "physx" }),
        new(
            AppName: ".NET Desktop Runtime 8",
            Winget: "Microsoft.DotNet.DesktopRuntime.8",
            Dlls: new[]
            {
                "hostfxr.dll",
                "hostpolicy.dll",
                "coreclr.dll",
                "wpfgfx_cor3.dll",
                "PresentationNative_cor3.dll",
            },
            Aliases: new[] { ".net desktop runtime", "dotnet desktop runtime", ".net 8", "dotnet 8" }),
        new(
            AppName: ".NET Desktop Runtime 9",
            Winget: "Microsoft.DotNet.DesktopRuntime.9",
            Dlls: new[]
            {
                "hostfxr.dll",
                "hostpolicy.dll",
                "coreclr.dll",
                "wpfgfx_cor3.dll",
                "PresentationNative_cor3.dll",
            },
            Aliases: new[] { ".net 9", "dotnet 9" },
            PrimaryResolve: false),
        new(
            AppName: ".NET Desktop Runtime 10",
            Winget: "Microsoft.DotNet.DesktopRuntime.10",
            Dlls: new[]
            {
                "hostfxr.dll",
                "hostpolicy.dll",
                "coreclr.dll",
                "wpfgfx_cor3.dll",
                "PresentationNative_cor3.dll",
            },
            Aliases: new[] { ".net 10", "dotnet 10" },
            PrimaryResolve: false),
        new(
            AppName: "XNA Framework 4.0",
            Winget: "Microsoft.XNARedist",
            Dlls: new[]
            {
                "Microsoft.Xna.Framework.dll",
                "Microsoft.Xna.Framework.Game.dll",
                "Microsoft.Xna.Framework.Graphics.dll",
            },
            Aliases: new[] { "xna", "xnafx40" }),
        new(
            AppName: "Microsoft Edge WebView2",
            Winget: "Microsoft.EdgeWebView2Runtime",
            Dlls: new[]
            {
                "WebView2Loader.dll",
                "msedgewebview2.exe",
            },
            Aliases: new[] { "webview2" }),
        new(
            AppName: "Java 21",
            Winget: "EclipseAdoptium.Temurin.21.JRE",
            Dlls: new[] { "jvm.dll", "javaw.exe", "java.exe" },
            Aliases: new[] { "jre 21", "jdk 21" }),
        new(
            AppName: "Java 17",
            Winget: "EclipseAdoptium.Temurin.17.JRE",
            Dlls: new[] { "jvm.dll", "javaw.exe", "java.exe" },
            Aliases: new[] { "jre 17", "jdk 17" },
            PrimaryResolve: false),
        new(
            AppName: "Java 8",
            Winget: "EclipseAdoptium.Temurin.8.JRE",
            Dlls: new[] { "jvm.dll", "javaw.exe", "java.exe" },
            Aliases: new[] { "jre 8", "jdk 8" },
            PrimaryResolve: false),
        new(
            AppName: "Java 25",
            Winget: "EclipseAdoptium.Temurin.25.JRE",
            Dlls: new[] { "jvm.dll", "javaw.exe", "java.exe" },
            Aliases: new[] { "jre 25", "jdk 25" },
            PrimaryResolve: false),
    };

    private static readonly DllErrorHint[] TopCommonErrors =
    {
        new(
            ErrorLabel: "MSVCP140.dll / VCRUNTIME140.dll",
            Summary: "Большинство современных игр, OBS и лаунчеров",
            TargetAppName: "Visual C++ 2015–2022",
            TargetWinget: "Microsoft.VCRedist.2015+.x64;Microsoft.VCRedist.2015+.x86",
            ExampleQuery: "MSVCP140.dll"),
        new(
            ErrorLabel: "d3dx9_43.dll / XINPUT1_3.dll",
            Summary: "Старые игры на DirectX 9–11 и геймпады",
            TargetAppName: "DirectX (старые компоненты)",
            TargetWinget: "Microsoft.DirectX",
            ExampleQuery: "d3dx9_43.dll"),
        new(
            ErrorLabel: "MSVCR120.dll / MSVCP120.dll",
            Summary: "Игры и программы 2013–2016 годов",
            TargetAppName: "Visual C++ 2013",
            TargetWinget: "Microsoft.VCRedist.2013.x64;Microsoft.VCRedist.2013.x86",
            ExampleQuery: "MSVCR120.dll"),
        new(
            ErrorLabel: "hostfxr.dll / нужен .NET",
            Summary: "Программы и утилиты на C# / .NET",
            TargetAppName: ".NET Desktop Runtime 8",
            TargetWinget: "Microsoft.DotNet.DesktopRuntime.8",
            ExampleQuery: "hostfxr.dll"),
    };

    // DirectX legacy June 2010 redistributable covers d3dx9_24..43, d3dx10_33..43, d3dx11_42..43, xinput1_1..3, d3dcompiler_33..43.
    private static readonly Regex DirectXLegacyRegex = new(
        @"\b(?:d3dx9_(?:2[4-9]|3[0-9]|4[0-3])|d3dx10_(?:3[3-9]|4[0-3])|d3dx11_4[23]|d3dcompiler_(?:3[3-9]|4[0-3])|xinput1_[1-3]|xaudio2_[0-7]|x3daudio1_[0-7]|xapofx1_[0-5])(?:\.dll)?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DllFileNameRegex = new(
        @"[A-Za-z0-9_.-]+\.(?:dll|exe)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly char[] QuerySeparators = { ' ', '\t', ',', ';', '"', '\'', '«', '»', '(', ')', '[', ']' };

    /// <summary>Top 4 common Windows game/app missing-DLL error hints for the quick-fix card.</summary>
    public static IReadOnlyList<DllErrorHint> CommonErrors() => TopCommonErrors;

    /// <summary>Returns known DLL/runtime filenames associated with a runtime catalog item.</summary>
    public static IReadOnlyList<string> DllsFor(AppItem? item)
    {
        if (item == null) return Array.Empty<string>();
        var entry = FindEntry(item);
        return entry != null ? entry.Dlls : Array.Empty<string>();
    }

    /// <summary>
    /// Resolves a DLL filename, partial DLL name, or pasted error message to the exact catalog <see cref="AppItem.name"/>
    /// in Assets/apps.json. Returns <c>null</c> if the query does not identify a known runtime.
    /// </summary>
    public static string? ResolveRuntimeName(string? dllOrQuery)
    {
        if (string.IsNullOrWhiteSpace(dllOrQuery)) return null;
        string raw = dllOrQuery.Trim();
        string normalized = NormalizeDllToken(raw);

        // 1. Exact DLL name match (with or without .dll) across primary entries first.
        foreach (var entry in Catalog)
        {
            if (!entry.PrimaryResolve) continue;
            foreach (var dll in entry.Dlls)
                if (DllEquals(normalized, dll)) return entry.AppName;
        }

        // 2. Extract any explicit *.dll / *.exe tokens from a pasted Windows error message or file path.
        foreach (Match m in DllFileNameRegex.Matches(raw))
        {
            string token = NormalizeDllToken(m.Value);
            foreach (var entry in Catalog)
            {
                if (!entry.PrimaryResolve) continue;
                foreach (var dll in entry.Dlls)
                    if (DllEquals(token, dll)) return entry.AppName;
            }
            if (DirectXLegacyRegex.IsMatch(token))
                return "DirectX (старые компоненты)";
        }

        // 3. DirectX legacy versioned DLL pattern (e.g. d3dx9_29.dll or d3dx11_43).
        if (DirectXLegacyRegex.IsMatch(raw))
            return "DirectX (старые компоненты)";

        // 4. Exact/specific runtime name or alias match (check specific versions like .NET 9/10 before generic .NET).
        string rawDashes = NormalizeDashes(raw);
        foreach (var entry in Catalog.OrderByDescending(e => e.AppName.Length))
        {
            if (rawDashes.Equals(NormalizeDashes(entry.AppName), StringComparison.OrdinalIgnoreCase))
                return entry.AppName;
            foreach (var alias in entry.Aliases)
                if (rawDashes.Contains(NormalizeDashes(alias), StringComparison.OrdinalIgnoreCase))
                    return entry.AppName;
        }

        // 5. Partial DLL prefix match when user types a bare stem like "msvcp140", "vcruntime140", "d3dx9", "physxloader".
        if (normalized.Length >= 4 && !normalized.Contains(' '))
        {
            foreach (var entry in Catalog)
            {
                if (!entry.PrimaryResolve) continue;
                foreach (var dll in entry.Dlls)
                {
                    if (dll.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
                        return entry.AppName;
                }
            }
        }

        return null;
    }

    /// <summary>Resolves a DLL name or error message to the matching <see cref="AppItem"/> from a loaded catalog.</summary>
    public static AppItem? ResolveRuntime(string? dllOrQuery, IEnumerable<AppItem>? catalog)
    {
        if (catalog == null) return null;
        string? name = ResolveRuntimeName(dllOrQuery);
        if (string.IsNullOrEmpty(name)) return null;
        return catalog.FirstOrDefault(a => string.Equals(a.name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns <c>true</c> if <paramref name="item"/> matches a search query by component name, description,
    /// category, winget ID, alias, or any associated DLL filename (case-insensitive).
    /// </summary>
    public static bool SearchMatch(AppItem? item, string? query)
    {
        if (item == null) return false;
        if (string.IsNullOrWhiteSpace(query)) return true;

        string trimmed = query.Trim();
        var entry = FindEntry(item);

        // If the user pasted a full error message or file path that resolves to this component, match it directly.
        string? resolved = ResolveRuntimeName(trimmed);
        if (resolved != null && string.Equals(item.name, resolved, StringComparison.OrdinalIgnoreCase))
            return true;

        // Direct substring match against associated DLLs (handles "msvcp140", "d3dx9", "xinput1_3.dll", "hostfxr", etc.).
        string normalized = NormalizeDllToken(trimmed);
        if (entry != null && normalized.Length > 0 && MatchesDllList(entry.Dlls, normalized))
            return true;

        // Multi-word search: every token must appear in name, desc, category, winget, aliases, or associated DLLs.
        var tokens = trimmed.Split(QuerySeparators, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return true;

        foreach (string rawToken in tokens)
        {
            string token = NormalizeDllToken(rawToken);
            bool hit =
                Contains(item.name, rawToken) ||
                Contains(item.desc, rawToken) ||
                Contains(item.category, rawToken) ||
                Contains(item.winget, rawToken) ||
                (entry != null && (MatchesDllList(entry.Dlls, token) || entry.Aliases.Any(a => Contains(a, rawToken))));
            if (!hit) return false;
        }

        return true;
    }

    /// <summary>Combined filter predicate for Runtime ("Компоненты"): install state filter + search/DLL query.</summary>
    public static bool MatchesFilter(AppItem? item, bool isInstalled, RuntimeFilterMode mode, string? query)
    {
        if (item == null) return false;
        if (mode == RuntimeFilterMode.Installed && !isInstalled) return false;
        if (mode == RuntimeFilterMode.Missing && isInstalled) return false;
        return SearchMatch(item, query);
    }

    private static RuntimeEntry? FindEntry(AppItem item)
    {
        foreach (var entry in Catalog)
        {
            if (string.Equals(entry.AppName, item.name, StringComparison.OrdinalIgnoreCase))
                return entry;
            if (!string.IsNullOrEmpty(item.winget) && string.Equals(entry.Winget, item.winget, StringComparison.OrdinalIgnoreCase))
                return entry;
        }
        return null;
    }

    private static bool MatchesDllList(string[] dlls, string normalizedToken)
    {
        foreach (var dll in dlls)
        {
            if (dll.Contains(normalizedToken, StringComparison.OrdinalIgnoreCase))
                return true;
            string stem = StripDllExtension(dll);
            if (normalizedToken.Equals(stem, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool DllEquals(string normalizedInput, string catalogDll)
    {
        if (normalizedInput.Equals(catalogDll, StringComparison.OrdinalIgnoreCase))
            return true;
        string inputStem = StripDllExtension(normalizedInput);
        string catalogStem = StripDllExtension(catalogDll);
        return inputStem.Length > 0 && inputStem.Equals(catalogStem, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDllToken(string value)
    {
        string s = value.Trim().Trim('"', '\'', '«', '»', '.', ',', ';', ':');
        int slash = Math.Max(s.LastIndexOf('\\'), s.LastIndexOf('/'));
        if (slash >= 0 && slash < s.Length - 1)
            s = s[(slash + 1)..];
        return s.Trim();
    }

    private static string StripDllExtension(string name)
    {
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return name[..^4];
        return name;
    }

    private static string NormalizeDashes(string value) =>
        value.Replace('–', '-').Replace('—', '-');

    private static bool Contains(string? haystack, string needle) =>
        !string.IsNullOrEmpty(haystack) &&
        NormalizeDashes(haystack).Contains(NormalizeDashes(needle), StringComparison.OrdinalIgnoreCase);
}
