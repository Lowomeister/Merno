// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno.Tests;

public class AuditDiskOptimizeVolumesTests
{
    private static readonly Tools.OptimizeVolumeTarget VolC = new(
        "C",
        @"\\?\Volume{11111111-1111-1111-1111-111111111111}",
        0x11112222u,
        @"\Device\HarddiskVolume1");

    private static readonly Tools.OptimizeVolumeTarget VolD = new(
        "D",
        @"\\?\Volume{22222222-2222-2222-2222-222222222222}",
        0x33334444u,
        @"\Device\HarddiskVolume2");

    private static readonly Tools.OptimizeVolumeTarget VolDOtherIdentity = new(
        "D",
        @"\\?\Volume{99999999-9999-9999-9999-999999999999}",
        0x9999AAAau,
        @"\Device\HarddiskVolume9");

    [Fact]
    public async Task NewlyMountedVolumeD_WhenOnlyCWasCaptured_IsExcludedFromConfirmationAndExecutor()
    {
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolC });
        var liveVolumes = new List<Tools.OptimizeVolumeTarget> { VolC, VolD };

        IReadOnlyList<Tools.OptimizeVolumeTarget>? confirmedTargets = null;
        string? confirmMessage = null;
        IReadOnlyList<Tools.OptimizeVolumeTarget>? executedTargets = null;

        var outcome = await CleanOperationDispatch.ExecuteDiskOptimizeGuardedAsync(
            snapshot: snapshot,
            getLiveFixedNtfsVolumes: () => liveVolumes,
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: (targets, msg) =>
            {
                confirmedTargets = targets;
                confirmMessage = msg;
                return true;
            },
            execute: targets =>
            {
                executedTargets = targets;
                return Task.CompletedTask;
            });

        Assert.Equal(CleanDispatchOutcome.Executed, outcome);
        Assert.NotNull(confirmedTargets);
        Assert.Single(confirmedTargets!);
        Assert.Equal("C", confirmedTargets![0].DriveLetter);
        Assert.Equal(VolC.VolumeGuidPath, confirmedTargets[0].VolumeGuidPath);

        Assert.NotNull(confirmMessage);
        Assert.Contains("C:", confirmMessage);
        Assert.DoesNotContain("D:", confirmMessage);
        Assert.DoesNotContain("—", confirmMessage);

        Assert.NotNull(executedTargets);
        Assert.Single(executedTargets!);
        Assert.Equal("C", executedTargets![0].DriveLetter);
        Assert.DoesNotContain(executedTargets, v => v.DriveLetter.Equals("D", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DisappearedVolumeFromMultiCapture_IntersectionDisplaysAndExecutesOnlyRemaining()
    {
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolC, VolD });
        var liveVolumes = new List<Tools.OptimizeVolumeTarget> { VolC };

        string? confirmMessage = null;
        IReadOnlyList<Tools.OptimizeVolumeTarget>? executedTargets = null;

        var outcome = await CleanOperationDispatch.ExecuteDiskOptimizeGuardedAsync(
            snapshot: snapshot,
            getLiveFixedNtfsVolumes: () => liveVolumes,
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: (_, msg) => { confirmMessage = msg; return true; },
            execute: targets => { executedTargets = targets; return Task.CompletedTask; });

        Assert.Equal(CleanDispatchOutcome.Executed, outcome);
        Assert.Contains("C:", confirmMessage);
        Assert.DoesNotContain("D:", confirmMessage);
        Assert.NotNull(executedTargets);
        Assert.Equal(new[] { "C" }, executedTargets!.Select(v => v.DriveLetter).ToArray());
    }

    [Fact]
    public async Task AllCapturedVolumesDisappear_MakesZeroExecutorCallsAndSkipsConfirmation()
    {
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolD });
        var liveVolumes = new List<Tools.OptimizeVolumeTarget> { VolC };

        int confirmCalls = 0;
        int execCalls = 0;
        int notApplicableCalls = 0;

        var outcome = await CleanOperationDispatch.ExecuteDiskOptimizeGuardedAsync(
            snapshot: snapshot,
            getLiveFixedNtfsVolumes: () => liveVolumes,
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: (_, _) => { confirmCalls++; return true; },
            execute: _ => { execCalls++; return Task.CompletedTask; },
            onNotApplicable: () => notApplicableCalls++);

        Assert.Equal(CleanDispatchOutcome.NotApplicable, outcome);
        Assert.Equal(1, notApplicableCalls);
        Assert.Equal(0, confirmCalls);
        Assert.Equal(0, execCalls);
    }

    [Fact]
    public async Task SameDriveLetterWithDifferentVolumeIdentity_RejectedWithZeroCalls()
    {
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolD });
        var liveVolumes = new List<Tools.OptimizeVolumeTarget> { VolC, VolDOtherIdentity };

        int confirmCalls = 0;
        int execCalls = 0;
        int notApplicableCalls = 0;

        var outcome = await CleanOperationDispatch.ExecuteDiskOptimizeGuardedAsync(
            snapshot: snapshot,
            getLiveFixedNtfsVolumes: () => liveVolumes,
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: (_, _) => { confirmCalls++; return true; },
            execute: _ => { execCalls++; return Task.CompletedTask; },
            onNotApplicable: () => notApplicableCalls++);

        Assert.Equal(CleanDispatchOutcome.NotApplicable, outcome);
        Assert.Equal(1, notApplicableCalls);
        Assert.Equal(0, confirmCalls);
        Assert.Equal(0, execCalls);
    }

    [Fact]
    public void VolumeIdentityMatching_RejectsSerialConflictDeviceConflictAndMissingLiveProof()
    {
        var saved = VolD;

        // Conflicting serial with identical GUID -> rejected.
        var wrongSerial = saved with { VolumeSerialNumber = 0xDEADBEEFu };
        Assert.Empty(Tools.IntersectOptimizeVolumes(new[] { saved }, new[] { wrongSerial }));

        // Conflicting device path -> rejected.
        var wrongDevice = saved with { DevicePath = @"\Device\HarddiskVolume77" };
        Assert.Empty(Tools.IntersectOptimizeVolumes(new[] { saved }, new[] { wrongDevice }));

        // Saved captured strong identity, live provides letter only with no identity proof -> rejected.
        var letterOnlyLive = new Tools.OptimizeVolumeTarget("D");
        Assert.Empty(Tools.IntersectOptimizeVolumes(new[] { saved }, new[] { letterOnlyLive }));

        // Trailing slash / case difference on VolumeGuidPath still matches the same volume.
        var sameVolumeTrailingSlash = new Tools.OptimizeVolumeTarget(
            "d:\\",
            VolD.VolumeGuidPath!.ToUpperInvariant() + "\\",
            VolD.VolumeSerialNumber,
            VolD.DevicePath!.ToLowerInvariant());
        var intersection = Tools.IntersectOptimizeVolumes(new[] { saved }, new[] { sameVolumeTrailingSlash });
        Assert.Single(intersection);
        Assert.Equal("D", intersection[0].DriveLetter);
    }

    [Fact]
    public async Task VolumeSwapsIdentityWhileConfirmDialogIsOpen_PostConfirmReCheckAbortsWithZeroCalls()
    {
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolD });
        var liveVolumes = new List<Tools.OptimizeVolumeTarget> { VolD };

        int confirmCalls = 0;
        int execCalls = 0;
        int notApplicableCalls = 0;

        var outcome = await CleanOperationDispatch.ExecuteDiskOptimizeGuardedAsync(
            snapshot: snapshot,
            getLiveFixedNtfsVolumes: () => liveVolumes,
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: (_, _) =>
            {
                confirmCalls++;
                // Volume D is swapped to a different disk while modal dialog is open.
                liveVolumes.Clear();
                liveVolumes.Add(VolDOtherIdentity);
                return true;
            },
            execute: _ => { execCalls++; return Task.CompletedTask; },
            onNotApplicable: () => notApplicableCalls++);

        Assert.Equal(CleanDispatchOutcome.NotApplicable, outcome);
        Assert.Equal(1, confirmCalls);
        Assert.Equal(1, notApplicableCalls);
        Assert.Equal(0, execCalls);
    }

    [Fact]
    public async Task UserDeclinesConfirmation_MakesZeroExecutorCalls()
    {
        var snapshot = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolC });
        int execCalls = 0;

        var outcome = await CleanOperationDispatch.ExecuteDiskOptimizeGuardedAsync(
            snapshot: snapshot,
            getLiveFixedNtfsVolumes: () => new[] { VolC },
            isWindowsBusy: () => false,
            isBlockedByRunningProcesses: () => false,
            confirm: (_, _) => false,
            execute: _ => { execCalls++; return Task.CompletedTask; });

        Assert.Equal(CleanDispatchOutcome.DeclinedByUser, outcome);
        Assert.Equal(0, execCalls);
    }

    [Fact]
    public void ToolsOptimizeDisksCore_NeverReExpandsToAllFixedNtfsVolumes_AndGeneratesExplicitTargetScript()
    {
        var liveVolumes = new[] { VolC, VolD };
        int psCalls = 0;
        IReadOnlyList<Tools.OptimizeVolumeTarget>? passedToPs = null;
        string? generatedScript = null;

        var (ok, message) = Tools.OptimizeDisksCore(
            targetVolumes: new[] { VolC },
            runPowerShell: targets =>
            {
                psCalls++;
                passedToPs = targets;
                generatedScript = Tools.BuildOptimizeVolumesScript(targets);
                return (0, "Диск C: готово");
            },
            readLiveVolumes: () => liveVolumes);

        Assert.True(ok);
        Assert.Equal("Диск C: готово", message);
        Assert.Equal(1, psCalls);
        Assert.NotNull(passedToPs);
        Assert.Equal(new[] { "C" }, passedToPs!.Select(v => v.DriveLetter).ToArray());

        Assert.NotNull(generatedScript);
        Assert.Contains("Letter = 'C'", generatedScript);
        Assert.Contains(VolC.VolumeGuidPath!, generatedScript);
        Assert.DoesNotContain("Letter = 'D'", generatedScript);
        Assert.DoesNotContain(VolD.VolumeGuidPath!, generatedScript);
        Assert.DoesNotContain("Get-Volume -ErrorAction Stop | Where-Object", generatedScript);
        Assert.Contains("Get-Volume -DriveLetter $dl", generatedScript);
        Assert.Contains("$vol.FileSystem -ne 'NTFS' -or $vol.DriveType -ne 'Fixed'", generatedScript);
    }

    [Fact]
    public void ToolsOptimizeDisksCore_WhenEmptyOrIdentityMismatch_MakesZeroExecutorCalls()
    {
        int psCalls = 0;

        var emptyRes = Tools.OptimizeDisksCore(
            targetVolumes: Array.Empty<Tools.OptimizeVolumeTarget>(),
            runPowerShell: _ => { psCalls++; return (0, ""); },
            readLiveVolumes: () => new[] { VolC, VolD });
        Assert.False(emptyRes.Ok);
        Assert.Equal(0, psCalls);

        var mismatchRes = Tools.OptimizeDisksCore(
            targetVolumes: new[] { VolD },
            runPowerShell: _ => { psCalls++; return (0, ""); },
            readLiveVolumes: () => new[] { VolC, VolDOtherIdentity });
        Assert.False(mismatchRes.Ok);
        Assert.Equal(0, psCalls);

        // If PowerShell detects volume change right before Optimize-Volume, do not report success.
        var skippedRes = Tools.OptimizeDisksCore(
            targetVolumes: new[] { VolC },
            runPowerShell: _ => { psCalls++; return (0, "Диск C: пропущен (том изменился)"); },
            readLiveVolumes: () => new[] { VolC });
        Assert.False(skippedRes.Ok);
        Assert.Contains("пропущен", skippedRes.Message);
        Assert.Equal(1, psCalls);
    }

    [Fact]
    public void DedupeKeys_DistinguishDifferentVolumeIdentitiesOnSameLetter_AndDedupSameVolumes()
    {
        var snap1 = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolD, VolC });
        var snap2 = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolC, VolD });
        var snapSwapped = CleanOperationDispatch.CreateDiskOptimizeSnapshot(new[] { VolC, VolDOtherIdentity });

        Assert.Equal(snap1.DedupeKey, snap2.DedupeKey);
        Assert.NotEqual(snap1.DedupeKey, snapSwapped.DedupeKey);
    }

    [Fact]
    public async Task QueuedThroughRealMainWindowQueue_ExecutesOnlyIntersectionOnceAndNeverReEnqueues()
    {
        var window = MainWindow.CreateQueueTestWindow();
        window.QueueBusyForTest = true;

        var liveVolumes = new List<Tools.OptimizeVolumeTarget> { VolC };
        var snap1 = CleanOperationDispatch.CreateDiskOptimizeSnapshot(liveVolumes);
        var dupSnap = CleanOperationDispatch.CreateDiskOptimizeSnapshot(liveVolumes);

        var executedBatches = new List<string[]>();

        Task RunGuarded(DiskOptimizeRequestSnapshot snap) =>
            CleanOperationDispatch.ExecuteDiskOptimizeGuardedAsync(
                snapshot: snap,
                getLiveFixedNtfsVolumes: () => liveVolumes,
                isWindowsBusy: () => false,
                isBlockedByRunningProcesses: () => false,
                confirm: (_, _) => true,
                execute: targets =>
                {
                    executedBatches.Add(targets.Select(t => t.DriveLetter).ToArray());
                    return Task.CompletedTask;
                });

        Assert.False(await window.SubmitOrExecuteForTestAsync(snap1.Title, () => RunGuarded(snap1), snap1.DedupeKey));
        Assert.False(await window.SubmitOrExecuteForTestAsync(dupSnap.Title, () => RunGuarded(dupSnap), dupSnap.DedupeKey));
        Assert.Equal(1, window.QueuePendingCountForTest);

        // Mount new Fixed NTFS drive D while queued.
        liveVolumes.Add(VolD);

        window.QueueBusyForTest = false;
        int passes = await window.DrainQueuedTasksWithCapForTestAsync(maxPasses: 10);

        Assert.Equal(1, passes);
        Assert.Equal(0, window.QueuePendingCountForTest);
        Assert.Single(executedBatches);
        Assert.Equal(new[] { "C" }, executedBatches[0]);
    }
}
