# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright © 2026 Merno contributors
# Generates Themes/Teal.xaml from Themes/Dark.xaml and the "teal" palette in Core/Theme.cs.
# Writes the output file only when its content actually changes so incremental builds keep git clean.

[CmdletBinding()]
param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [string]$StampPath = ''
)

$ErrorActionPreference = 'Stop'

$themeCsPath = Join-Path $Root 'Core\Theme.cs'
$darkPath = Join-Path $Root 'Themes\Dark.xaml'
$tealPath = Join-Path $Root 'Themes\Teal.xaml'

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$themeCs = [System.IO.File]::ReadAllText($themeCsPath, $utf8NoBom)
$darkXaml = [System.IO.File]::ReadAllText($darkPath, $utf8NoBom)

# 1. Parse Keep set from Core/Theme.cs
$keepMatch = [regex]::Match($themeCs, 'HashSet<uint>\s+Keep\s*=\s*new\(\)\s*\{\s*(?<vals>[^}]+)\}')
if (-not $keepMatch.Success) {
    throw "Could not parse Theme.Keep in $themeCsPath"
}
$keep = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($m in [regex]::Matches($keepMatch.Groups['vals'].Value, '0x([0-9A-Fa-f]{6})')) {
    [void]$keep.Add($m.Groups[1].Value.ToUpperInvariant())
}

# 2. Parse ThemePalette.TryMap switch arms: 0xRRGGBB => PropertyName
$tryMapMatch = [regex]::Match($themeCs, 'TryMap\([^)]*\)\s*\{(?<body>.*?)\n\s*\}', [System.Text.RegularExpressions.RegexOptions]::Singleline)
if (-not $tryMapMatch.Success) {
    throw "Could not parse ThemePalette.TryMap in $themeCsPath"
}
$sourceRgbToProp = @{}
foreach ($m in [regex]::Matches($tryMapMatch.Groups['body'].Value, '0x([0-9A-Fa-f]{6})\s*=>\s*([A-Za-z0-9_]+)')) {
    $sourceRgbToProp[$m.Groups[1].Value.ToUpperInvariant()] = $m.Groups[2].Value
}
if ($sourceRgbToProp.Count -eq 0) {
    throw "No color mappings found in ThemePalette.TryMap in $themeCsPath"
}

# 3. Parse "teal" theme block and its Palette = new(...)
$tealBlockMatch = [regex]::Match(
    $themeCs,
    'Id\s*=\s*"teal"(?<block>.*?)Palette\s*=\s*new\s*\((?<palette>(?:[^()]|\([^()]*\))*)\)',
    [System.Text.RegularExpressions.RegexOptions]::Singleline)
if (-not $tealBlockMatch.Success) {
    throw "Could not parse teal theme Palette in $themeCsPath"
}
if ($tealBlockMatch.Groups['block'].Value -match 'GlowAccent\s*=\s*true') {
    throw "teal theme has GlowAccent = true; Themes/Teal.xaml expects PrimaryGlow = null."
}

$propToTargetRgb = @{}
foreach ($m in [regex]::Matches($tealBlockMatch.Groups['palette'].Value, '([A-Za-z0-9_]+)\s*:\s*Rgb\(\s*0x([0-9A-Fa-f]{6})\s*\)')) {
    $propToTargetRgb[$m.Groups[1].Value] = $m.Groups[2].Value.ToUpperInvariant()
}

$rgbMap = @{}
foreach ($kv in $sourceRgbToProp.GetEnumerator()) {
    $srcRgb = $kv.Key
    $prop = $kv.Value
    if ($keep.Contains($srcRgb)) { continue }
    if (-not $propToTargetRgb.ContainsKey($prop)) {
        throw "Teal Palette in $themeCsPath is missing property '$prop' referenced by TryMap."
    }
    $rgbMap[$srcRgb] = $propToTargetRgb[$prop]
}

# 4. Map hex colors identically to Theme.Get("teal").MapXaml(...)
$hexRegex = [regex]::new('#(?<a>[0-9A-Fa-f]{2})?(?<rgb>[0-9A-Fa-f]{6})(?![0-9A-Fa-f])')
$tealXaml = $hexRegex.Replace($darkXaml, [System.Text.RegularExpressions.MatchEvaluator]{
    param($m)
    $rgb = $m.Groups['rgb'].Value.ToUpperInvariant()
    if (-not $keep.Contains($rgb) -and $rgbMap.ContainsKey($rgb)) {
        $rgb = $rgbMap[$rgb]
    }
    if ($m.Groups['a'].Success) {
        return '#' + $m.Groups['a'].Value.ToUpperInvariant() + $rgb
    }
    return '#' + $rgb
})

# 5. Write only if missing or content changed
$writeOutput = $true
if ([System.IO.File]::Exists($tealPath)) {
    $existing = [System.IO.File]::ReadAllText($tealPath, $utf8NoBom)
    if ([string]::Equals($existing, $tealXaml, [System.StringComparison]::Ordinal)) {
        $writeOutput = $false
    }
}

if ($writeOutput) {
    [System.IO.File]::WriteAllText($tealPath, $tealXaml, $utf8NoBom)
}

if (-not [string]::IsNullOrWhiteSpace($StampPath)) {
    $stampDir = Split-Path -Parent $StampPath
    if (-not [string]::IsNullOrWhiteSpace($stampDir) -and -not (Test-Path $stampDir)) {
        [void](New-Item -ItemType Directory -Path $stampDir -Force)
    }
    [System.IO.File]::WriteAllText($StampPath, 'ok', $utf8NoBom)
}
