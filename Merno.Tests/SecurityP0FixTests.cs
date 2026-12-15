// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Merno.Core;

namespace Merno.Tests;

public class SecurityP0FixTests
{
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    // #1: Non-admin writable data directory, crash reports, update pending marker, SafeBoot cleanup

    [Fact]
    public void LogWritableDataDirSplitsByPrivilege()
    {
        Assert.Equal(@"C:\ProgramData\Merno", Log.ResolveWritableDataDir(@"C:\ProgramData\Merno", @"C:\Users\Test\AppData\Local\Merno", isPrivileged: true));
        Assert.Equal(@"C:\Users\Test\AppData\Local\Merno", Log.ResolveWritableDataDir(@"C:\ProgramData\Merno", @"C:\Users\Test\AppData\Local\Merno", isPrivileged: false));
    }

    [Fact]
    public void PrepareUserDirectoryCreatesProtectedFolderAndRejectsFileCollision()
    {
        string parent = Path.Combine(Path.GetTempPath(), "merno-userdir-test-" + Guid.NewGuid().ToString("N"));
        string dir = Path.Combine(parent, "user-data");
        string fileCollision = Path.Combine(parent, "occupied");
        Directory.CreateDirectory(parent);
        try
        {
            TrustedDataDirectory.PrepareUserDirectory(dir);
            Assert.True(Directory.Exists(dir));
            var acl = new DirectoryInfo(dir).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected);

            File.WriteAllText(fileCollision, "not a dir");
            Assert.Throws<IOException>(() => TrustedDataDirectory.PrepareUserDirectory(fileCollision));
        }
        finally
        {
            try { Directory.Delete(parent, true); } catch { }
        }
    }

    [Fact]
    public void CrashReportWritesReadsDeduplicatesAndDeletesInWritableUserDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-crash-test-" + Guid.NewGuid().ToString("N"));
        string marker = Path.Combine(dir, "crash-last.txt");
        Directory.CreateDirectory(dir);
        try
        {
            string? written = CrashReport.WritePendingTo(dir, "SIG123", "Crash details");
            Assert.NotNull(written);
            Assert.True(File.Exists(written));

            string? first = CrashReport.TakePendingFrom(marker, dir);
            Assert.Equal("Crash details", first);
            Assert.False(File.Exists(written));
            Assert.True(File.Exists(marker));

            // Same signature within 24h must not be offered again, and the pending file is still cleaned up.
            string? dup = CrashReport.WritePendingTo(dir, "SIG123", "Crash details");
            Assert.NotNull(dup);
            Assert.Null(CrashReport.TakePendingFrom(marker, dir));
            Assert.False(File.Exists(dup));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void UpdaterPendingMarkerWorksInUserWritableDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-upd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string pendingFile = Path.Combine(dir, "update-pending.txt");
            File.WriteAllText(pendingFile, "2.0.0");

            string? msg = Updater.TakeFailedUpdateFrom(new System.Version(1, 0, 0), pendingFile);
            Assert.NotNull(msg);
            Assert.Contains("2.0.0", msg);
            Assert.False(File.Exists(pendingFile));

            // When already updated to target version, returns null and removes marker.
            File.WriteAllText(pendingFile, "2.0.0");
            Assert.Null(Updater.TakeFailedUpdateFrom(new System.Version(2, 0, 0), pendingFile));
            Assert.False(File.Exists(pendingFile));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SafeBootCleanupSkipsBcdeditWhenUnprivilegedAndDeletesWhenPrivileged()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-sb-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string pendingFile = Path.Combine(dir, "safe-boot-entry.txt");
        const string guid = "{11111111-2222-3333-4444-555555555555}";
        try
        {
            File.WriteAllText(pendingFile, guid);
            int calls = 0;

            bool unprivResult = SafeBoot.CleanupStored(pendingFile, isPrivileged: false, normalBoot: true, _ => { calls++; return (0, ""); });
            Assert.False(unprivResult);
            Assert.Equal(0, calls);
            Assert.True(File.Exists(pendingFile));

            bool privResult = SafeBoot.CleanupStored(pendingFile, isPrivileged: true, normalBoot: true, cmd =>
            {
                calls++;
                if (cmd.StartsWith("/enum {current}")) return (0, "identifier {current}");
                if (cmd.StartsWith("/enum {bootmgr}")) return (0, "identifier {bootmgr}");
                if (cmd.StartsWith($"/enum {guid}")) return (0, "description Merno Safe Mode");
                if (cmd == $"/delete {guid}") return (0, "The operation completed successfully.");
                return (1, "");
            });
            Assert.True(privResult);
            Assert.True(calls >= 4);
            Assert.False(File.Exists(pendingFile));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // #2: Installer mutex alignment

    [Fact]
    public void CompanionInstallerMutexIsVisibleByLocalName()
    {
        using var signal = SingleInstance.CreateInstallerSignal();
        Assert.NotNull(signal);
        using var opened = Mutex.OpenExisting(SingleInstance.LocalName);
        Assert.NotNull(opened);
    }

    // #26: --restart <pid> parsing

    [Theory]
    [InlineData("--restart 4321", 4321)]
    [InlineData("--RESTART 77", 77)]
    [InlineData("--restart", 0)]
    [InlineData("--restart abc", 0)]
    [InlineData("--restart 0", 0)]
    [InlineData("--restart -5", 0)]
    public void RestartPidIsParsedFromValidArgument(string command, int expected)
    {
        var args = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected, SingleInstance.UpdatedPid(args));
    }

    // #27: ElevatedJob must NOT overwrite rejected resultFile and must reject junctions/reparse points

    [Fact]
    public void RejectedResultFileOutsideTempIsNeverOverwritten()
    {
        string outsideDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MernoTestOutside-" + Guid.NewGuid().ToString("N"));
        string outsideResult = Path.Combine(outsideDir, "precious.txt");
        string validJob = Path.Combine(Path.GetTempPath(), "merno-valid-job-" + Guid.NewGuid().ToString("N") + ".json");
        Directory.CreateDirectory(outsideDir);
        try
        {
            File.WriteAllText(outsideResult, "DO_NOT_OVERWRITE");
            File.WriteAllText(validJob, "{}");

            bool ran = ElevatedJobRunner.TryRunLegacyJobFile(validJob, outsideResult, isPrivileged: true, _ => new ElevatedResult { Ok = true });
            Assert.False(ran);
            Assert.Equal("DO_NOT_OVERWRITE", File.ReadAllText(outsideResult));
        }
        finally
        {
            try { File.Delete(validJob); } catch { }
            try { Directory.Delete(outsideDir, true); } catch { }
        }
    }

    [Fact]
    public void LegacyJobFileAcceptsValidTempPathsAndWritesResult()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "merno-job-ok-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string jobFile = Path.Combine(tempDir, "job.json");
        string resultFile = Path.Combine(tempDir, "result.json");
        try
        {
            File.WriteAllText(jobFile, "{}");
            bool ran = ElevatedJobRunner.TryRunLegacyJobFile(jobFile, resultFile, isPrivileged: true, _ => new ElevatedResult { Ok = true, Applied = 3 });
            Assert.True(ran);
            Assert.True(File.Exists(resultFile));
            var res = JsonSerializer.Deserialize<ElevatedResult>(File.ReadAllText(resultFile));
            Assert.NotNull(res);
            Assert.True(res.Ok);
            Assert.Equal(3, res.Applied);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    // #28: TrustedPaths uses ProcessEnvironment.UserTemp

    [Fact]
    public void TrustedPathsUsesCapturedUserTemp()
    {
        string expected = Path.GetFullPath(ProcessEnvironment.UserTemp).TrimEnd('\\');
        string? expanded = TrustedPaths.FromUser("%TEMP%");
        Assert.Equal(expected, expanded?.TrimEnd('\\'), ignoreCase: true);

        string expandedText = TrustedPaths.ExpandUserText(@"%TMP%\MyApp\unins.exe");
        Assert.StartsWith(expected + @"\", expandedText, StringComparison.OrdinalIgnoreCase);
    }

    // #29: ElevatedJob.WindowsUpdateIds null vs empty/invalid

    [Fact]
    public void WindowsUpdateIdsDistinguishesNullFromEmptyOrInvalid()
    {
        var all = ElevatedJobRunner.ResolveWindowsUpdateIds(null);
        Assert.True(all.Valid);
        Assert.Null(all.Ids);
        Assert.Null(all.Error);

        var empty = ElevatedJobRunner.ResolveWindowsUpdateIds(new List<string>());
        Assert.False(empty.Valid);
        Assert.Null(empty.Ids);
        Assert.False(string.IsNullOrWhiteSpace(empty.Error));

        var invalid = ElevatedJobRunner.ResolveWindowsUpdateIds(new List<string> { "not-a-guid", "123", "" });
        Assert.False(invalid.Valid);
        Assert.Null(invalid.Ids);
        Assert.False(string.IsNullOrWhiteSpace(invalid.Error));

        const string validGuid = "12345678-1234-1234-1234-123456789012";
        var mixed = ElevatedJobRunner.ResolveWindowsUpdateIds(new List<string> { validGuid, "bad" });
        Assert.True(mixed.Valid);
        Assert.Equal(new[] { validGuid }, mixed.Ids);
    }

    [Fact]
    public void DeserializeJobPreservesNullWindowsUpdateIdsAndNewContractFields()
    {
        var emptyJob = ElevatedJobRunner.DeserializeJob("{}");
        Assert.Null(emptyJob.WindowsUpdateIds);
        Assert.NotNull(emptyJob.UninstallAppxPackages);
        Assert.NotNull(emptyJob.ToggleStartup);

        var job = new ElevatedJob
        {
            UninstallAppxPackages = new() { "Microsoft.GamingApp", "Microsoft.XboxApp" },
            ToggleStartup = new() { new() { Kind = "Task", Name = "Updater", TaskPath = @"\Updater", Enabled = false } },
            WindowsUpdateIds = new() { "invalid-id" }
        };
        var roundTrip = ElevatedJobRunner.DeserializeJob(JsonSerializer.Serialize(job));
        Assert.Equal(new[] { "Microsoft.GamingApp", "Microsoft.XboxApp" }, roundTrip.UninstallAppxPackages);
        var toggle = Assert.Single(roundTrip.ToggleStartup);
        Assert.Equal("Task", toggle.Kind);
        Assert.Equal("Updater", toggle.Name);
        Assert.False(toggle.Enabled);
        Assert.NotNull(roundTrip.WindowsUpdateIds);
        Assert.False(ElevatedJobRunner.ResolveWindowsUpdateIds(roundTrip.WindowsUpdateIds).Valid);
    }

    // #30: ProtectedCode.TrustedAcl rejects NULL DACL, empty DACL, unprotected DACL, missing Admins/System ACEs

    [Fact]
    public void ProtectedCodeRejectsNullEmptyUnprotectedAndIncompleteDacls()
    {
        // 1. NULL DACL with trusted owner (Admins) must be rejected
        var rawNullDacl = new RawSecurityDescriptor(ControlFlags.DiscretionaryAclProtected, Admins, Admins, null, null);
        byte[] nullDaclBytes = new byte[rawNullDacl.BinaryLength];
        rawNullDacl.GetBinaryForm(nullDaclBytes, 0);
        var nullDaclSec = new FileSecurity();
        nullDaclSec.SetSecurityDescriptorBinaryForm(nullDaclBytes);
        Assert.False(ProtectedCode.TrustedAcl(nullDaclSec));

        // 2. Empty DACL (0 rules) with trusted owner and protection must be rejected
        var emptySec = new FileSecurity();
        emptySec.SetOwner(Admins);
        emptySec.SetAccessRuleProtection(true, false);
        Assert.False(ProtectedCode.TrustedAcl(emptySec));

        // 3. Unprotected DACL with Admins + System must be rejected by default TrustedAcl(sec)
        var unprotected = new FileSecurity();
        unprotected.SetOwner(Admins);
        unprotected.SetAccessRuleProtection(false, false);
        unprotected.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, AccessControlType.Allow));
        unprotected.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        Assert.False(ProtectedCode.TrustedAcl(unprotected));

        // 4. Missing System ACE must be rejected
        var missingSystem = new FileSecurity();
        missingSystem.SetOwner(Admins);
        missingSystem.SetAccessRuleProtection(true, false);
        missingSystem.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, AccessControlType.Allow));
        missingSystem.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        Assert.False(ProtectedCode.TrustedAcl(missingSystem));

        // 5. ProtectedCode.FileSecurity() (protected + Admins + System + Users RO) is accepted
        Assert.True(ProtectedCode.TrustedAcl(ProtectedCode.FileSecurity()));
    }

    [Fact]
    public void ProtectedCodeAcceptsWindowsAppsTrustedInstallerAndSystemDaclWithoutAdminsAce()
    {
        // Real WindowsApps\Microsoft.DesktopAppInstaller_*\winget.exe files are owned by SYSTEM with
        // TrustedInstaller + SYSTEM FullControl and read-only Users, with no BUILTIN\Administrators ACE.
        var winAppsFile = new FileSecurity();
        winAppsFile.SetOwner(SystemSid);
        winAppsFile.SetAccessRuleProtection(false, false);
        winAppsFile.AddAccessRule(new FileSystemAccessRule(TrustedDataDirectory.TrustedInstallerSid, FileSystemRights.FullControl, AccessControlType.Allow));
        winAppsFile.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        winAppsFile.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        Assert.True(ProtectedCode.TrustedAcl(winAppsFile, requireProtected: false));

        // Same DACL with user write access must still be rejected.
        var writable = new FileSecurity();
        writable.SetOwner(SystemSid);
        writable.SetAccessRuleProtection(false, false);
        writable.AddAccessRule(new FileSystemAccessRule(TrustedDataDirectory.TrustedInstallerSid, FileSystemRights.FullControl, AccessControlType.Allow));
        writable.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        writable.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Modify, AccessControlType.Allow));
        Assert.False(ProtectedCode.TrustedAcl(writable, requireProtected: false));

        // Missing SYSTEM ACE must still be rejected even when TrustedInstaller is present.
        var missingSystem = new FileSecurity();
        missingSystem.SetOwner(TrustedDataDirectory.TrustedInstallerSid);
        missingSystem.SetAccessRuleProtection(true, false);
        missingSystem.AddAccessRule(new FileSystemAccessRule(TrustedDataDirectory.TrustedInstallerSid, FileSystemRights.FullControl, AccessControlType.Allow));
        missingSystem.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        Assert.False(ProtectedCode.TrustedAcl(missingSystem, requireProtected: false));
    }

    // #31: Helper.IsSystemPath verifies real ACL & rejects user-writable system subfolders

    [Fact]
    public void HelperIsSystemPathRejectsWindowsTempAndAcceptsNotepad()
    {
        string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        if (File.Exists(notepad))
            Assert.True(Helper.IsSystemPath(notepad));

        string winTempEvil = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "evil.exe");
        Assert.False(Helper.IsSystemPath(winTempEvil));
    }

    // #32: Helper.Exchange single timeout does not permanently disable helper

    [Fact]
    public void HelperTransientFailureDoesNotPermanentlyDisableOnSingleTimeout()
    {
        int failures = 0;
        long cooldownUntil = 0;
        long t0 = 1_000_000_000L;
        long cooldown = TimeSpan.FromSeconds(30).Ticks;

        // First timeout: does not enter cooldown
        Assert.False(Helper.RecordTransientFailure(ref failures, ref cooldownUntil, t0, threshold: 3, cooldownTicks: cooldown));
        Assert.False(Helper.IsInCooldown(cooldownUntil, t0));

        // Second timeout: still not in cooldown
        Assert.False(Helper.RecordTransientFailure(ref failures, ref cooldownUntil, t0 + 1, threshold: 3, cooldownTicks: cooldown));
        Assert.False(Helper.IsInCooldown(cooldownUntil, t0 + 1));

        // Third consecutive timeout: enters temporary cooldown
        Assert.True(Helper.RecordTransientFailure(ref failures, ref cooldownUntil, t0 + 2, threshold: 3, cooldownTicks: cooldown));
        Assert.True(Helper.IsInCooldown(cooldownUntil, t0 + 2));

        // After cooldown expires: helper is available again
        Assert.False(Helper.IsInCooldown(cooldownUntil, t0 + 2 + cooldown));

        // Success resets counter and cooldown
        Helper.RecordSuccess(ref failures, ref cooldownUntil);
        Assert.Equal(0, failures);
        Assert.Equal(0, cooldownUntil);
    }
}
