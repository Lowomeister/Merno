# SPDX-License-Identifier: GPL-3.0-or-later
#Requires -Version 7.0
<#
.SYNOPSIS
Compare two trusted Windows x64 Release output directories without starting Merno.
.DESCRIPTION
Requires the .NET 10 SDK and existing protected Merno data/logs directories.
Run as an ordinary user. No application rebuild, external package feeds, window
display, dispatcher loop or cache flush. Each sample uses a fresh STA process.
Launch includes process creation, runtime startup, data safety check, theme and
resources. Allocation deltas start immediately before the window constructor.
The 1100x700 DIP layout of the content does not measure paint or Loaded handlers.
.EXAMPLE
pwsh -File scripts/Measure-WindowStartup.ps1 -Baseline obj/before/bin/Release/net10.0-windows/win-x64
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Baseline,
    [string]$Candidate = "$PSScriptRoot/../bin/Release/net10.0-windows/win-x64",
    [ValidateRange(1, 100)][int]$Pairs = 7
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell on Windows.' }
if ([Environment]::IsPrivilegedProcess) { throw 'Run without elevation.' }
$versions = [ordered]@{ Baseline = $Baseline; Candidate = $Candidate }
$work = (New-Item -ItemType Directory -Path "$PSScriptRoot/../obj/window-startup-$([guid]::NewGuid().ToString('N'))").FullName
$source = (New-Item -ItemType Directory -Path "$work/src").FullName
$hashes = @{}
foreach ($key in $versions.Keys) {
    $target = (New-Item -ItemType Directory -Path "$work/$key").FullName
    foreach ($file in 'Merno.dll', 'System.Management.dll') {
        Copy-Item -LiteralPath (Join-Path $versions[$key] $file) -Destination $target
    }
    $hashes[$key] = (Get-FileHash -LiteralPath "$target/Merno.dll").Hash
}
Copy-Item -LiteralPath "$PSScriptRoot/WindowStartupProbe/Program.cs.txt" -Destination "$source/Program.cs"
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <AssemblyName>WindowStartupProbe</AssemblyName>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Merno" HintPath="../Baseline/Merno.dll" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath "$source/Probe.csproj"

function Measure-WindowSample([string]$Key, [int]$Pair) {
    $info = [Diagnostics.ProcessStartInfo]::new("$work/$Key/WindowStartupProbe.exe")
    $info.WorkingDirectory = "$work/$Key"
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.CreateNoWindow = $true
    $process = [Diagnostics.Process]::new()
    try {
        $process.StartInfo = $info
        # Windows Stopwatch uses the same performance counter in the parent and child.
        $info.Arguments = [Diagnostics.Stopwatch]::GetTimestamp().ToString()
        if (-not $process.Start()) { throw "Cannot launch $Key" }
        $line = $process.StandardOutput.ReadToEndAsync()
        if (-not $process.WaitForExit(60000)) {
            $process.Kill()
            throw "Probe timed out for $Key, pair $Pair"
        }
        if ($process.ExitCode -ne 0) { throw "Probe failed for $Key, pair $Pair" }
        $sample = $line.GetAwaiter().GetResult() | ConvertFrom-Json
        $sample | Select-Object @{n='Pair';e={$Pair}}, @{n='Version';e={$Key}}, @{n='SHA256';e={$hashes[$Key]}}, *
    }
    finally { $process.Dispose() }
}

$original = @{}
try {
    $buildEnv = @{
        TEMP = $work
        TMP = $work
        DOTNET_CLI_HOME = $work
        NUGET_PACKAGES = "$work/packages"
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
    dotnet build "$source/Probe.csproj" -c Release -o "$work/probe" --source "$source" -p:NuGetAudit=false -v:q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Probe build failed.' }
    foreach ($key in $versions.Keys) {
        Copy-Item -Path "$work/probe/WindowStartupProbe.*" -Destination "$work/$key"
    }
    $results = foreach ($pair in 1..$Pairs) {
        foreach ($key in $versions.Keys) { Measure-WindowSample $key $pair }
    }
    $results | Export-Csv -LiteralPath "$work/samples.csv"
    Write-Host "CSV: $work/samples.csv"
    foreach ($key in $versions.Keys) {
        $group = @($results | Where-Object Version -eq $key)
        $summary = [ordered]@{ Version = $key; Samples = $group.Count }
        foreach ($field in ($group[0].PSObject.Properties.Name | Select-Object -Skip 3)) {
            $values = $group.$field | Sort-Object
            $summary["Median$field"] = ($values[[math]::Floor(($Pairs - 1) / 2)] + $values[[math]::Floor($Pairs / 2)]) / 2
        }
        [pscustomobject]$summary
    }
}
finally {
    foreach ($name in $original.Keys) { [Environment]::SetEnvironmentVariable($name, $original[$name]) }
}
