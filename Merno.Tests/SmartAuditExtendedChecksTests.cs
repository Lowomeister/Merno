// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable annotations

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Merno.Core;

namespace Merno.Tests;

public class SmartAuditExtendedChecksTests
{
    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"merno-audit-test-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch { }
    }

    // -------------------------------------------------------------------------
    // 1. SystemHygieneAudit: PATH deduplication
    // -------------------------------------------------------------------------

    [Fact]
    public void NormalizePathKey_PreservesDriveRootAndNormalizesTrailingSlashAndCase()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = @"C:\Users\Alice"
        };

        Assert.Equal(@"c:\", SystemHygieneAudit.NormalizePathKey(@"C:\", env));
        Assert.Equal(@"c:\", SystemHygieneAudit.NormalizePathKey(@"c:", env));
        Assert.Equal(@"c:\tools", SystemHygieneAudit.NormalizePathKey(@"C:\Tools\", env));
        Assert.Equal(@"c:\tools", SystemHygieneAudit.NormalizePathKey(@"c:/tools/", env));
        Assert.Equal(@"c:\users\alice\bin", SystemHygieneAudit.NormalizePathKey(@"%USERPROFILE%\bin\", env));
    }

    [Fact]
    public void FindDuplicatePathEntries_DetectsWithinHiveAndCrossHiveShadows()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = @"C:\Users\Me"
        };

        string userPath = @"C:\Tools;C:\Tools\;C:\Shared;C:\UniqueUser";
        string machinePath = @"C:\Windows\System32;C:\Shared\;C:\Windows\System32\";

        var findings = SystemHygieneAudit.FindDuplicatePathEntries(userPath, machinePath, env, isAdmin: false);

        var hkcuDup = Assert.Single(findings, f => f.Hive == "HKCU" && !f.IsCrossHiveShadow);
        Assert.Equal(@"c:\tools", hkcuDup.NormalizedKey);
        Assert.Equal(1, hkcuDup.DuplicateCount);
        Assert.False(hkcuDup.RequiresAdmin);

        var shadow = Assert.Single(findings, f => f.Hive == "HKCU" && f.IsCrossHiveShadow);
        Assert.Equal(@"c:\shared", shadow.NormalizedKey);
        Assert.Equal(1, shadow.DuplicateCount);
        Assert.False(shadow.RequiresAdmin);

        var hklmDup = Assert.Single(findings, f => f.Hive == "HKLM");
        Assert.Equal(@"c:\windows\system32", hklmDup.NormalizedKey);
        Assert.Equal(1, hklmDup.DuplicateCount);
        Assert.True(hklmDup.RequiresAdmin);
    }

    [Fact]
    public void DeduplicatePathValue_PreservesEnvVarFormOrderAndKeepsFirstCopy()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = @"C:\Users\Me"
        };

        string raw = @"C:\Users\Me\bin;C:\First;%USERPROFILE%\bin\;C:\Shared;C:\Tools;C:\tools\";
        string updated = SystemHygieneAudit.DeduplicatePathValue(
            raw,
            normalizedKeysToDedupe: new[] { @"c:\users\me\bin", @"c:\tools" },
            crossHiveKeysToDrop: new[] { @"c:\shared" },
            envMap: env,
            out int removed);

        Assert.Equal(3, removed);
        Assert.Equal(@"%USERPROFILE%\bin\;C:\First;C:\Tools", updated);
    }

    [Fact]
    public void DeduplicatePathValue_KeepsDriveRootIntact()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string updated = SystemHygieneAudit.DeduplicatePathValue(
            @"C:\;C:\Tools;c:\",
            normalizedKeysToDedupe: new[] { @"c:\" },
            crossHiveKeysToDrop: null,
            envMap: env,
            out int removed);

        Assert.Equal(1, removed);
        Assert.Equal(@"C:\;C:\Tools", updated);
    }

    // -------------------------------------------------------------------------
    // 2. SystemHygieneAudit: broken developer environment variables
    // -------------------------------------------------------------------------

    [Fact]
    public void FindBrokenDevEnvVars_FlagsMissingAndSkipsValidSymlinkUnexpandedMultiPathAndOfflineDrive()
    {
        var fixedDrives = new HashSet<char> { 'C', 'D' };
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = @"C:\Users\Me\AppData\Local"
        };
        var rawVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["JAVA_HOME"] = @"C:\Missing\jdk-21",
            ["NVM_SYMLINK"] = @"C:\Program Files\nodejs",
            ["ANDROID_HOME"] = @"%UNKNOWN_SDK_ROOT%\android",
            ["GOPATH"] = @"C:\Go1;C:\Go2",
            ["CUDA_PATH"] = @"Z:\OfflineDrive\CUDA",
            ["PYTHONHOME"] = @"%LOCALAPPDATA%\Programs\PythonGone"
        };

        var existingDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Program Files\nodejs"
        };

        var findings = SystemHygieneAudit.FindBrokenDevEnvVars(
            hive: "HKCU",
            registryPath: SystemHygieneAudit.HkcuEnvPath,
            rawHiveVars: rawVars,
            combinedRawPath: @"%JAVA_HOME%\bin;C:\Tools",
            fixedDrives: fixedDrives,
            envMap: env,
            isAdmin: false,
            targetExists: p => existingDirs.Contains(p));

        Assert.Equal(2, findings.Count);

        var java = Assert.Single(findings, f => f.VarName == "JAVA_HOME");
        Assert.True(java.ReferencedInPath);
        Assert.Contains("%JAVA_HOME%", java.Detail);
        Assert.False(java.RequiresAdmin);

        var py = Assert.Single(findings, f => f.VarName == "PYTHONHOME");
        Assert.Equal(@"C:\Users\Me\AppData\Local\Programs\PythonGone", py.ExpandedPath);
        Assert.False(py.ReferencedInPath);
    }

    [Fact]
    public void FindBrokenDevEnvVars_SetsRequiresAdminForHklmWhenNotElevated()
    {
        var fixedDrives = new HashSet<char> { 'C' };
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rawVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CUDA_PATH"] = @"C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA\v11.0"
        };

        var findings = SystemHygieneAudit.FindBrokenDevEnvVars(
            hive: "HKLM",
            registryPath: SystemHygieneAudit.HklmEnvPath,
            rawHiveVars: rawVars,
            combinedRawPath: "",
            fixedDrives: fixedDrives,
            envMap: env,
            isAdmin: false,
            targetExists: _ => false);

        var cuda = Assert.Single(findings);
        Assert.True(cuda.RequiresAdmin);
    }

    // -------------------------------------------------------------------------
    // 3. SystemHygieneAudit: broken startup entries & third-party services
    // -------------------------------------------------------------------------

    [Fact]
    public void IsBrokenStartupCommand_DetectsMissingExeAndSkipsExistingOfflineAndProtected()
    {
        var fixedDrives = new HashSet<char> { 'C' };
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\Apps\Live\app.exe",
            @"C:\Windows\System32\rundll32.exe"
        };
        Func<string, string?> envLookup = _ => null;
        Func<string, bool> existsProbe = p => existing.Contains(p);
        var searchDirs = new[] { @"C:\Windows\System32" };

        Assert.True(SystemHygieneAudit.IsBrokenStartupCommand(
            "OldTool",
            "\"C:\\Apps\\Removed\\oldtool.exe\" --tray",
            StartKind.Registry,
            fixedDrives,
            envLookup,
            existsProbe,
            searchDirs,
            out string missing1));
        Assert.Equal(@"C:\Apps\Removed\oldtool.exe", missing1);

        Assert.False(SystemHygieneAudit.IsBrokenStartupCommand(
            "LiveApp",
            "\"C:\\Apps\\Live\\app.exe\" --minimized",
            StartKind.Registry,
            fixedDrives,
            envLookup,
            existsProbe,
            searchDirs,
            out _));

        // Disconnected drive must never be flagged as missing.
        Assert.False(SystemHygieneAudit.IsBrokenStartupCommand(
            "UsbTool",
            "\"E:\\Portable\\tool.exe\"",
            StartKind.Registry,
            fixedDrives,
            envLookup,
            existsProbe,
            searchDirs,
            out _));

        // Protected / Microsoft paths must be skipped.
        Assert.False(SystemHygieneAudit.IsBrokenStartupCommand(
            "SecurityHealth",
            @"C:\Windows\System32\SecurityHealthSystray.exe",
            StartKind.Registry,
            fixedDrives,
            envLookup,
            existsProbe,
            searchDirs,
            out _));

        Assert.False(SystemHygieneAudit.IsBrokenStartupCommand(
            "MissingSysBin",
            @"C:\Windows\System32\missing_inbox.exe",
            StartKind.Registry,
            fixedDrives,
            envLookup,
            existsProbe,
            searchDirs,
            out _));

        // Host wrapper with explicit missing local target DLL should be detected.
        Assert.True(SystemHygieneAudit.IsBrokenStartupCommand(
            "OldPlugin",
            "C:\\Windows\\System32\\rundll32.exe \"C:\\Apps\\Gone\\plugin.dll\",Init",
            StartKind.Registry,
            fixedDrives,
            envLookup,
            existsProbe,
            searchDirs,
            out string missingDll));
        Assert.Equal(@"C:\Apps\Gone\plugin.dll", missingDll);
    }

    private static ServiceEntry MakeService(
        string name = "OldThirdPartySvc",
        ServiceRunState state = ServiceRunState.Stopped,
        ServiceStartupType startup = ServiceStartupType.Automatic,
        string exePath = @"C:\Program Files\OldVendor\oldsvc.exe",
        ServiceOrigin origin = ServiceOrigin.ThirdParty,
        bool canControl = true) =>
        new(
            Name: name,
            DisplayName: name,
            State: state,
            StartupType: startup,
            ProcessId: 0,
            BinaryPath: $"\"{exePath}\"",
            ExecutablePath: exePath,
            Description: "",
            Publisher: "",
            Origin: origin,
            Advice: ServiceAdviceKind.Unknown,
            AdviceSummary: "",
            ImpactNote: "",
            SourceTag: "",
            CanControl: canControl);

    [Fact]
    public void IsBrokenThirdPartyServiceCandidate_AppliesStrictSafetyFilters()
    {
        var fixedDrives = new HashSet<char> { 'C' };

        // Positive case: stopped, non-disabled, third-party, controllable, .exe on fixed drive, NotFound.
        Assert.True(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        // Must skip AccessDenied (ACL/PPL/AV false-positive guard).
        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.AccessDenied));

        // Must skip existing binary.
        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.Exists));

        // Must skip Windows origin.
        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(origin: ServiceOrigin.Windows),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        // Must skip non-controllable (critical/driver) services.
        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(canControl: false),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        // Must skip running or already disabled services.
        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(state: ServiceRunState.Running),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(startup: ServiceStartupType.Disabled),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        // Must skip WindowsApps, Windows Defender, Microsoft dirs, svchost.exe, and non-.exe unquoted splits.
        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(exePath: @"C:\Program Files\WindowsApps\App_1.0\svc.exe"),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(exePath: @"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe"),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(exePath: @"C:\Custom\svchost.exe"),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(exePath: @"C:\Program"),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));

        // Must skip services on disconnected/non-fixed drives.
        Assert.False(SystemHygieneAudit.IsBrokenThirdPartyServiceCandidate(
            MakeService(exePath: @"Z:\RemovedDisk\svc.exe"),
            fixedDrives,
            _ => SystemHygieneAudit.FileProbeResult.NotFound));
    }

    // -------------------------------------------------------------------------
    // 4. DevDiskAudit: old & duplicate Downloads installers
    // -------------------------------------------------------------------------

    [Fact]
    public void ScanDownloadsInstallersInDirectory_DetectsDuplicatesAndOldInstallersWithExclusions()
    {
        string tempDir = CreateTempDir("downloads");
        try
        {
            DateTime nowUtc = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
            DateTime freshUtc = nowUtc.AddDays(-5);
            DateTime oldUtc = nowUtc.AddDays(-45);

            string CreateFile(string name, int sizeBytes, DateTime mtimeUtc)
            {
                string full = Path.Combine(tempDir, name);
                File.WriteAllBytes(full, new byte[sizeBytes]);
                File.SetLastWriteTimeUtc(full, mtimeUtc);
                return full;
            }

            string origSetup = CreateFile("AppSetup.exe", 4096, freshUtc);
            string dup1 = CreateFile("AppSetup (1).exe", 4096, freshUtc);
            string dup2 = CreateFile("AppSetup (2).exe", 4096, freshUtc);
            string copyVar = CreateFile("AppSetup - Copy.exe", 4096, freshUtc);

            string oldIso = CreateFile("ubuntu-24.04.iso", 8192, oldUtc);
            string oldMsi = CreateFile("legacy-tool.msi", 2048, oldUtc);
            string excludedOldExe = CreateFile("ollama-setup.exe", 4096, oldUtc);
            _ = CreateFile("fresh-installer.exe", 4096, freshUtc);
            _ = CreateFile("old-notes.txt", 2048, oldUtc);

            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { excludedOldExe };
            var findings = DevDiskAudit.ScanDownloadsInstallersInDirectory(tempDir, nowUtc, excluded);

            var dupFinding = Assert.Single(findings, f => f.IsDuplicate);
            Assert.Equal(3, dupFinding.FilePaths.Count);
            Assert.Contains(dup1, dupFinding.FilePaths, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(dup2, dupFinding.FilePaths, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(copyVar, dupFinding.FilePaths, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(origSetup, dupFinding.FilePaths, StringComparer.OrdinalIgnoreCase);

            var oldFindings = findings.Where(f => !f.IsDuplicate).ToList();
            Assert.Equal(2, oldFindings.Count);
            Assert.Contains(oldFindings, f => f.FilePaths.Contains(oldIso, StringComparer.OrdinalIgnoreCase) && f.AgeDays >= 45);
            Assert.Contains(oldFindings, f => f.FilePaths.Contains(oldMsi, StringComparer.OrdinalIgnoreCase) && f.AgeDays >= 45);

            // Excluded file, fresh standalone installer, and non-installer .txt must not appear.
            var allEmitted = findings.SelectMany(f => f.FilePaths).ToList();
            Assert.DoesNotContain(excludedOldExe, allEmitted, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.Combine(tempDir, "fresh-installer.exe"), allEmitted, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.Combine(tempDir, "old-notes.txt"), allEmitted, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    // -------------------------------------------------------------------------
    // 5. DevDiskAudit: WSL2 / Docker VHDX helpers
    // -------------------------------------------------------------------------

    [Fact]
    public void NormalizeLxssBasePath_StripsExtendedPrefixAndRejectsUnc()
    {
        Assert.Equal(
            @"C:\Users\Me\AppData\Local\Packages\Ubuntu\LocalState",
            DevDiskAudit.NormalizeLxssBasePath(@"\\?\C:\Users\Me\AppData\Local\Packages\Ubuntu\LocalState\"));

        Assert.Equal(
            @"D:\WSL\Debian",
            DevDiskAudit.NormalizeLxssBasePath(@"D:\WSL\Debian"));

        Assert.Equal("", DevDiskAudit.NormalizeLxssBasePath(@"\\?\UNC\server\share\wsl"));
        Assert.Equal("", DevDiskAudit.NormalizeLxssBasePath(""));
        Assert.Equal("", DevDiskAudit.NormalizeLxssBasePath(null));
    }

    [Fact]
    public void ValidateVhdxPathForDiskpart_RejectsUnsafeInputsAndAcceptsLocalVhdxFile()
    {
        Assert.False(DevDiskAudit.ValidateVhdxPathForDiskpart(@"C:\WSL\bad""quote.vhdx").Valid);
        Assert.False(DevDiskAudit.ValidateVhdxPathForDiskpart("C:\\WSL\\line\r\nbreak.vhdx").Valid);
        Assert.False(DevDiskAudit.ValidateVhdxPathForDiskpart("C:\\WSL\\ctrl\tchar.vhdx").Valid);
        Assert.False(DevDiskAudit.ValidateVhdxPathForDiskpart(@"C:\WSL\not-a-disk.exe").Valid);
        Assert.False(DevDiskAudit.ValidateVhdxPathForDiskpart(@"C:\Windows\System32\ext4.vhdx").Valid);

        string tempDir = CreateTempDir("vhdx");
        try
        {
            string vhdx = Path.Combine(tempDir, "ext4.vhdx");
            File.WriteAllBytes(vhdx, new byte[64]);

            var (valid, fullPath, error) = DevDiskAudit.ValidateVhdxPathForDiskpart(vhdx);
            Assert.True(valid, error);
            Assert.Equal(Path.GetFullPath(vhdx), fullPath);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void BuildDiskpartCompactScript_EmitsExpectedCommandsAndRejectsInjection()
    {
        string script = DevDiskAudit.BuildDiskpartCompactScript(@"C:\WSL\Ubuntu\ext4.vhdx");

        Assert.Contains("select vdisk file=\"C:\\WSL\\Ubuntu\\ext4.vhdx\"", script);
        Assert.Contains("attach vdisk readonly", script);
        Assert.Contains("compact vdisk", script);
        Assert.Contains("detach vdisk", script);

        Assert.Throws<ArgumentException>(() => DevDiskAudit.BuildDiskpartCompactScript("C:\\WSL\\a\"b.vhdx"));
        Assert.Throws<ArgumentException>(() => DevDiskAudit.BuildDiskpartCompactScript("C:\\WSL\\a\nb.vhdx"));
    }

    // -------------------------------------------------------------------------
    // 6. DevDiskAudit: large dev tool caches
    // -------------------------------------------------------------------------

    [Fact]
    public void BuildDevCacheSpecs_RespectsEnvOverridesAndNeverTouchesBinariesOrConfigs()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CARGO_HOME"] = @"D:\Dev\cargo-home",
            ["GRADLE_USER_HOME"] = @"D:\Dev\gradle-home",
            ["NPM_CONFIG_CACHE"] = @"D:\Dev\npm-cache",
            ["PIP_CACHE_DIR"] = @"D:\Dev\pip-cache",
            ["NUGET_PACKAGES"] = @"D:\Dev\nuget-pkgs",
            ["UV_CACHE_DIR"] = @"D:\Dev\uv-cache",
            ["PNPM_STORE_DIR"] = @"D:\Dev\pnpm-store"
        };

        var specs = DevDiskAudit.BuildDevCacheSpecs(@"C:\Users\Dev", env);
        var byTool = specs.ToDictionary(s => s.ToolName, s => s.CandidateDirs, StringComparer.OrdinalIgnoreCase);

        Assert.Contains(@"D:\Dev\cargo-home\registry\cache", byTool["cargo"], StringComparer.OrdinalIgnoreCase);
        Assert.Contains(@"D:\Dev\cargo-home\registry\src", byTool["cargo"], StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(byTool["cargo"], d => d.EndsWith(@"\bin", StringComparison.OrdinalIgnoreCase) || d.Equals(@"D:\Dev\cargo-home", StringComparison.OrdinalIgnoreCase));

        Assert.Contains(@"D:\Dev\gradle-home\caches", byTool["gradle"], StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(byTool["gradle"], d => d.Contains("gradle.properties", StringComparison.OrdinalIgnoreCase) || d.Equals(@"D:\Dev\gradle-home", StringComparison.OrdinalIgnoreCase));

        Assert.Contains(@"D:\Dev\npm-cache", byTool["npm"], StringComparer.OrdinalIgnoreCase);
        Assert.Contains(@"D:\Dev\pip-cache", byTool["pip"], StringComparer.OrdinalIgnoreCase);
        Assert.Contains(@"D:\Dev\nuget-pkgs", byTool["NuGet"], StringComparer.OrdinalIgnoreCase);
        Assert.Contains(@"D:\Dev\uv-cache", byTool["uv"], StringComparer.OrdinalIgnoreCase);
        Assert.Contains(@"D:\Dev\pnpm-store", byTool["pnpm"], StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScanDevCachesFromSpecs_RespectsThresholdAndDeduplicatesOverlappingDirs()
    {
        string tempDir = CreateTempDir("devcache");
        try
        {
            string parentCache = Path.Combine(tempDir, "npm-cache");
            string nestedCache = Path.Combine(parentCache, "sub");
            string smallCache = Path.Combine(tempDir, "pip-cache");
            Directory.CreateDirectory(nestedCache);
            Directory.CreateDirectory(smallCache);

            File.WriteAllBytes(Path.Combine(parentCache, "a.bin"), new byte[600]);
            File.WriteAllBytes(Path.Combine(nestedCache, "b.bin"), new byte[600]);
            File.WriteAllBytes(Path.Combine(smallCache, "tiny.bin"), new byte[200]);

            var specs = new List<(string ToolName, string DisplayLabel, IReadOnlyList<string> CandidateDirs)>
            {
                ("npm", "npm", new[] { parentCache, nestedCache }),
                ("pip", "pip", new[] { smallCache })
            };

            var findings = DevDiskAudit.ScanDevCachesFromSpecs(specs, minBytes: 1000);

            var npm = Assert.Single(findings);
            Assert.Equal("npm", npm.ToolName);
            Assert.Equal(1200, npm.Bytes);
            Assert.Single(npm.CacheDirs);
        }
        finally
        {
            CleanupDir(tempDir);
        }
    }

    // -------------------------------------------------------------------------
    // 7. Backup.EntryAllowed, WinUpdate & DriverAudit
    // -------------------------------------------------------------------------

    [Fact]
    public void BackupIsAllowedDevEnvVarName_AllowsCuratedDevVarsOnly()
    {
        Assert.True(Backup.IsAllowedDevEnvVarName("JAVA_HOME"));
        Assert.True(Backup.IsAllowedDevEnvVarName("cuda_path"));
        Assert.True(Backup.IsAllowedDevEnvVarName("ANDROID_HOME"));
        Assert.True(Backup.IsAllowedDevEnvVarName("NVM_SYMLINK"));
        Assert.True(Backup.IsAllowedDevEnvVarName("PNPM_HOME"));

        Assert.False(Backup.IsAllowedDevEnvVarName("COMSPEC"));
        Assert.False(Backup.IsAllowedDevEnvVarName("TEMP"));
        Assert.False(Backup.IsAllowedDevEnvVarName("USERNAME"));
        Assert.False(Backup.IsAllowedDevEnvVarName("Path"));
        Assert.False(Backup.IsAllowedDevEnvVarName(""));
        Assert.False(Backup.IsAllowedDevEnvVarName(null));
    }

    [Fact]
    public void BackupEntryAllowed_PermitsRunOnceAndDevEnvVarsAndRejectsArbitraryKeys()
    {
        Assert.True(Backup.EntryAllowed(new RegEntry
        {
            Hive = "HKCU",
            Path = @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
            Name = "StaleSetup"
        }));

        Assert.True(Backup.EntryAllowed(new RegEntry
        {
            Hive = "HKLM",
            Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
            Name = "StaleSetup32"
        }));

        Assert.True(Backup.EntryAllowed(new RegEntry
        {
            Hive = "HKCU",
            Path = "Environment",
            Name = "JAVA_HOME"
        }));

        Assert.True(Backup.EntryAllowed(new RegEntry
        {
            Hive = "HKLM",
            Path = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment",
            Name = "CUDA_PATH"
        }));

        Assert.False(Backup.EntryAllowed(new RegEntry
        {
            Hive = "HKCU",
            Path = "Environment",
            Name = "USERNAME"
        }));

        Assert.False(Backup.EntryAllowed(new RegEntry
        {
            Hive = "HKLM",
            Path = @"SYSTEM\CurrentControlSet\Control\Lsa",
            Name = "RunAsPPL"
        }));
    }

    [Fact]
    public void WinUpdateGetPendingRebootReasons_MatchesRebootPendingContract()
    {
        var reasons = WinUpdate.GetPendingRebootReasons();
        Assert.NotNull(reasons);
        Assert.Equal(reasons.Count > 0, WinUpdate.RebootPending());
    }

    [Theory]
    [InlineData("32.0.15.8194", "581.94")]
    [InlineData("32.0.16.1088", "610.88")]
    [InlineData("581.94", "581.94")]
    [InlineData("10.0.1.0", "")]
    public void DriverAuditNormalizeNvidiaMarketingVersion_FormatsExpectedVersions(string raw, string expected)
    {
        Assert.Equal(expected, DriverAudit.NormalizeNvidiaMarketingVersion(raw));
    }
}
