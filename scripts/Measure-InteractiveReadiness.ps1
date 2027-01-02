# SPDX-License-Identifier: GPL-3.0-or-later
<#
.SYNOPSIS
Measure non-elevated startup-to-first-interactive readiness and «Программы» catalog readiness.
.DESCRIPTION
Requires the .NET 10 SDK and existing protected C:\ProgramData\Merno (+ logs) directories.
Run as an ordinary user without elevation. Never runs installs, uninstalls, disk cleaning,
volume optimization, or Windows/settings writes (AppSettings.ReadOnly = true).

Measures on a unified process-start Stopwatch timeline:
- LaunchToWindowMs / LaunchToLoadedMs / LaunchToFirstInteractiveMs:
  fresh STA process creation -> MainWindow -> Loaded -> first interactive state
  (_ready && !_busy, splash not blocking input, BtnGo/BtnCheck/HubApps enabled, Render pumped).
- PageApps catalog readiness (fixed criterion):
  verifies PageApps.IsVisible, PageShell.IsBuilt, _appsBuilt, _searchBox != null, rendered
  UniformGrid card count >= _appsAll.Count, and _appChecks.Count > 0, with fail-fast detection
  of ShowError and explicit AppsReady / AppsTimedOut / ShotRunnerInterfered reporting.

Scope limitation: this non-elevated probe bypasses Program.Main UAC self-elevation and skips
the startup splash screen (via ShotDir) to prevent InitTray/Autostart.SyncDetailed and Updater
side effects on a live host. Do not treat LaunchToFirstInteractiveMs here as an elevated
cold-start measurement through Merno.exe, and do not extrapolate single-function microbenchmarks
to whole-app startup speedup.
.EXAMPLE
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Measure-InteractiveReadiness.ps1 -Runs 3
.EXAMPLE
pwsh -File scripts/Measure-InteractiveReadiness.ps1 -Baseline obj/baseline/win-x64 -Candidate bin/Release/net10.0-windows/win-x64 -Runs 5
#>
[CmdletBinding()]
param(
    [string]$Target = "$PSScriptRoot/../bin/Release/net10.0-windows/win-x64",
    [string]$Baseline,
    [string]$Candidate = "$PSScriptRoot/../bin/Release/net10.0-windows/win-x64",
    [ValidateRange(1, 50)][int]$Runs = 5,
    [ValidateRange(5000, 120000)][int]$StartupTimeoutMs = 20000,
    [ValidateRange(10000, 120000)][int]$AppsTimeoutMs = 30000,
    [string]$Theme = 'teal',
    [switch]$AppsOnly,
    [string]$OutputCsv
)

$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell on Windows.' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run without elevation.'
}

$paired = -not [string]::IsNullOrWhiteSpace($Baseline)
$versions = [ordered]@{}
if ($paired) {
    $versions['Baseline'] = $Baseline
    $versions['Candidate'] = $Candidate
}
else {
    $versions['Target'] = $Target
}

$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ("merno-interactive-" + [guid]::NewGuid().ToString('N')))).FullName
$source = (New-Item -ItemType Directory -Path (Join-Path $work 'src')).FullName
$hashes = @{}
$firstKey = $null
foreach ($key in $versions.Keys) {
    if ($null -eq $firstKey) { $firstKey = $key }
    $targetDir = (New-Item -ItemType Directory -Path (Join-Path $work $key)).FullName
    foreach ($file in 'Merno.dll', 'System.Management.dll') {
        $srcFile = Join-Path $versions[$key] $file
        if (-not (Test-Path -LiteralPath $srcFile)) { throw "Required assembly not found: $srcFile" }
        Copy-Item -LiteralPath $srcFile -Destination $targetDir
    }
    $hashes[$key] = (Get-FileHash -LiteralPath (Join-Path $targetDir 'Merno.dll')).Hash
}

Copy-Item -LiteralPath "$PSScriptRoot/InteractiveReadinessProbe/Program.cs.txt" -Destination (Join-Path $source 'Program.cs')
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <AssemblyName>InteractiveReadinessProbe</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Merno" HintPath="../$firstKey/Merno.dll" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $source 'Probe.csproj') -Encoding utf8

function Get-Median([double[]]$Values) {
    if ($null -eq $Values -or $Values.Count -eq 0) { return $null }
    $sorted = $Values | Sort-Object
    $n = $sorted.Count
    return [math]::Round(($sorted[[math]::Floor(($n - 1) / 2)] + $sorted[[math]::Floor($n / 2)]) / 2.0, 3)
}

function Measure-InteractiveSample([string]$Key, [int]$RunIndex, [string]$Order) {
    $runDir = Join-Path $work $Key
    $shotSink = Join-Path $runDir 'shot-sink'
    if (Test-Path -LiteralPath $shotSink) {
        Remove-Item -LiteralPath $shotSink -Recurse -Force -ErrorAction SilentlyContinue
    }
    $info = New-Object Diagnostics.ProcessStartInfo (Join-Path $runDir 'InteractiveReadinessProbe.exe')
    $info.WorkingDirectory = $runDir
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.CreateNoWindow = $true
    $includeOther = if ($AppsOnly) { '0' } else { '1' }
    $process = New-Object Diagnostics.Process
    try {
        $process.StartInfo = $info
        # Windows Stopwatch shares the same performance counter across parent and child processes.
        $info.Arguments = "$([Diagnostics.Stopwatch]::GetTimestamp()) $StartupTimeoutMs $AppsTimeoutMs $Theme $includeOther"
        if (-not $process.Start()) { throw "Cannot launch $Key" }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $hardWaitMs = $StartupTimeoutMs + $AppsTimeoutMs + 30000
        if (-not $process.WaitForExit($hardWaitMs)) {
            $process.Kill()
            throw "Probe timed out ($hardWaitMs ms) for $Key, run $RunIndex"
        }
        $stdout = $stdoutTask.GetAwaiter().GetResult().Trim()
        $stderr = $stderrTask.GetAwaiter().GetResult().Trim()
        if ($process.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($stdout)) {
            throw "Probe failed for $Key, run $RunIndex (exit=$($process.ExitCode)): $stderr"
        }
        $sample = $stdout | ConvertFrom-Json
        $sample | Select-Object @{n='Run';e={$RunIndex}}, @{n='Order';e={$Order}}, @{n='Version';e={$Key}}, @{n='SHA256';e={$hashes[$Key]}}, *
    }
    finally {
        $process.Dispose()
    }
}

$original = @{}
try {
    $buildEnv = @{
        TEMP = $work
        TMP = $work
        DOTNET_CLI_HOME = $work
        NUGET_PACKAGES = (Join-Path $work 'packages')
        DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
        DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
        DOTNET_NOLOGO = 'true'
        DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
        DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    }
    foreach ($name in $buildEnv.Keys) {
        $original[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $buildEnv[$name])
    }

    $probeOut = Join-Path $work 'probe'
    dotnet build (Join-Path $source 'Probe.csproj') -c Release -o $probeOut --source $source -p:NuGetAudit=false -v:q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Probe build failed.' }
    foreach ($key in $versions.Keys) {
        Copy-Item -Path (Join-Path $probeOut 'InteractiveReadinessProbe.*') -Destination (Join-Path $work $key)
    }

    $results = New-Object Collections.Generic.List[object]
    for ($run = 1; $run -le $Runs; $run++) {
        if ($paired) {
            $orderKeys = if ($run % 2 -eq 1) { @('Baseline', 'Candidate') } else { @('Candidate', 'Baseline') }
            $orderLabel = $orderKeys -join '->'
            foreach ($key in $orderKeys) {
                $results.Add((Measure-InteractiveSample $key $run $orderLabel))
            }
        }
        else {
            $results.Add((Measure-InteractiveSample 'Target' $run 'Single'))
        }
    }

    $csvPath = if (-not [string]::IsNullOrWhiteSpace($OutputCsv)) { $OutputCsv } else { Join-Path $work 'interactive-readiness.csv' }
    $csvParent = Split-Path -Parent $csvPath
    if (-not [string]::IsNullOrWhiteSpace($csvParent)) {
        New-Item -ItemType Directory -Path $csvParent -Force | Out-Null
    }
    $results | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Encoding utf8
    Write-Host "CSV: $csvPath"

    $numericFields = @(
        'LaunchToWindowMs', 'LaunchToLoadedMs', 'LaunchToFirstInteractiveMs',
        'WindowToLoadedMs', 'WindowToFirstInteractiveMs',
        'AppsShellOpenMs', 'AppsCatalogReadyMs', 'AppsRepeatMs',
        'LookFirstMs', 'LookRepeatMs', 'TweaksFirstMs', 'TweaksRepeatMs',
        'CleanFirstMs', 'CleanRepeatMs',
        'InteractiveWorkingSetBytes', 'FinalWorkingSetBytes', 'FinalManagedBytes'
    )

    foreach ($key in $versions.Keys) {
        $group = @($results | Where-Object { $_.Version -eq $key })
        $summary = [ordered]@{
            Version = $key
            Samples = $group.Count
            StartupReadyCount = @($group | Where-Object { $_.StartupReady }).Count
            AppsReadyCount = @($group | Where-Object { $_.AppsReady }).Count
            AppsTimedOutCount = @($group | Where-Object { $_.AppsTimedOut }).Count
            ShotRunnerInterferedCount = @($group | Where-Object { $_.ShotRunnerInterfered }).Count
        }
        foreach ($field in $numericFields) {
            $vals = @($group | ForEach-Object { $_.$field } | Where-Object { $null -ne $_ } | ForEach-Object { [double]$_ })
            $summary["Median$field"] = Get-Median $vals
        }
        if ($summary.AppsTimedOutCount -gt 0) {
            Write-Warning "$key had $($summary.AppsTimedOutCount) PageApps catalog timeout(s); timed-out samples are excluded from MedianAppsCatalogReadyMs."
        }
        if ($summary.ShotRunnerInterferedCount -gt 0) {
            Write-Warning "$key had $($summary.ShotRunnerInterferedCount) sample(s) where RunShotsAsync interfered."
        }
        [pscustomobject]$summary
    }
}
finally {
    foreach ($name in $original.Keys) { [Environment]::SetEnvironmentVariable($name, $original[$name]) }
    if (-not [string]::IsNullOrWhiteSpace($OutputCsv)) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
