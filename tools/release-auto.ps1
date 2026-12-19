# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright © 2026 Merno contributors
# Неинтерактивный выпуск Merno одной командой (без pause): bump.ps1 -> build.ps1 -NoPause -> release.ps1.
# Запуск: powershell -NoProfile -ExecutionPolicy Bypass -File tools\release-auto.ps1 [-Minor | -Major | -SkipBump] [-DryRun] [-Notes "..."] [-NoUpload]
param(
    [switch]$Minor,
    [switch]$Major,
    [switch]$SkipBump,
    [switch]$DryRun,
    [string]$Repo = 'Lowomeister/Merno',
    [string]$Notes = '',
    [string]$KeyFile = (Join-Path $env:USERPROFILE '.merno\update-private.xml'),
    [switch]$NoUpload
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root

function Fail($t) { Write-Host "  ОШИБКА: $t" -ForegroundColor Red; exit 1 }

# 1. версия
if (-not $SkipBump) {
    $bumpArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'bump.ps1'))
    if ($Minor) { $bumpArgs += '-Minor' }
    if ($Major) { $bumpArgs += '-Major' }
    if ($DryRun) { $bumpArgs += '-DryRun' }
    & powershell @bumpArgs
    if ($LASTEXITCODE -ne 0) { Fail 'смена номера версии не удалась, выпуск отменён' }
}

if ($DryRun) {
    Write-Host '  DryRun: сборка и выпуск пропущены.' -ForegroundColor Yellow
    exit 0
}

# 2. сборка
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build.ps1') -NoPause
if ($LASTEXITCODE -ne 0) { Fail 'сборка не удалась, выпуск отменён' }

# 3. проверка, подпись и публикация
$relArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'release.ps1'), '-Repo', $Repo, '-KeyFile', $KeyFile)
if ($Notes) { $relArgs += @('-Notes', $Notes) }
if ($NoUpload) { $relArgs += '-NoUpload' }
& powershell @relArgs
if ($LASTEXITCODE -ne 0) { Fail 'выпуск не удался, причина — выше' }
