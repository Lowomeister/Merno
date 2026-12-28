// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

public enum SmartAuditCategory
{
    SsdPressure,
    RecycleBin,
    StartupFromDownloads,
    PathHygiene,
    SdkLeftovers,
    LocalAiModels,
    DriverLeftovers,
    BrokenStartupAndTasks,
    BrokenServices,
    DownloadsInstallers,
    WslDockerVhdx,
    DevCaches
}

public enum SmartAuditActionKind
{
    Default = 0,
    DeleteFiles,
    DeleteDirectories,
    UninstallAppAndClean,
    MoveToDrive,
    DeleteToRecycleBin,
    DeleteStartupEntry,
    DisableTask,
    DisableService,
    DeduplicatePath,
    DeleteEnvVar,
    CompactVhdx,
    ClearDevCache
}

public enum SmartAuditRisk
{
    Low,
    Medium,
    High
}

public sealed class SmartAuditItem
{
    public string Id { get; set; } = "";
    public SmartAuditCategory Category { get; set; }
    public SmartAuditRisk Risk { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Detail { get; set; } = "";
    public long Bytes { get; set; }
    public bool RequiresAdmin { get; set; }
    public bool IsSelected { get; set; }
    public string? SourcePath { get; set; }
    public string? TargetPath { get; set; }
    public bool CanEditTarget { get; set; }
    public string? RegistryHive { get; set; }
    public string? RegistryPath { get; set; }
    public string? RegistryName { get; set; }
    public string? OriginalCommand { get; set; }
    public string? PathEntry { get; set; }
    public SmartAuditActionKind ActionKind { get; set; }
    public List<string>? TargetPaths { get; set; }
    public List<string>? ExcludedPaths { get; set; }
    public string? UninstallerPath { get; set; }
    public string? UninstallerArgs { get; set; }
    public string? LockedHintAppName { get; set; }
    public bool IsFileItem { get; set; }
    public bool CanSwitchMoveOrDelete { get; set; }
    public string? OffloadCategoryLabel { get; set; }
    public string? RecycleBinWarning { get; set; }
    public string? DefaultMoveTargetPath { get; set; }
    public DriverFindingKind? DriverKind { get; set; }
    public string? DriverInf { get; set; }
    public string? DriverVersion { get; set; }
    public string? DriverDate { get; set; }
    public bool IsProtected { get; set; }
    public bool IsNewerThanActiveGpu { get; set; }
    public string? ServiceName { get; set; }
    public string? TaskPath { get; set; }
    public string? NormalizedPathKey { get; set; }
    public bool IsCrossHivePathDuplicate { get; set; }
    public StartupBrokenKind? StartupBrokenKind { get; set; }
    public string? MissingTarget { get; set; }
}

public sealed record SmartAuditDriveSnapshot(
    char Letter,
    string Label,
    bool? IsSsd,
    long TotalBytes,
    long FreeBytes)
{
    public double UsedPercent => TotalBytes > 0 ? (TotalBytes - FreeBytes) * 100.0 / TotalBytes : 0;
    public bool IsLowSpace => SmartAudit.IsLowSpaceDrive(this, out _);
    public string? LowSpaceReason => SmartAudit.IsLowSpaceDrive(this, out string? reason) ? reason : null;
}

public sealed class SmartAuditReport
{
    public List<SmartAuditItem> Items { get; set; } = new();
    public List<SmartAuditDriveSnapshot> Drives { get; set; } = new();
    public Dictionary<char, List<DiskFolderInfo>> LowSpaceTopFolders { get; set; } = new();
    public int DeadPathCount { get; set; }
    public int TotalPathCount { get; set; }
    public int StartupDownloadsCount { get; set; }
    public DriverAuditReport? DriverAudit { get; set; }
    public List<string> PendingRebootReasons { get; set; } = new();
    public DateTime ScannedAt { get; set; } = DateTime.Now;
}

public sealed record SmartAuditDriveDelta(
    char Letter,
    double FreeBeforeGb,
    double FreeAfterGb,
    double FreeGrowthPercent,
    double UsedPercentBefore,
    double UsedPercentAfter,
    bool? IsSsd);

public sealed class SmartAuditApplyResult
{
    public int AppliedCount { get; set; }
    public int FailedCount { get; set; }
    public List<string> Messages { get; set; } = new();
    public List<SmartAuditDriveDelta> DriveDeltas { get; set; } = new();
    public HashSet<char> TouchedDrives { get; set; } = new();
    public int DeadPathBefore { get; set; }
    public int DeadPathAfter { get; set; }
    public int TotalPathBefore { get; set; }
    public int StartupDownloadsBefore { get; set; }
    public int StartupDownloadsAfter { get; set; }
    public long BytesFreedTotal { get; set; }
    public long BytesRecycledTotal { get; set; }
    public List<string> ActiveDriversAfter { get; set; } = new();
    public List<string> NvidiaSmiAfter { get; set; } = new();
}
