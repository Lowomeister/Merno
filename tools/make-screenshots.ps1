# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (c) 2026 Merno contributors
# Generates polished README screenshots and banner.png in docs/images/.
param(
    [switch]$Build,
    [string]$OutBin = "obj\showcase-bin",
    [string]$RawDir = "obj\shots-showcase",
    [string]$OutDir = "docs\images"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$exe = Join-Path $root "$OutBin\Merno.exe"
if ($Build -or -not (Test-Path $exe)) {
    Write-Host "Building Merno.exe (Release) to $OutBin..."
    dotnet build Merno.csproj -c Release -r win-x64 --no-restore -o (Join-Path $root $OutBin)
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
}

if (-not (Test-Path $exe)) {
    throw "Merno.exe not found at $exe."
}

$rawPath = Join-Path $root $RawDir
if (Test-Path $rawPath) { Remove-Item -Recurse -Force $rawPath }
New-Item -ItemType Directory -Force -Path $rawPath | Out-Null

Write-Host "Capturing showcase shots via Merno.exe --shot showcase (brand teal theme)..."
$env:MERNO_SHOT_THEME = "teal"
$env:MERNO_SHOT_LOGO = "smooth"
try {
    $proc = Start-Process -FilePath $exe -ArgumentList "--shot", "`"$rawPath`"", "showcase" -Wait -PassThru
} finally {
    Remove-Item Env:MERNO_SHOT_THEME -ErrorAction SilentlyContinue
    Remove-Item Env:MERNO_SHOT_LOGO -ErrorAction SilentlyContinue
}
if ($proc.ExitCode -ne 0) {
    $errFile = Join-Path $rawPath "shot-error.txt"
    if (Test-Path $errFile) { Get-Content $errFile }
    throw "Showcase capture failed with exit code $($proc.ExitCode)"
}

Write-Host "Composing polished PNGs and banner.png..."
python (Join-Path $root "tools\compose-screenshots.py") --input $rawPath --output (Join-Path $root $OutDir)
if ($LASTEXITCODE -ne 0) { throw "compose-screenshots.py failed ($LASTEXITCODE)" }

Write-Host "Done. Updated assets in $OutDir"
