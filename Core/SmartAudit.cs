// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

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

/// <summary>
/// Read-only diagnostics and safe, backup-backed fixes for low-space drives (SSD and HDD),
/// Recycle Bin, startup executables launched from Downloads, dead PATH entries,
/// orphaned SDK folders, and local AI models.
/// </summary>
public static class SmartAudit
{
    private const double SsdPressureThresholdPercent = 80.0;
    private const long SsdLowFreeBytes = 25L * 1024 * 1024 * 1024;
    private const double HddPressureThresholdPercent = 85.0;
    private const long HddLowFreeBytes = 20L * 1024 * 1024 * 1024;
    private const long MinOffloadBytes = 500L * 1024 * 1024;
    private const long MinMoveFreeMarginBytes = 256L * 1024 * 1024;
    private const int MaxLowSpaceCandidatesPerDrive = 15;
    private const int TopFoldersPerLowSpaceDrive = 5;
    private const long MinPartialAiDownloadBytes = 50L * 1024 * 1024;
    private const long MinLocalAiBytes = 100L * 1024 * 1024;
    private const int HiddenModelMaxDepth = 12;
    private const string HkcuRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string HkcuEnvPath = "Environment";
    private const string HklmEnvPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    private const string BitBucketVolumeRegPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume";
    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;

    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly IntPtr HWND_BROADCAST = new(0xffff);

    private const uint FOF_SILENT = 0x0004;
    private const uint FOF_NOCONFIRMATION = 0x0010;
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOERRORUI = 0x0400;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;

    private const int COPYENGINE_E_RECYCLE_UNKNOWN_ERROR = unchecked((int)0x80270035);
    private const int COPYENGINE_E_RECYCLE_FORCE_NUKE = unchecked((int)0x80270036);
    private const int COPYENGINE_E_RECYCLE_SIZE_TOO_BIG = unchecked((int)0x80270037);
    private const int COPYENGINE_E_RECYCLE_PATH_TOO_LONG = unchecked((int)0x80270038);
    private const int COPYENGINE_E_RECYCLE_BIN_NOT_FOUND = unchecked((int)0x8027003A);

    private static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(
        string lpszVolumeMountPoint,
        StringBuilder lpszVolumeName,
        uint cchBufferLength);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [ComImport]
    [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
    }

    [ComImport]
    [Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IntPtr pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        [PreserveSig] int SetProgressDialog(IntPtr popd);
        [PreserveSig] int SetProperties(IntPtr pproparray);
        [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
        [PreserveSig] int RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        [PreserveSig] int RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        [PreserveSig] int MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszCopyName, IntPtr pfopsItem);
        [PreserveSig] int CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int DeleteItem(IShellItem psiItem, IntPtr pfopsItem);
        [PreserveSig] int DeleteItems(IntPtr punkItems);
        [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, IntPtr pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }

    private static readonly string[] OffloadFolderKeywords =
    {
        "фильм", "фильс", "film", "movie", "аниме", "anime",
        "видео", "video", "record", "запис", "сериал", "serial", "clip", "клип",
        "obs", "shadowplay", "capture", "архив", "archive", "backup", "бэкап",
        "резерв", "download", "загруз", "торрент", "torrent", "iso", "образ",
        "фото", "photo", "музык", "music", "медиа", "media", "перенесено"
    };

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".flac", ".wav"
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".xz", ".bz2", ".cab"
    };

    private static readonly HashSet<string> DiskImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".img", ".vhd", ".vhdx", ".vmdk", ".vdi"
    };

    private static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".msixbundle"
    };

    private static readonly HashSet<string> OffloadableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".flac", ".wav",
        ".zip", ".rar", ".7z", ".tar", ".gz", ".xz", ".bz2", ".cab",
        ".iso", ".img", ".vhd", ".vhdx", ".vmdk", ".vdi",
        ".exe", ".msi", ".msix", ".msixbundle",
        ".raw", ".cr2", ".nef", ".arw", ".dng", ".psd"
    };

    private static readonly HashSet<string> SkippedOffloadFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sys", ".dll", ".lnk", ".ini", ".url", ".dat"
    };

    private static readonly (string FolderName, string Label)[] ScannedUserProfileFolders =
    {
        ("Downloads", "Загрузки"),
        ("Videos", "Видео"),
        ("Desktop", "Рабочий стол"),
        ("Documents", "Документы"),
        ("Pictures", "Изображения"),
        ("Music", "Музыка")
    };

    private static readonly string[] ProjectMarkerEntries =
    {
        ".git", "steamapps", "package.json", "Cargo.toml", "pyproject.toml", "go.mod", "pom.xml", "build.gradle"
    };

    private static readonly HashSet<string> ExcludedRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users",
        "Recovery", "Boot", "MSOCache", "Config.Msi", "$Recycle.Bin",
        "System Volume Information", "$WINDOWS.~BT", "$Windows.~WS", "OneDriveTemp", "PerfLogs",
        "Steam", "SteamLibrary", "Epic Games",
        "GOG Galaxy", "XboxGames", "Riot Games", "Battle.net", "Ubisoft",
        "EA Games", "Origin Games", "Rockstar Games", "WindowsApps", "WpSystem",
        "Merno", "Tools", "Intel", "AMD", "NVIDIA"
    };

    private static readonly string[] HiddenModelWeightExtensions =
    {
        ".gguf", ".ggml", ".safetensors", ".ckpt", ".pt", ".pth", ".onnx", ".mlmodel", ".llamafile"
    };

    private static readonly HashSet<string> HiddenModelSkipDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Temp", "Tmp", "Cache", "Cache_Data", "Code Cache", "GPUCache", "GrShaderCache",
        "ShaderCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "CrashDumps",
        "Crashpad", "D3DSCache", "DXCache", "GLCache", "NV_Cache", "VkCache", "WebCache",
        "Service Worker", "IndexedDB", "node_modules", ".git", "__pycache__"
    };

    private static readonly HashSet<string> LocalAppDataSkipTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Packages", "Temp", "CrashDumps", "D3DSCache", "NVIDIA", "NVIDIA Corporation",
        "AMD", "Intel", "Mozilla", "BraveSoftware", "Vivaldi", "Vivaldi Snapshot",
        "NuGet", "pip", "npm-cache", "Yarn", "go-build", "Comms", "ConnectedDevicesPlatform",
        "Diagnostics", "ElevatedDiagnostics", "MicrosoftEdge", "PeerDistRepub",
        "PlaceholderTileLogoFolder", "Publishers", "Speech", "SquirrelTemp", "VirtualStore"
    };

    private static readonly HashSet<string> RoamingAppDataSkipTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mozilla", "NVIDIA", "AMD", "Intel"
    };

    private static readonly HashSet<string> LocalLowAppDataSkipTopDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "NVIDIA", "AMD", "Intel", "Temp"
    };

    private static readonly HashSet<string> GenericModelFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "models", "model", "weights", "weight", "checkpoints", "checkpoint", "blobs",
        "data", "assets", "resources", "ai", "llm", "onnx", "gguf", "files", "bin",
        "v1", "v2", "v3", "default", "local", "cache"
    };

    private sealed class AiScanContext
    {
        public required string Profile { get; init; }
        public required string LocalAppData { get; init; }
        public required string LocalLowAppData { get; init; }
        public required string RoamingAppData { get; init; }
        public required string DocumentsDir { get; init; }
        public required string DownloadsDir { get; init; }
        public required IReadOnlyDictionary<string, string> EnvMap { get; init; }
        public HashSet<string> CheckedDirs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> CountedPartialFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        private List<string>? _installedDisplayNames;

        public IReadOnlyList<string> InstalledDisplayNames => _installedDisplayNames ??= ReadInstalledDisplayNames();

        public void RegisterCheckedDir(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string canonical = Path.GetFullPath(path).TrimEnd('\\');
                if (canonical.Length > 3)
                    CheckedDirs.Add(canonical);
            }
            catch { }
        }

        public bool IsAlreadyCheckedDir(string canonicalDir)
        {
            if (CheckedDirs.Contains(canonicalDir))
                return true;

            foreach (var checkedDir in CheckedDirs)
            {
                if (canonicalDir.StartsWith(checkedDir + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }

    private sealed record FoundFileEntry(string Path, long Length, DateTime LastWriteTimeUtc);

    /// <summary>Runs a read-only audit and returns candidate fixes without modifying the system.</summary>
    public static SmartAuditReport Scan(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var report = new SmartAuditReport
        {
            Drives = CaptureDrives(),
            PendingRebootReasons = WinUpdate.GetPendingRebootReasons(),
            ScannedAt = DateTime.Now
        };

        var fixedDrives = report.Drives.Select(d => d.Letter).ToHashSet();
        var envMap = BuildSoftEnvMap();

        ScanRecycleBins(report, ct);
        ScanLocalAiModels(report, ct);
        ScanStartupFromDownloads(report, ct);
        ScanDownloadsInstallers(report, ct);
        ScanDevCaches(report, envMap, ct);
        ScanWslDockerVhdx(report, envMap, ct);
        ScanLowSpaceDrives(report, ct);
        ScanBrokenStartupAndTasks(report, fixedDrives, envMap, ct);
        ScanBrokenServices(report, fixedDrives, ct);
        ScanPathHygiene(report, fixedDrives, envMap, ct);
        ScanPathDuplicates(report, envMap, ct);
        ScanBrokenDevEnvVars(report, fixedDrives, envMap, ct);
        ScanSdkLeftovers(report, ct);
        ScanDriverLeftovers(report, ct);

        return report;
    }

    /// <summary>Applies only the user-selected audit items with backups and byte-level verification for moves.</summary>
    public static SmartAuditApplyResult Apply(
        SmartAuditReport before,
        IReadOnlyList<SmartAuditItem> selected,
        CancellationToken ct = default)
    {
        var result = new SmartAuditApplyResult
        {
            DeadPathBefore = before.DeadPathCount,
            TotalPathBefore = before.TotalPathCount,
            StartupDownloadsBefore = before.StartupDownloadsCount
        };

        if (selected == null || selected.Count == 0)
        {
            result.DeadPathAfter = before.DeadPathCount;
            result.StartupDownloadsAfter = before.StartupDownloadsCount;
            result.DriveDeltas = BuildDriveDeltas(before.Drives, CaptureDrives());
            return result;
        }

        using var op = SystemOperation.TryEnter();
        if (op == null)
        {
            result.FailedCount = selected.Count;
            result.Messages.Add("Другая системная операция уже выполняется. Повторите попытку позже.");
            result.DeadPathAfter = before.DeadPathCount;
            result.StartupDownloadsAfter = before.StartupDownloadsCount;
            result.DriveDeltas = BuildDriveDeltas(before.Drives, CaptureDrives());
            return result;
        }

        var pathItems = selected.Where(i => i.Category == SmartAuditCategory.PathHygiene).ToList();
        var otherItems = OrderNonPathApplyItems(selected.Where(i => i.Category != SmartAuditCategory.PathHygiene));

        if (pathItems.Count > 0)
            ApplyPathHygieneBatch(pathItems, result, ct);

        foreach (var item in otherItems)
        {
            if (ct.IsCancellationRequested)
            {
                result.Messages.Add("Выполнение отменено пользователем.");
                break;
            }

            switch (item.Category)
            {
                case SmartAuditCategory.RecycleBin:
                    ApplyRecycleBin(item, result, ct);
                    break;
                case SmartAuditCategory.SsdPressure:
                    if (item.ActionKind == SmartAuditActionKind.DeleteToRecycleBin)
                        ApplyDeleteToRecycleBin(item, result, ct);
                    else
                        ApplyOffloadMove(item, result, ct);
                    break;
                case SmartAuditCategory.StartupFromDownloads:
                    ApplyStartupMove(item, result);
                    break;
                case SmartAuditCategory.SdkLeftovers:
                    ApplySdkLeftoverDelete(item, result);
                    break;
                case SmartAuditCategory.LocalAiModels:
                    ApplyLocalAiItem(item, result, ct);
                    break;
                case SmartAuditCategory.DriverLeftovers:
                    ApplyDriverLeftoverItem(item, result);
                    break;
                case SmartAuditCategory.DownloadsInstallers:
                    ApplyDeleteToRecycleBin(item, result, ct);
                    break;
                case SmartAuditCategory.WslDockerVhdx:
                    ApplyWslVhdxCompact(item, result);
                    break;
                case SmartAuditCategory.DevCaches:
                    ApplyDevCacheClear(item, result, ct);
                    break;
                case SmartAuditCategory.BrokenStartupAndTasks:
                    ApplyBrokenStartupItem(item, result);
                    break;
                case SmartAuditCategory.BrokenServices:
                    ApplyBrokenServiceItem(item, result);
                    break;
            }
        }

        bool touchedDrivers = otherItems.Any(i => i.Category == SmartAuditCategory.DriverLeftovers);
        var afterDrives = CaptureDrives();
        result.DriveDeltas = BuildDriveDeltas(before.Drives, afterDrives);

        try
        {
            var afterScan = Scan(CancellationToken.None);
            result.DeadPathAfter = afterScan.DeadPathCount;
            result.StartupDownloadsAfter = afterScan.StartupDownloadsCount;
            if (touchedDrivers && afterScan.DriverAudit != null)
            {
                result.ActiveDriversAfter = afterScan.DriverAudit.Findings
                    .Where(f => f.Kind == DriverFindingKind.ActiveProtected)
                    .Select(f =>
                    {
                        string ver = !string.IsNullOrEmpty(f.MarketingVersion) ? f.MarketingVersion : f.Version;
                        string inf = !string.IsNullOrEmpty(f.OemInf) ? $" ({f.OemInf})" : "";
                        return $"{f.DisplayName}: {ver}{inf}".Trim();
                    })
                    .ToList();
                result.NvidiaSmiAfter = afterScan.DriverAudit.NvidiaSmiGpus
                    .Select(g => $"{g.Name}: {g.DriverVersion}")
                    .ToList();
            }
        }
        catch
        {
            result.DeadPathAfter = Math.Max(0, before.DeadPathCount - pathItems.Count);
            result.StartupDownloadsAfter = Math.Max(0, before.StartupDownloadsCount - otherItems.Count(i => i.Category == SmartAuditCategory.StartupFromDownloads));
        }

        return result;
    }

    /// <summary>
    /// Orders non-PATH items so Recycle Bin cleanup runs before any DeleteToRecycleBin items,
    /// ensuring newly recycled files are never wiped by the same batch.
    /// </summary>
    internal static List<SmartAuditItem> OrderNonPathApplyItems(IEnumerable<SmartAuditItem> items) =>
        items
            .OrderBy(i => i.Category == SmartAuditCategory.RecycleBin ? 0
                : i.ActionKind == SmartAuditActionKind.DeleteToRecycleBin ? 5
                : i.Category switch
                {
                    SmartAuditCategory.StartupFromDownloads => 1,
                    SmartAuditCategory.BrokenStartupAndTasks => 1,
                    SmartAuditCategory.BrokenServices => 2,
                    SmartAuditCategory.SdkLeftovers => 2,
                    SmartAuditCategory.DevCaches => 2,
                    SmartAuditCategory.LocalAiModels => 3,
                    SmartAuditCategory.DriverLeftovers => 3,
                    SmartAuditCategory.WslDockerVhdx => 3,
                    SmartAuditCategory.SsdPressure => 4,
                    _ => 6
                })
            .ToList();

    /// <summary>
    /// Evaluates whether a local fixed drive should be treated as low on space.
    /// SSD: >= 80% used or &lt; 25 GB free. HDD/other: >= 85% used or &lt; 20 GB free.
    /// </summary>
    internal static bool IsLowSpaceDrive(SmartAuditDriveSnapshot drive, out string? reason)
    {
        reason = null;
        if (drive.TotalBytes <= 0)
            return false;

        bool isSsd = drive.IsSsd == true;
        double pctThreshold = isSsd ? SsdPressureThresholdPercent : HddPressureThresholdPercent;
        long freeThreshold = isSsd ? SsdLowFreeBytes : HddLowFreeBytes;
        int freeThresholdGb = isSsd ? 25 : 20;

        bool highUsed = drive.UsedPercent >= pctThreshold;
        // Guard tiny partitions so an empty < 25-32 GB volume does not falsely alert on absolute free bytes.
        bool lowFree = drive.TotalBytes >= (long)(freeThreshold * 1.25) && drive.FreeBytes < freeThreshold;

        if (!highUsed && !lowFree)
            return false;

        string kind = drive.IsSsd == true ? "SSD" : drive.IsSsd == false ? "HDD" : "Диск";
        double freeGb = drive.FreeBytes / BytesPerGb;

        if (highUsed && lowFree)
        {
            reason = isSsd
                ? $"{kind} заполнен на {drive.UsedPercent:0.0}% (свободно {freeGb:0.0} ГБ) — желательно держать свободными ≥ 20% и не менее {freeThresholdGb} ГБ, чтобы диск не терял скорость записи."
                : $"{kind} заполнен на {drive.UsedPercent:0.0}% (свободно {freeGb:0.0} ГБ) — места критически мало, стоит перенести или очистить лишние файлы.";
        }
        else if (highUsed)
        {
            reason = isSsd
                ? $"{kind} заполнен выше {pctThreshold:0}% ({drive.UsedPercent:0.0}%) — желательно держать свободными хотя бы 20%, чтобы диск не терял скорость записи."
                : $"{kind} заполнен выше {pctThreshold:0}% ({drive.UsedPercent:0.0}%) — стоит проверить крупные файлы и папки.";
        }
        else
        {
            reason = $"{kind}: осталось мало места — {freeGb:0.0} ГБ (меньше {freeThresholdGb} ГБ).";
        }

        return true;
    }

    /// <summary>
    /// Selects the best destination fixed drive for offloading <paramref name="requiredBytes"/> from
    /// <paramref name="sourceDriveLetter"/>, preferring healthy HDDs with enough free space plus margin.
    /// </summary>
    internal static SmartAuditDriveSnapshot? SuggestOffloadDestination(
        IReadOnlyList<SmartAuditDriveSnapshot> drives,
        char sourceDriveLetter,
        long requiredBytes)
    {
        char src = char.ToUpperInvariant(sourceDriveLetter);
        long needed = Math.Max(0, requiredBytes) + MinMoveFreeMarginBytes;

        return drives
            .Where(d => char.ToUpperInvariant(d.Letter) != src && d.FreeBytes >= needed)
            .OrderBy(d => IsLowSpaceDrive(d, out _) ? 1 : 0)
            .ThenBy(d => d.IsSsd == false ? 0 : d.IsSsd == null ? 1 : 2)
            .ThenByDescending(d => d.FreeBytes)
            .FirstOrDefault();
    }

    /// <summary>Suggests the freest fixed drive different from the source, preferring HDD for media archives.</summary>
    public static string? SuggestMediaDestination(char sourceDriveLetter)
    {
        var best = SuggestOffloadDestination(CaptureDrives(), sourceDriveLetter, 0);
        return best == null ? null : $"{best.Letter}:\\";
    }

    /// <summary>
    /// Builds the default destination path on the target drive:
    /// root data folders go to <c>D:\&lt;Name&gt;</c>; user profile subfolders and files go to
    /// <c>D:\Перенесено с C\&lt;Category&gt;\&lt;Name&gt;</c>.
    /// </summary>
    internal static string BuildDefaultOffloadTargetPath(
        string destRoot,
        char sourceDriveLetter,
        string? profileCategoryLabel,
        string itemName)
    {
        string normalizedRoot = destRoot.EndsWith('\\') ? destRoot : destRoot + "\\";
        if (string.IsNullOrWhiteSpace(profileCategoryLabel))
            return Path.Combine(normalizedRoot, itemName);

        char src = char.ToUpperInvariant(sourceDriveLetter);
        return Path.Combine(normalizedRoot, $"Перенесено с {src}", profileCategoryLabel, itemName);
    }

    /// <summary>
    /// Returns true if <paramref name="path"/> is one of the standard user profile root folders
    /// (Downloads, Videos, Desktop, Documents, Pictures, Music) that must never be moved or deleted as a whole.
    /// </summary>
    internal static bool IsProtectedUserFolderRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return true;

        string normalized;
        try { normalized = Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return true; }

        string profile = CleanupPaths.Profile.TrimEnd('\\');
        if (string.Equals(normalized, profile, StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var (folderName, _) in ScannedUserProfileFolders)
        {
            string knownRoot = Path.Combine(profile, folderName).TrimEnd('\\');
            if (string.Equals(normalized, knownRoot, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Suggests a stable permanent tool location under C:\Tools\&lt;Name&gt;\&lt;Exe&gt;.</summary>
    public static string SuggestToolDestination(string exePath)
    {
        string fileName = Path.GetFileName(exePath);
        string folderName = Path.GetFileNameWithoutExtension(exePath);
        if (string.IsNullOrWhiteSpace(folderName))
            folderName = "Tool";
        foreach (char bad in Path.GetInvalidFileNameChars())
            folderName = folderName.Replace(bad, '_');
        return Path.Combine(@"C:\Tools", folderName.Trim(), fileName);
    }

    private static List<SmartAuditDriveSnapshot> CaptureDrives()
    {
        var list = new List<SmartAuditDriveSnapshot>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady || d.Name.Length == 0)
                        continue;

                    char letter = char.ToUpperInvariant(d.Name[0]);
                    string label = "";
                    try { label = d.VolumeLabel ?? ""; } catch { }
                    bool? seekPenalty = SysInfo.TryDetectSeekPenalty(letter);
                    bool? isSsd = seekPenalty.HasValue ? !seekPenalty.Value : null;

                    list.Add(new SmartAuditDriveSnapshot(letter, label, isSsd, d.TotalSize, d.AvailableFreeSpace));
                }
                catch { }
            }
        }
        catch { }

        return list.OrderBy(d => d.Letter).ToList();
    }

    private static void ScanRecycleBins(SmartAuditReport report, CancellationToken ct)
    {
        foreach (var drive in report.Drives)
        {
            ct.ThrowIfCancellationRequested();
            string root = $"{drive.Letter}:\\";
            long rbBytes = Cleaner.MeasureRecycleBin(root);
            if (rbBytes <= 0) continue;

            report.Items.Add(new SmartAuditItem
            {
                Id = $"rb-{drive.Letter}",
                Category = SmartAuditCategory.RecycleBin,
                Risk = SmartAuditRisk.Low,
                Title = $"Очистить корзину на диске {drive.Letter}:",
                Description = $"В корзине занято {Sh.Size(rbBytes)}. Очистка освободит место сразу.",
                Detail = $"Путь: {root}$Recycle.Bin\nПри зависании оболочки используется безопасный сброс только для вашего SID.",
                Bytes = rbBytes,
                RequiresAdmin = false,
                IsSelected = rbBytes >= 100L * 1024 * 1024,
                SourcePath = root
            });
        }
    }

    private static void ScanLowSpaceDrives(SmartAuditReport report, CancellationToken ct)
    {
        var coveredPaths = CollectAlreadyCoveredPaths(report);
        string profile = CleanupPaths.Profile;

        foreach (var drive in report.Drives)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsLowSpaceDrive(drive, out _))
                continue;

            string driveRoot = $"{drive.Letter}:\\";
            var topFolders = DiskAnalyzer.ScanTopFolders(driveRoot, 40, ct);
            report.LowSpaceTopFolders[drive.Letter] = topFolders.Take(TopFoldersPerLowSpaceDrive).ToList();

            var (rbDisabled, rbMaxBytes) = QueryRecycleBinLimits(drive.Letter);
            var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var driveCandidates = new List<SmartAuditItem>();

            // 1. Non-system root folders directly on the drive (media, archives, backups, recordings, etc.).
            foreach (var folder in topFolders)
            {
                ct.ThrowIfCancellationRequested();
                if (folder.Bytes < MinOffloadBytes) continue;
                if (!IsMovableRootDataFolder(folder.Path, ct)) continue;

                string canonical = TryCanonicalPath(folder.Path);
                if (string.IsNullOrEmpty(canonical) || IsPathCovered(canonical, coveredPaths) || !seenSources.Add(canonical))
                    continue;

                string folderName = Path.GetFileName(canonical);
                if (string.IsNullOrWhiteSpace(folderName)) continue;

                driveCandidates.Add(BuildOffloadItem(
                    report.Drives,
                    drive,
                    sourcePath: canonical,
                    itemName: folderName,
                    bytes: folder.Bytes,
                    isFile: false,
                    profileCategoryLabel: null,
                    kindLabel: "Крупная папка",
                    rbDisabled: rbDisabled,
                    rbMaxBytes: rbMaxBytes));
            }

            // 2. Heavy subfolders and large standalone files inside standard user profile folders on this drive.
            if (!string.IsNullOrWhiteSpace(profile) &&
                profile.StartsWith(driveRoot, StringComparison.OrdinalIgnoreCase))
            {
                ScanUserProfileOffloadCandidates(
                    report.Drives,
                    drive,
                    profile,
                    coveredPaths,
                    seenSources,
                    driveCandidates,
                    rbDisabled,
                    rbMaxBytes,
                    ct);
            }

            foreach (var item in driveCandidates
                .OrderByDescending(i => i.Bytes)
                .Take(MaxLowSpaceCandidatesPerDrive))
            {
                report.Items.Add(item);
            }
        }
    }

    private static void ScanUserProfileOffloadCandidates(
        IReadOnlyList<SmartAuditDriveSnapshot> allDrives,
        SmartAuditDriveSnapshot drive,
        string profile,
        HashSet<string> coveredPaths,
        HashSet<string> seenSources,
        List<SmartAuditItem> output,
        bool rbDisabled,
        long? rbMaxBytes,
        CancellationToken ct)
    {
        var flatOpts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var (folderName, categoryLabel) in ScannedUserProfileFolders)
        {
            ct.ThrowIfCancellationRequested();
            string userDir = Path.Combine(profile, folderName);
            if (!Directory.Exists(userDir) || !SafeFs.IsLocalNoLinks(userDir))
                continue;

            DirectoryInfo dirInfo;
            try { dirInfo = new DirectoryInfo(userDir); }
            catch { continue; }

            // Direct large files (>= 500 MB) inside the user folder.
            try
            {
                foreach (var fi in dirInfo.EnumerateFiles("*", flatOpts))
                {
                    ct.ThrowIfCancellationRequested();
                    if ((fi.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    long len;
                    try { len = fi.Length; }
                    catch { continue; }

                    if (len < MinOffloadBytes)
                        continue;

                    string ext = fi.Extension;
                    if (SkippedOffloadFileExtensions.Contains(ext))
                        continue;

                    string canonical = TryCanonicalPath(fi.FullName);
                    if (string.IsNullOrEmpty(canonical)) continue;
                    if (!SafeFs.IsLocalNoLinks(canonical) || !SafeFs.IsPlainOrWofFile(canonical) || SafeFs.IsProtectedSystemPath(canonical))
                        continue;
                    if (IsPathCovered(canonical, coveredPaths) || !seenSources.Add(canonical))
                        continue;

                    string fileKindLabel = ClassifyLargeFileLabel(ext, folderName);
                    output.Add(BuildOffloadItem(
                        allDrives,
                        drive,
                        sourcePath: canonical,
                        itemName: fi.Name,
                        bytes: len,
                        isFile: true,
                        profileCategoryLabel: categoryLabel,
                        kindLabel: fileKindLabel,
                        rbDisabled: rbDisabled,
                        rbMaxBytes: rbMaxBytes));
                }
            }
            catch { }

            // Direct heavy subfolders (>= 500 MB) inside the user folder.
            try
            {
                foreach (var sub in dirInfo.EnumerateDirectories("*", flatOpts))
                {
                    ct.ThrowIfCancellationRequested();
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    string canonical = TryCanonicalPath(sub.FullName);
                    if (string.IsNullOrEmpty(canonical)) continue;
                    if (!SafeFs.IsLocalNoLinks(canonical) || SafeFs.IsProtectedSystemPath(canonical) || IsProtectedUserFolderRoot(canonical))
                        continue;
                    if (HasProjectOrGameMarkers(canonical))
                        continue;
                    if (IsPathCovered(canonical, coveredPaths) || !seenSources.Add(canonical))
                        continue;

                    long bytes = DiskAnalyzer.MeasureFolder(canonical, ct);
                    if (bytes < MinOffloadBytes)
                        continue;

                    output.Add(BuildOffloadItem(
                        allDrives,
                        drive,
                        sourcePath: canonical,
                        itemName: sub.Name,
                        bytes: bytes,
                        isFile: false,
                        profileCategoryLabel: categoryLabel,
                        kindLabel: $"Папка в «{categoryLabel}»",
                        rbDisabled: rbDisabled,
                        rbMaxBytes: rbMaxBytes));
                }
            }
            catch { }
        }
    }

    private static SmartAuditItem BuildOffloadItem(
        IReadOnlyList<SmartAuditDriveSnapshot> allDrives,
        SmartAuditDriveSnapshot drive,
        string sourcePath,
        string itemName,
        long bytes,
        bool isFile,
        string? profileCategoryLabel,
        string kindLabel,
        bool rbDisabled,
        long? rbMaxBytes)
    {
        var destDrive = SuggestOffloadDestination(allDrives, drive.Letter, bytes);
        string? defaultTarget = destDrive != null
            ? BuildDefaultOffloadTargetPath($"{destDrive.Letter}:\\", drive.Letter, profileCategoryLabel, itemName)
            : null;

        string? rbWarning = null;
        if (rbDisabled)
        {
            rbWarning = $"Корзина на диске {drive.Letter}: отключена — отправка в Корзину недоступна (перенесите на другой диск или удалите вручную).";
        }
        else if (rbMaxBytes.HasValue && rbMaxBytes.Value > 0 && bytes > rbMaxBytes.Value)
        {
            rbWarning = $"Размер ({Sh.Size(bytes)}) больше лимита Корзины ({Sh.Size(rbMaxBytes.Value)}) — Windows не поместит объект в Корзину; перенесите на другой диск или удалите вручную.";
        }

        string driveKind = drive.IsSsd == true ? "SSD" : drive.IsSsd == false ? "HDD" : "Диск";
        string freeText = $"{drive.FreeBytes / BytesPerGb:0.0} ГБ свободно";
        string title = isFile
            ? $"{kindLabel} «{itemName}» на {drive.Letter}:"
            : $"{kindLabel} «{itemName}» на {drive.Letter}:";

        string locationHint = string.IsNullOrWhiteSpace(profileCategoryLabel)
            ? $"в корне диска {drive.Letter}:"
            : $"в «{profileCategoryLabel}»";

        string description = destDrive != null
            ? $"{driveKind} {drive.Letter}: занят на {drive.UsedPercent:0.0}% ({freeText}). Найдено {locationHint} ({Sh.Size(bytes)}) — можно перенести на {(destDrive.IsSsd == false ? "HDD" : "диск")} {destDrive.Letter}: или отправить в Корзину."
            : $"{driveKind} {drive.Letter}: занят на {drive.UsedPercent:0.0}% ({freeText}). Найдено {locationHint} ({Sh.Size(bytes)}) — подходящего свободного диска нет, можно отправить в Корзину или указать внешний диск.";

        string detail = $"Источник: {sourcePath}\nРазмер: {Sh.Size(bytes)}";
        if (!string.IsNullOrWhiteSpace(defaultTarget))
            detail += $"\nНазначение по умолчанию: {defaultTarget}\nПри переносе выполняется точная сверка размера в байтах перед удалением исходника.";
        else
            detail += "\nПри удалении объект отправляется только в Корзину (без тихого безвозвратного удаления).";

        return new SmartAuditItem
        {
            Id = $"offload-{drive.Letter}-{sourcePath.GetHashCode():X8}",
            Category = SmartAuditCategory.SsdPressure,
            Risk = SmartAuditRisk.Medium,
            Title = title,
            Description = description,
            Detail = detail,
            Bytes = bytes,
            RequiresAdmin = false,
            IsSelected = false,
            SourcePath = sourcePath,
            TargetPath = defaultTarget,
            DefaultMoveTargetPath = defaultTarget,
            CanEditTarget = true,
            CanSwitchMoveOrDelete = true,
            IsFileItem = isFile,
            OffloadCategoryLabel = profileCategoryLabel,
            RecycleBinWarning = rbWarning,
            ActionKind = defaultTarget != null
                ? SmartAuditActionKind.MoveToDrive
                : SmartAuditActionKind.DeleteToRecycleBin
        };
    }

    private static string ClassifyLargeFileLabel(string ext, string userFolderName)
    {
        if (DiskImageExtensions.Contains(ext))
            return "Образ диска";
        if (InstallerExtensions.Contains(ext) &&
            (userFolderName.Equals("Downloads", StringComparison.OrdinalIgnoreCase) ||
             userFolderName.Equals("Desktop", StringComparison.OrdinalIgnoreCase)))
            return "Крупный установщик";
        if (ArchiveExtensions.Contains(ext))
            return "Крупный архив";
        if (MediaExtensions.Contains(ext))
            return "Крупное видео / медиа";
        return "Крупный файл";
    }

    private static HashSet<string> CollectAlreadyCoveredPaths(SmartAuditReport report)
    {
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in report.Items)
        {
            if (item.Category is not (SmartAuditCategory.LocalAiModels
                or SmartAuditCategory.DownloadsInstallers
                or SmartAuditCategory.DevCaches))
                continue;

            bool fileOnlyTargets = item.TargetPaths is { Count: > 0 } &&
                item.ActionKind is SmartAuditActionKind.DeleteFiles or SmartAuditActionKind.DeleteToRecycleBin;

            if (!fileOnlyTargets)
                AddCanonical(covered, item.SourcePath);

            if (item.TargetPaths != null)
            {
                foreach (var p in item.TargetPaths)
                    AddCanonical(covered, p);
            }
        }
        return covered;

        static void AddCanonical(HashSet<string> set, string? raw)
        {
            string c = TryCanonicalPath(raw);
            if (!string.IsNullOrEmpty(c))
                set.Add(c);
        }
    }

    private static bool IsPathCovered(string canonicalPath, HashSet<string> coveredPaths)
    {
        if (coveredPaths.Contains(canonicalPath))
            return true;
        foreach (var existing in coveredPaths)
        {
            if (canonicalPath.StartsWith(existing + "\\", StringComparison.OrdinalIgnoreCase) ||
                existing.StartsWith(canonicalPath + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string TryCanonicalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        try { return Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return ""; }
    }

    private static bool HasProjectOrGameMarkers(string dir)
    {
        string name = Path.GetFileName(dir);
        if (name.Contains("osu", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("project", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("localai", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("trackbridge", StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            foreach (var marker in ProjectMarkerEntries)
            {
                if (Path.Exists(Path.Combine(dir, marker)))
                    return true;
            }
            if (Directory.EnumerateFiles(dir, "*.sln", SearchOption.TopDirectoryOnly).Any() ||
                Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly).Any())
                return true;
        }
        catch { return true; }

        return false;
    }

    private static bool IsMovableRootDataFolder(string folderPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return false;
        if (SafeFs.IsProtectedSystemPath(folderPath)) return false;
        if (!SafeFs.IsLocalNoLinks(folderPath)) return false;

        string normalized = folderPath.TrimEnd('\\');
        string name = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(name)) return false;

        // Only top-level folders directly under drive root; user profile subfolders are scanned separately.
        string? parent = Path.GetDirectoryName(normalized);
        if (string.IsNullOrEmpty(parent) || parent.Length > 3)
            return false;

        if (ExcludedRootFolders.Contains(name))
            return false;

        if (HasProjectOrGameMarkers(normalized))
            return false;

        bool keywordMatch = OffloadFolderKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));
        if (keywordMatch)
            return true;

        return HasDominantOffloadableFiles(normalized, ct);
    }

    private static bool HasDominantOffloadableFiles(string dir, CancellationToken ct)
    {
        long totalBytes = 0;
        long offloadBytes = 0;
        int checkedFiles = 0;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                if (++checkedFiles > 300) break;
                long len;
                try { len = fi.Length; } catch { continue; }
                totalBytes += len;
                if (OffloadableExtensions.Contains(fi.Extension))
                    offloadBytes += len;
            }
        }
        catch { return false; }

        return totalBytes > 0 && (double)offloadBytes / totalBytes >= 0.70;
    }

    /// <summary>
    /// Reads the per-volume Recycle Bin settings (NukeOnDelete flag and MaxCapacity in bytes)
    /// from HKCU BitBucket registry key for <paramref name="driveLetter"/>.
    /// </summary>
    internal static (bool Disabled, long? MaxCapacityBytes) QueryRecycleBinLimits(char driveLetter)
    {
        try
        {
            string mountPoint = $"{char.ToUpperInvariant(driveLetter)}:\\";
            var sb = new StringBuilder(128);
            if (!GetVolumeNameForVolumeMountPointW(mountPoint, sb, (uint)sb.Capacity))
                return (false, null);

            string volumeName = sb.ToString();
            int start = volumeName.IndexOf('{');
            int end = volumeName.IndexOf('}');
            if (start < 0 || end <= start)
                return (false, null);

            string guid = volumeName[start..(end + 1)];
            using var key = Registry.CurrentUser.OpenSubKey($@"{BitBucketVolumeRegPath}\{guid}");
            if (key == null)
                return (false, null);

            bool disabled = key.GetValue("NukeOnDelete") is int nuke && nuke != 0;
            long? maxBytes = null;
            if (key.GetValue("MaxCapacity") is int maxMb && maxMb > 0)
                maxBytes = maxMb * 1024L * 1024L;

            return (disabled, maxBytes);
        }
        catch
        {
            return (false, null);
        }
    }

    private static void ScanStartupFromDownloads(SmartAuditReport report, CancellationToken ct)
    {
        string downloadsDir = Path.Combine(CleanupPaths.Profile, "Downloads").TrimEnd('\\') + "\\";
        using var key = Registry.CurrentUser.OpenSubKey(HkcuRunPath);
        if (key == null) return;

        foreach (var valueName in key.GetValueNames())
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(valueName)) continue;
            if (key.GetValue(valueName) is not string rawCmd || string.IsNullOrWhiteSpace(rawCmd)) continue;

            string? exe = StartupInspector.ResolveExecutablePath(rawCmd)
                ?? StartupInspector.ParseCommandExecutable(rawCmd);
            if (string.IsNullOrWhiteSpace(exe)) continue;
            if (StartupInspector.IsHostWrapper(exe)) continue;
            if (!SafeFs.IsLocalNoLinks(exe)) continue;

            string fullExe;
            try { fullExe = Path.GetFullPath(exe); }
            catch { continue; }

            if (!fullExe.StartsWith(downloadsDir, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!File.Exists(fullExe))
                continue;

            string targetExe = SuggestToolDestination(fullExe);
            long size = 0;
            try { size = new FileInfo(fullExe).Length; } catch { }

            report.StartupDownloadsCount++;
            report.Items.Add(new SmartAuditItem
            {
                Id = $"startup-dl-{valueName}",
                Category = SmartAuditCategory.StartupFromDownloads,
                Risk = SmartAuditRisk.Medium,
                Title = $"Перенести автозапуск «{valueName}» из Загрузок",
                Description = $"Программа запускается из Downloads. Перенос в {Path.GetDirectoryName(targetExe)} защитит автозапуск при очистке Загрузок.",
                Detail = $"Текущий путь: {fullExe}\nКоманда: {rawCmd}\nНовый путь: {targetExe}",
                Bytes = size,
                RequiresAdmin = false,
                IsSelected = true,
                SourcePath = fullExe,
                TargetPath = targetExe,
                CanEditTarget = false,
                RegistryHive = "HKCU",
                RegistryPath = HkcuRunPath,
                RegistryName = valueName,
                OriginalCommand = rawCmd
            });
        }
    }

    private static void ScanDownloadsInstallers(SmartAuditReport report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in report.Items)
        {
            if (item.Category == SmartAuditCategory.LocalAiModels && item.TargetPaths != null)
            {
                foreach (var p in item.TargetPaths)
                {
                    string c = TryCanonicalPath(p);
                    if (!string.IsNullOrEmpty(c)) excluded.Add(c);
                }
            }
            else if (item.Category == SmartAuditCategory.StartupFromDownloads)
            {
                string c = TryCanonicalPath(item.SourcePath);
                if (!string.IsNullOrEmpty(c)) excluded.Add(c);
            }
        }

        List<DownloadsInstallerFinding> findings;
        try { findings = DevDiskAudit.ScanOldAndDuplicateDownloadsInstallers(excluded, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (установщики в Загрузках): " + ex.Message);
            return;
        }

        var rbLimitsByDrive = new Dictionary<char, (bool Disabled, long? MaxBytes)>();
        foreach (var f in findings)
        {
            if (f.FilePaths == null || f.FilePaths.Count == 0)
                continue;

            char letter = char.ToUpperInvariant(f.DriveLetter);
            if (!rbLimitsByDrive.TryGetValue(letter, out var rbLimit))
            {
                rbLimit = QueryRecycleBinLimits(letter);
                rbLimitsByDrive[letter] = rbLimit;
            }

            string? rbWarning = null;
            if (rbLimit.Disabled)
            {
                rbWarning = $"Корзина на диске {letter}: отключена — отправка в Корзину недоступна (удалите вручную).";
            }
            else if (rbLimit.MaxBytes.HasValue && rbLimit.MaxBytes.Value > 0 && f.Bytes > rbLimit.MaxBytes.Value)
            {
                rbWarning = $"Размер ({Sh.Size(f.Bytes)}) больше лимита Корзины ({Sh.Size(rbLimit.MaxBytes.Value)}) — Windows отклонит отправку в Корзину.";
            }

            bool singleFile = f.FilePaths.Count == 1;
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.DownloadsInstallers,
                Risk = SmartAuditRisk.Low,
                Title = f.Title,
                Description = f.Description,
                Detail = f.Detail,
                Bytes = f.Bytes,
                RequiresAdmin = false,
                IsSelected = f.IsDuplicate,
                SourcePath = singleFile ? f.FilePaths[0] : Path.GetDirectoryName(f.FilePaths[0]),
                IsFileItem = singleFile,
                TargetPaths = f.FilePaths,
                RecycleBinWarning = rbWarning,
                ActionKind = SmartAuditActionKind.DeleteToRecycleBin
            });
        }
    }

    private static void ScanDevCaches(SmartAuditReport report, IReadOnlyDictionary<string, string> envMap, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<DevCacheFinding> findings;
        try { findings = DevDiskAudit.ScanLargeDevCaches(envMap, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (кэши инструментов разработки): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.DevCaches,
                Risk = SmartAuditRisk.Low,
                Title = f.Title,
                Description = f.Description,
                Detail = f.Detail,
                Bytes = f.Bytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = f.CacheDirs.FirstOrDefault(),
                TargetPaths = f.CacheDirs,
                ActionKind = SmartAuditActionKind.ClearDevCache
            });
        }
    }

    private static void ScanWslDockerVhdx(SmartAuditReport report, IReadOnlyDictionary<string, string> envMap, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<WslVhdxFinding> findings;
        try { findings = DevDiskAudit.ScanWslDockerVhdx(envMap, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (виртуальные диски WSL2/Docker): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.WslDockerVhdx,
                Risk = SmartAuditRisk.Medium,
                Title = $"Сжать виртуальный диск {f.Label}",
                Description = f.Description,
                Detail = f.Detail,
                Bytes = f.Bytes,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = false,
                SourcePath = f.VhdxPath,
                IsFileItem = true,
                ActionKind = SmartAuditActionKind.CompactVhdx
            });
        }
    }

    private static void ScanBrokenStartupAndTasks(
        SmartAuditReport report,
        ISet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envMap,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<BrokenStartupFinding> findings;
        try
        {
            findings = SystemHygieneAudit.ScanBrokenStartupAndTasks(
                fixedDrives,
                envMap,
                report.PendingRebootReasons.Count > 0,
                ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (битая автозагрузка и планировщик): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            bool isTask = f.Kind == StartupBrokenKind.ScheduledTask;
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.BrokenStartupAndTasks,
                Risk = SmartAuditRisk.Low,
                Title = f.Title,
                Description = f.Description,
                Detail = f.Detail,
                Bytes = 0,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = false,
                RegistryHive = f.Hive,
                RegistryPath = f.RegistryPath,
                RegistryName = f.ValueName,
                TaskPath = f.TaskPath,
                OriginalCommand = f.RawCommand,
                StartupBrokenKind = f.Kind,
                MissingTarget = f.MissingTarget,
                ActionKind = isTask
                    ? SmartAuditActionKind.DisableTask
                    : SmartAuditActionKind.DeleteStartupEntry
            });
        }
    }

    private static void ScanBrokenServices(SmartAuditReport report, ISet<char> fixedDrives, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<BrokenServiceFinding> findings;
        try { findings = SystemHygieneAudit.ScanBrokenThirdPartyServices(fixedDrives, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (сломанные сторонние службы): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.BrokenServices,
                Risk = SmartAuditRisk.Medium,
                Title = $"Отключить сломанную службу «{f.DisplayName}»",
                Description = f.Description,
                Detail = f.Detail,
                Bytes = 0,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = false,
                ServiceName = f.ServiceName,
                ActionKind = SmartAuditActionKind.DisableService
            });
        }
    }

    private static void ScanPathDuplicates(SmartAuditReport report, IReadOnlyDictionary<string, string> envMap, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<PathDuplicateFinding> findings;
        try { findings = SystemHygieneAudit.ScanPathDuplicates(envMap, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (дубликаты PATH): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            bool isHklm = string.Equals(f.Hive, "HKLM", StringComparison.OrdinalIgnoreCase);
            string title = f.IsCrossHiveShadow
                ? "Убрать дубль System PATH из User PATH"
                : (isHklm ? "Убрать дубликат из System PATH" : "Убрать дубликат из User PATH");

            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.PathHygiene,
                Risk = f.RequiresAdmin ? SmartAuditRisk.Medium : SmartAuditRisk.Low,
                Title = title,
                Description = f.Description,
                Detail = f.Detail,
                Bytes = 0,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = !f.RequiresAdmin,
                RegistryHive = f.Hive,
                RegistryPath = f.RegistryPath,
                RegistryName = "Path",
                PathEntry = f.RawEntry,
                NormalizedPathKey = f.NormalizedKey,
                IsCrossHivePathDuplicate = f.IsCrossHiveShadow,
                ActionKind = SmartAuditActionKind.DeduplicatePath
            });
        }
    }

    private static void ScanBrokenDevEnvVars(
        SmartAuditReport report,
        ISet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envMap,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        List<BrokenDevEnvFinding> findings;
        try { findings = SystemHygieneAudit.ScanBrokenDevEnvVars(fixedDrives, envMap, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (битые переменные среды): " + ex.Message);
            return;
        }

        foreach (var f in findings)
        {
            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.PathHygiene,
                Risk = f.RequiresAdmin ? SmartAuditRisk.Medium : SmartAuditRisk.Low,
                Title = $"Удалить нерабочую переменную {f.VarName}",
                Description = f.Description,
                Detail = f.Detail,
                Bytes = 0,
                RequiresAdmin = f.RequiresAdmin,
                IsSelected = false,
                RegistryHive = f.Hive,
                RegistryPath = f.RegistryPath,
                RegistryName = f.VarName,
                ActionKind = SmartAuditActionKind.DeleteEnvVar
            });
        }
    }

    private static void ScanPathHygiene(
        SmartAuditReport report,
        HashSet<char> fixedDrives,
        IReadOnlyDictionary<string, string> envVars,
        CancellationToken ct)
    {
        var targets = new[]
        {
            (Hive: "HKCU", Path: HkcuEnvPath, Label: "User PATH", NeedsAdmin: false),
            (Hive: "HKLM", Path: HklmEnvPath, Label: "System PATH", NeedsAdmin: !Environment.IsPrivilegedProcess)
        };

        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (Reg.Get(target.Hive, target.Path, "Path") is not string rawPath || string.IsNullOrEmpty(rawPath))
                continue;

            var parts = rawPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var rawEntry in parts)
            {
                ct.ThrowIfCancellationRequested();
                report.TotalPathCount++;

                string expanded = ExpandEnvSoft(rawEntry, envVars);
                if (expanded.Contains('%'))
                    continue; // Unknown variable: never mark as dead.

                if (!SafeFs.IsLocal(expanded))
                    continue;

                char letter = char.ToUpperInvariant(expanded[0]);
                if (!fixedDrives.Contains(letter))
                    continue; // Removable or disconnected drive.

                bool exists;
                try { exists = Directory.Exists(expanded); }
                catch { continue; }

                if (exists) continue;

                report.DeadPathCount++;
                report.Items.Add(new SmartAuditItem
                {
                    Id = $"path-{target.Hive}-{rawEntry.GetHashCode():X8}",
                    Category = SmartAuditCategory.PathHygiene,
                    Risk = target.NeedsAdmin ? SmartAuditRisk.Medium : SmartAuditRisk.Low,
                    Title = $"Убрать нерабочий путь из {target.Label}",
                    Description = rawEntry,
                    Detail = $"Ветвь: {target.Hive}\\{target.Path}\\Path\nРаскрытый путь не найден: {expanded}",
                    Bytes = 0,
                    RequiresAdmin = target.NeedsAdmin,
                    IsSelected = !target.NeedsAdmin,
                    RegistryHive = target.Hive,
                    RegistryPath = target.Path,
                    RegistryName = "Path",
                    PathEntry = rawEntry
                });
            }
        }
    }

    private static void ScanSdkLeftovers(SmartAuditReport report, CancellationToken ct)
    {
        string profile = CleanupPaths.Profile;
        string localAppData = Path.Combine(profile, "AppData", "Local");
        string pythonRoot = Path.Combine(localAppData, "Programs", "Python");

        if (Directory.Exists(pythonRoot) && SafeFs.IsLocalNoLinks(pythonRoot))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(pythonRoot, "Python3*"))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!SafeFs.IsLocalNoLinks(dir)) continue;
                    string exe = Path.Combine(dir, "python.exe");
                    if (File.Exists(exe)) continue;

                    long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
                    string name = Path.GetFileName(dir);
                    report.Items.Add(new SmartAuditItem
                    {
                        Id = $"sdk-py-{name}",
                        Category = SmartAuditCategory.SdkLeftovers,
                        Risk = SmartAuditRisk.Low,
                        Title = $"Удалить остатки {name}",
                        Description = $"Папка без python.exe ({Sh.Size(bytes)}).",
                        Detail = $"Путь: {dir}\nИсполняемый файл python.exe отсутствует.",
                        Bytes = bytes,
                        RequiresAdmin = false,
                        IsSelected = true,
                        SourcePath = dir
                    });
                }
            }
            catch { }
        }

        string ollamaDir = Path.Combine(profile, ".ollama");
        if (Directory.Exists(ollamaDir) && SafeFs.IsLocalNoLinks(ollamaDir))
        {
            try
            {
                string modelsDir = Path.Combine(ollamaDir, "models");
                bool hasModels = Directory.Exists(modelsDir) &&
                                 Directory.EnumerateFiles(modelsDir, "*", SearchOption.AllDirectories).Any();
                if (!hasModels)
                {
                    long bytes = DiskAnalyzer.MeasureFolder(ollamaDir, ct);
                    if (bytes < 5L * 1024 * 1024)
                    {
                        report.Items.Add(new SmartAuditItem
                        {
                            Id = "sdk-ollama-empty",
                            Category = SmartAuditCategory.SdkLeftovers,
                            Risk = SmartAuditRisk.Low,
                            Title = "Удалить пустой хвост .ollama",
                            Description = $"Папка без моделей Ollama ({Sh.Size(bytes)}).",
                            Detail = $"Путь: {ollamaDir}\nМодели не найдены.",
                            Bytes = bytes,
                            RequiresAdmin = false,
                            IsSelected = false,
                            SourcePath = ollamaDir
                        });
                    }
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// Scans for local AI models, incomplete model downloads, browser on-device AI models,
    /// hidden weights inside games/apps, AI updater caches, orphaned DeepSeek data, and redundant installers.
    /// </summary>
    private static void ScanLocalAiModels(SmartAuditReport report, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string profile = CleanupPaths.Profile;
        var ctx = new AiScanContext
        {
            Profile = profile,
            LocalAppData = Path.Combine(profile, "AppData", "Local"),
            LocalLowAppData = Path.Combine(profile, "AppData", "LocalLow"),
            RoamingAppData = Path.Combine(profile, "AppData", "Roaming"),
            DocumentsDir = Path.Combine(profile, "Documents"),
            DownloadsDir = Path.Combine(profile, "Downloads"),
            EnvMap = BuildSoftEnvMap()
        };

        var aiItems = new List<SmartAuditItem>();

        // Group 1: Incomplete Ollama model downloads (>= 50 MB).
        var ollamaRoots = ResolveOllamaModelRoots(ctx, ct);
        ScanOllamaIncompleteDownloads(ctx, ollamaRoots, aiItems, ct);

        // Group 2: Downloaded local models & caches of popular AI engines + Ollama program itself (>= 100 MB).
        ScanOllamaReadyModels(ctx, ollamaRoots, aiItems, ct);
        ScanOllamaProgram(ctx, aiItems, ct);
        ScanHuggingFaceCaches(ctx, aiItems, ct);
        ScanKnownAiEngineCaches(ctx, aiItems, ct);

        // Group 3: Built-in browser on-device AI models (>= 100 MB).
        ScanBrowserOnDeviceAiModels(ctx, aiItems, ct);

        // Group 5: Updater caches, orphaned DeepSeek data, and large AI installers in Downloads (>= 100 MB).
        // Executed before Group 4 so all checked directories are registered in ctx.CheckedDirs.
        ScanAiUpdaterCaches(ctx, aiItems, ct);
        ScanOrphanedDeepSeekData(ctx, aiItems, ct);
        ScanRedundantAiInstallers(ctx, aiItems, ct);

        // Group 4: Hidden local model weights inside games, apps, Documents, and Downloads (>= 100 MB).
        ScanHiddenLocalModels(ctx, aiItems, ct);

        foreach (var item in aiItems
            .OrderByDescending(i => i.IsSelected)
            .ThenByDescending(i => i.Bytes))
        {
            report.Items.Add(item);
        }
    }

    private static List<(string Root, bool IsDefault)> ResolveOllamaModelRoots(AiScanContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var roots = new List<(string Root, bool IsDefault)>();
        var seenCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPhysical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string defaultOllamaRoot = Path.Combine(ctx.Profile, ".ollama");
        ctx.RegisterCheckedDir(defaultOllamaRoot);

        void TryAddRoot(string? rawPath, bool isDefault)
        {
            if (!TryNormalizeSafeExistingDir(rawPath, out string canonical))
                return;
            string? physical = SafeFs.RootFinal(canonical);
            if (!seenCanonical.Add(canonical))
                return;
            if (!string.IsNullOrEmpty(physical) && !seenPhysical.Add(physical))
                return;
            ctx.RegisterCheckedDir(canonical);
            roots.Add((canonical, isDefault));
        }

        TryAddRoot(Path.Combine(defaultOllamaRoot, "models"), isDefault: true);

        string? envModels = GetExpandedEnvPath("OLLAMA_MODELS", ctx.EnvMap);
        if (!string.IsNullOrWhiteSpace(envModels))
            TryAddRoot(envModels, isDefault: false);

        return roots;
    }

    private static void ScanOllamaIncompleteDownloads(
        AiScanContext ctx,
        IReadOnlyList<(string Root, bool IsDefault)> ollamaRoots,
        List<SmartAuditItem> items,
        CancellationToken ct)
    {
        foreach (var (modelsRoot, isDefault) in ollamaRoots)
        {
            ct.ThrowIfCancellationRequested();
            string blobsDir = Path.Combine(modelsRoot, "blobs");
            if (!TryNormalizeSafeExistingDir(blobsDir, out string canonicalBlobs))
                continue;

            var partialFiles = new List<FoundFileEntry>();
            long totalBytes = 0;

            try
            {
                var opts = new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (var fi in new DirectoryInfo(canonicalBlobs).EnumerateFiles("*-partial*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!TryNormalizeSafeExistingFile(fi.FullName, out string canonicalFile))
                        continue;

                    long len;
                    DateTime mtime;
                    try
                    {
                        len = fi.Length;
                        mtime = fi.LastWriteTimeUtc;
                    }
                    catch { continue; }

                    if (len <= 0) continue;
                    totalBytes += len;
                    partialFiles.Add(new FoundFileEntry(canonicalFile, len, mtime));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { continue; }

            if (totalBytes < MinPartialAiDownloadBytes || partialFiles.Count == 0)
                continue;

            foreach (var f in partialFiles)
                ctx.CountedPartialFiles.Add(f.Path);

            string titleSuffix = isDefault ? "" : $" ({FormatLocationTag(canonicalBlobs)})";
            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-ollama-partial", canonicalBlobs),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Low,
                Title = $"Удалить недокачанные файлы моделей Ollama{titleSuffix}",
                Description = $"Остались незавершённые загрузки моделей ({partialFiles.Count} шт., {Sh.Size(totalBytes)}). Их безопасно удалить.",
                Detail = $"Папка: {canonicalBlobs}\nФайлы незавершённых загрузок:\n{FormatFileListForDetail(partialFiles)}\nЭти временные фрагменты остаются после прерванного скачивания модели и больше не нужны.",
                Bytes = totalBytes,
                RequiresAdmin = false,
                IsSelected = true,
                SourcePath = canonicalBlobs,
                ActionKind = SmartAuditActionKind.DeleteFiles,
                TargetPaths = partialFiles.Select(f => f.Path).ToList(),
                LockedHintAppName = "Ollama"
            });
        }
    }

    private static void ScanOllamaReadyModels(
        AiScanContext ctx,
        IReadOnlyList<(string Root, bool IsDefault)> ollamaRoots,
        List<SmartAuditItem> items,
        CancellationToken ct)
    {
        foreach (var (modelsRoot, isDefault) in ollamaRoots)
        {
            ct.ThrowIfCancellationRequested();

            var excludedInRoot = ctx.CountedPartialFiles
                .Where(p => p.StartsWith(modelsRoot + "\\", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var excludedSet = excludedInRoot.Count > 0
                ? new HashSet<string>(excludedInRoot, StringComparer.OrdinalIgnoreCase)
                : null;

            long readyBytes = MeasureDirectoryBytesExcluding(modelsRoot, excludedSet, ct);
            if (readyBytes < MinLocalAiBytes)
                continue;

            string titleSuffix = isDefault ? "" : $" ({FormatLocationTag(modelsRoot)})";
            string extraNote = excludedInRoot.Count > 0
                ? "\nНедокачанные файлы из этой же папки вынесены отдельным пунктом."
                : "";

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-ollama-models", modelsRoot),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Medium,
                Title = $"Удалить скачанные модели Ollama{titleSuffix}",
                Description = $"Локальные модели Ollama занимают {Sh.Size(readyBytes)}. При необходимости их можно скачать заново.",
                Detail = $"Путь: {modelsRoot}\nУдаляются скачанные файлы моделей. Сама программа Ollama останется установленной.{extraNote}",
                Bytes = readyBytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = modelsRoot,
                ActionKind = SmartAuditActionKind.DeleteDirectories,
                TargetPaths = new List<string> { modelsRoot },
                ExcludedPaths = excludedInRoot.Count > 0 ? excludedInRoot : null,
                LockedHintAppName = "Ollama"
            });
        }
    }

    private static void ScanOllamaProgram(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string progDir = Path.Combine(ctx.LocalAppData, "Programs", "Ollama");
        string localDataDir = Path.Combine(ctx.LocalAppData, "Ollama");
        string roamingAppExe = Path.Combine(ctx.RoamingAppData, "ollama app.exe");

        ctx.RegisterCheckedDir(progDir);
        ctx.RegisterCheckedDir(localDataDir);

        if (!TryNormalizeSafeExistingDir(progDir, out string canonicalProgDir))
            return;

        var existingPaths = new List<(string Path, long Bytes)>();
        long progBytes = DiskAnalyzer.MeasureFolder(canonicalProgDir, ct);
        existingPaths.Add((canonicalProgDir, progBytes));
        long totalBytes = progBytes;

        if (TryNormalizeSafeExistingDir(localDataDir, out string canonicalLocalDir))
        {
            long localBytes = DiskAnalyzer.MeasureFolder(canonicalLocalDir, ct);
            existingPaths.Add((canonicalLocalDir, localBytes));
            totalBytes += localBytes;
        }

        if (TryNormalizeSafeExistingFile(roamingAppExe, out string canonicalRoamingFile))
        {
            long fileBytes = GetFileLengthSafe(canonicalRoamingFile);
            existingPaths.Add((canonicalRoamingFile, fileBytes));
            totalBytes += fileBytes;
        }
        else if (TryNormalizeSafeExistingDir(roamingAppExe, out string canonicalRoamingDir))
        {
            ctx.RegisterCheckedDir(canonicalRoamingDir);
            long dirBytes = DiskAnalyzer.MeasureFolder(canonicalRoamingDir, ct);
            existingPaths.Add((canonicalRoamingDir, dirBytes));
            totalBytes += dirBytes;
        }

        if (totalBytes < MinLocalAiBytes)
            return;

        string uninsCandidate = Path.Combine(canonicalProgDir, "unins000.exe");
        string? validUninstaller = TryNormalizeSafeExistingFile(uninsCandidate, out string canonicalUnins)
            ? canonicalUnins
            : null;

        var detailLines = new List<string> { "Будут удалены программа и служебные файлы Ollama:" };
        foreach (var (p, b) in existingPaths)
            detailLines.Add($"• {p} ({Sh.Size(b)})");
        detailLines.Add(validUninstaller != null
            ? $"Сначала будет запущено тихое штатное удаление ({validUninstaller}), затем безопасно очистятся оставшиеся файлы."
            : "Штатный файл удаления не найден, поэтому папки программы будут очищены напрямую.");
        detailLines.Add("Скачанные модели в папке .ollama удаляются отдельным пунктом.");

        items.Add(new SmartAuditItem
        {
            Id = "ai-ollama-program",
            Category = SmartAuditCategory.LocalAiModels,
            Risk = SmartAuditRisk.Medium,
            Title = "Удалить программу Ollama",
            Description = $"Установленная программа Ollama и её служебные файлы занимают {Sh.Size(totalBytes)}.",
            Detail = string.Join("\n", detailLines),
            Bytes = totalBytes,
            RequiresAdmin = false,
            IsSelected = false,
            SourcePath = canonicalProgDir,
            ActionKind = SmartAuditActionKind.UninstallAppAndClean,
            TargetPaths = existingPaths.Select(x => x.Path).ToList(),
            UninstallerPath = validUninstaller,
            UninstallerArgs = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            LockedHintAppName = "Ollama"
        });
    }

    private static void ScanHuggingFaceCaches(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var rawCandidates = new List<string>();
        string? hubCacheEnv = GetExpandedEnvPath("HUGGINGFACE_HUB_CACHE", ctx.EnvMap);
        if (!string.IsNullOrWhiteSpace(hubCacheEnv))
            rawCandidates.Add(hubCacheEnv);

        string? hfHomeEnv = GetExpandedEnvPath("HF_HOME", ctx.EnvMap);
        if (!string.IsNullOrWhiteSpace(hfHomeEnv))
        {
            string hfHomeHub = Path.Combine(hfHomeEnv, "hub");
            if (TryNormalizeSafeExistingDir(hfHomeHub, out string canonicalHfHomeHub))
                rawCandidates.Add(canonicalHfHomeHub);
            else if (TryNormalizeSafeExistingDir(hfHomeEnv, out string canonicalHfHome))
                rawCandidates.Add(canonicalHfHome);

            if (TryNormalizeSafeExistingDir(hfHomeEnv, out string canonicalHomeForSkip))
                ctx.RegisterCheckedDir(canonicalHomeForSkip);
        }

        string defaultHub = Path.Combine(ctx.Profile, ".cache", "huggingface", "hub");
        rawCandidates.Add(defaultHub);
        ctx.RegisterCheckedDir(Path.Combine(ctx.Profile, ".cache", "huggingface"));

        var uniqueDirs = DeduplicateDirectoriesNoOverlap(rawCandidates);
        foreach (var dir in uniqueDirs)
        {
            ct.ThrowIfCancellationRequested();
            ctx.RegisterCheckedDir(dir);

            long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
            if (bytes < MinLocalAiBytes)
                continue;

            bool isDefault = string.Equals(dir, Path.GetFullPath(defaultHub).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            string suffix = isDefault ? "" : $" ({FormatLocationTag(dir)})";

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-hf-cache", dir),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Medium,
                Title = $"Очистить кэш моделей Hugging Face{suffix}",
                Description = $"Скачанные локальные модели занимают {Sh.Size(bytes)}. При следующем запуске нужные файлы загрузятся снова.",
                Detail = $"Путь: {dir}\nВ этой папке хранятся скачанные локальные модели и кэш Hugging Face.",
                Bytes = bytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = dir,
                ActionKind = SmartAuditActionKind.DeleteDirectories,
                TargetPaths = new List<string> { dir },
                LockedHintAppName = null
            });
        }
    }

    private static void ScanKnownAiEngineCaches(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        var specs = new (string IdPrefix, string Title, string EngineNote, string? LockApp, string[] Paths)[]
        {
            (
                "ai-lmstudio",
                "Удалить модели LM Studio",
                "Локальные модели LM Studio",
                "LM Studio",
                new[]
                {
                    Path.Combine(ctx.Profile, ".lmstudio", "models"),
                    Path.Combine(ctx.Profile, ".cache", "lm-studio", "models")
                }
            ),
            (
                "ai-gpt4all",
                "Удалить модели GPT4All",
                "Локальные модели GPT4All",
                "GPT4All",
                new[]
                {
                    Path.Combine(ctx.LocalAppData, "nomic.ai", "GPT4All")
                }
            ),
            (
                "ai-jan",
                "Удалить модели Jan",
                "Локальные модели Jan",
                "Jan",
                new[]
                {
                    Path.Combine(ctx.Profile, "jan", "models"),
                    Path.Combine(ctx.RoamingAppData, "Jan", "data", "models")
                }
            ),
            (
                "ai-torch",
                "Очистить кэш нейросетей PyTorch",
                "Локальный кэш моделей PyTorch",
                null,
                new[] { Path.Combine(ctx.Profile, ".cache", "torch") }
            ),
            (
                "ai-whisper",
                "Очистить кэш моделей Whisper",
                "Локальные модели распознавания речи Whisper",
                null,
                new[] { Path.Combine(ctx.Profile, ".cache", "whisper") }
            ),
            (
                "ai-clip",
                "Очистить кэш моделей CLIP",
                "Локальный кэш моделей CLIP",
                null,
                new[] { Path.Combine(ctx.Profile, ".cache", "clip") }
            ),
            (
                "ai-modelscope",
                "Очистить кэш моделей ModelScope",
                "Локальный кэш моделей ModelScope",
                null,
                new[] { Path.Combine(ctx.Profile, ".cache", "modelscope") }
            ),
            (
                "ai-insightface",
                "Очистить модели InsightFace",
                "Локальные модели InsightFace",
                null,
                new[] { Path.Combine(ctx.Profile, ".insightface") }
            ),
            (
                "ai-easyocr",
                "Очистить модели EasyOCR",
                "Локальные модели распознавания текста EasyOCR",
                null,
                new[] { Path.Combine(ctx.Profile, ".EasyOCR") }
            ),
            (
                "ai-paddleocr",
                "Очистить модели PaddleOCR",
                "Локальные модели распознавания текста PaddleOCR",
                null,
                new[] { Path.Combine(ctx.Profile, ".paddleocr") }
            )
        };

        foreach (var spec in specs)
        {
            ct.ThrowIfCancellationRequested();
            var uniqueDirs = DeduplicateDirectoriesNoOverlap(spec.Paths);
            foreach (var dir in uniqueDirs)
                ctx.RegisterCheckedDir(dir);

            var heavyDirs = new List<(string Path, long Bytes)>();
            long totalBytes = 0;

            foreach (var dir in uniqueDirs)
            {
                ct.ThrowIfCancellationRequested();
                long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
                if (bytes <= 0) continue;
                heavyDirs.Add((dir, bytes));
                totalBytes += bytes;
            }

            if (totalBytes < MinLocalAiBytes || heavyDirs.Count == 0)
                continue;

            string pathsDetail = heavyDirs.Count == 1
                ? $"Путь: {heavyDirs[0].Path}"
                : "Пути:\n" + string.Join("\n", heavyDirs.Select(d => $"• {d.Path} ({Sh.Size(d.Bytes)})"));

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId(spec.IdPrefix, heavyDirs[0].Path),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Medium,
                Title = spec.Title,
                Description = $"{spec.EngineNote} занимают {Sh.Size(totalBytes)}. При следующем запуске нужные файлы можно скачать заново.",
                Detail = $"{pathsDetail}\nЕсли вы больше не используете эти модели, папку можно безопасно очистить.",
                Bytes = totalBytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = heavyDirs[0].Path,
                ActionKind = SmartAuditActionKind.DeleteDirectories,
                TargetPaths = heavyDirs.Select(d => d.Path).ToList(),
                LockedHintAppName = spec.LockApp
            });
        }
    }

    private static void ScanBrowserOnDeviceAiModels(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // Google Chrome channels (Stable, Beta, Dev, SxS/Canary).
        string googleRoot = Path.Combine(ctx.LocalAppData, "Google");
        if (TryNormalizeExistingTraversalRoot(googleRoot, out string canonicalGoogle))
        {
            foreach (var channelDir in EnumerateDirectSubdirsSafe(canonicalGoogle, "Chrome*", ct))
            {
                ct.ThrowIfCancellationRequested();
                string modelDir = Path.Combine(channelDir, "User Data", "OptGuideOnDeviceModel");
                if (!TryNormalizeSafeExistingDir(modelDir, out string canonicalModelDir))
                    continue;

                ctx.RegisterCheckedDir(canonicalModelDir);
                long bytes = DiskAnalyzer.MeasureFolder(canonicalModelDir, ct);
                if (bytes < MinLocalAiBytes)
                    continue;

                string folderName = Path.GetFileName(channelDir);
                string browserName = FormatChromeChannelName(folderName);
                string lockName = string.Equals(folderName, "Chrome", StringComparison.OrdinalIgnoreCase)
                    ? "Chrome"
                    : browserName;

                items.Add(new SmartAuditItem
                {
                    Id = BuildAiItemId("ai-browser-chrome", canonicalModelDir),
                    Category = SmartAuditCategory.LocalAiModels,
                    Risk = SmartAuditRisk.Medium,
                    Title = $"Удалить встроенную ИИ-модель {browserName}",
                    Description = $"Встроенная локальная модель браузера занимает {Sh.Size(bytes)}. Можно освободить место, если вы не пользуетесь ИИ-функциями браузера.",
                    Detail = $"Путь: {canonicalModelDir}\nВнимание: браузер может скачать эту модель снова после обновления или перезапуска, если не отключить флаг chrome://flags/#optimization-guide-on-device-model.",
                    Bytes = bytes,
                    RequiresAdmin = false,
                    IsSelected = false,
                    SourcePath = canonicalModelDir,
                    ActionKind = SmartAuditActionKind.DeleteDirectories,
                    TargetPaths = new List<string> { canonicalModelDir },
                    LockedHintAppName = lockName
                });
            }
        }

        // Microsoft Edge channels (Stable, Beta, Dev, SxS/Canary).
        string msRoot = Path.Combine(ctx.LocalAppData, "Microsoft");
        if (TryNormalizeExistingTraversalRoot(msRoot, out string canonicalMs))
        {
            foreach (var channelDir in EnumerateDirectSubdirsSafe(canonicalMs, "Edge*", ct))
            {
                ct.ThrowIfCancellationRequested();
                string userData = Path.Combine(channelDir, "User Data");
                var candidates = new[]
                {
                    Path.Combine(userData, "OptGuideOnDeviceModel"),
                    Path.Combine(userData, "EdgeOnDeviceModel")
                };

                var foundDirs = new List<(string Path, long Bytes)>();
                long totalBytes = 0;

                foreach (var dir in DeduplicateDirectoriesNoOverlap(candidates))
                {
                    ct.ThrowIfCancellationRequested();
                    ctx.RegisterCheckedDir(dir);
                    long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
                    if (bytes <= 0) continue;
                    foundDirs.Add((dir, bytes));
                    totalBytes += bytes;
                }

                if (totalBytes < MinLocalAiBytes || foundDirs.Count == 0)
                    continue;

                string folderName = Path.GetFileName(channelDir);
                string browserName = FormatEdgeChannelName(folderName);
                string pathsDetail = foundDirs.Count == 1
                    ? $"Путь: {foundDirs[0].Path}"
                    : "Пути:\n" + string.Join("\n", foundDirs.Select(d => $"• {d.Path} ({Sh.Size(d.Bytes)})"));

                items.Add(new SmartAuditItem
                {
                    Id = BuildAiItemId("ai-browser-edge", foundDirs[0].Path),
                    Category = SmartAuditCategory.LocalAiModels,
                    Risk = SmartAuditRisk.Medium,
                    Title = $"Удалить встроенную ИИ-модель {browserName}",
                    Description = $"Встроенная локальная модель браузера занимает {Sh.Size(totalBytes)}. Можно освободить место, если вы не пользуетесь ИИ-функциями браузера.",
                    Detail = $"{pathsDetail}\nВнимание: браузер может скачать эту модель снова после обновления или перезапуска, если не отключить флаг edge://flags/#optimization-guide-on-device-model (в Chrome аналогичный флаг: chrome://flags/#optimization-guide-on-device-model).",
                    Bytes = totalBytes,
                    RequiresAdmin = false,
                    IsSelected = false,
                    SourcePath = foundDirs[0].Path,
                    ActionKind = SmartAuditActionKind.DeleteDirectories,
                    TargetPaths = foundDirs.Select(d => d.Path).ToList(),
                    LockedHintAppName = browserName
                });
            }
        }
    }

    private static void ScanAiUpdaterCaches(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryNormalizeExistingTraversalRoot(ctx.LocalAppData, out string canonicalLocal))
            return;

        var knownUpdaterLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["@deepseek-aidsh-desktop-updater"] = "DeepSeek",
            ["lm-studio-updater"] = "LM Studio",
            ["jan-updater"] = "Jan",
            ["ollama-updater"] = "Ollama",
            ["gpt4all-updater"] = "GPT4All",
            ["anythingllm-desktop-updater"] = "AnythingLLM",
            ["msty-updater"] = "Msty"
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in EnumerateDirectSubdirsSafe(canonicalLocal, "*", ct))
        {
            ct.ThrowIfCancellationRequested();
            string name = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(name)) continue;

            string? appLabel = null;
            if (knownUpdaterLabels.TryGetValue(name, out string? mapped))
                appLabel = mapped;
            else if (name.Contains("deepseek", StringComparison.OrdinalIgnoreCase) &&
                     name.Contains("updater", StringComparison.OrdinalIgnoreCase))
                appLabel = "DeepSeek";

            if (appLabel == null)
                continue;

            if (!TryNormalizeSafeExistingDir(dir, out string canonicalDir) || !seen.Add(canonicalDir))
                continue;

            ctx.RegisterCheckedDir(canonicalDir);
            long bytes = DiskAnalyzer.MeasureFolder(canonicalDir, ct);
            if (bytes < MinLocalAiBytes)
                continue;

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-updater-cache", canonicalDir),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Low,
                Title = $"Очистить кэш обновлений {appLabel}",
                Description = $"Временные файлы загруженных обновлений занимают {Sh.Size(bytes)}. Их безопасно удалить.",
                Detail = $"Путь: {canonicalDir}\nПапка хранит скачанные установщики обновлений. Установленная программа продолжит работать нормально.",
                Bytes = bytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = canonicalDir,
                ActionKind = SmartAuditActionKind.DeleteDirectories,
                TargetPaths = new List<string> { canonicalDir },
                LockedHintAppName = appLabel
            });
        }
    }

    private static void ScanOrphanedDeepSeekData(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var candidateDirs = new[]
        {
            Path.Combine(ctx.Profile, ".dsh"),
            Path.Combine(ctx.LocalAppData, "DeepSeekHarness"),
            Path.Combine(ctx.RoamingAppData, "@deepseek-ai")
        };

        var existingDirs = DeduplicateDirectoriesNoOverlap(candidateDirs);
        foreach (var dir in existingDirs)
            ctx.RegisterCheckedDir(dir);

        if (existingDirs.Count == 0)
            return;

        if (IsDeepSeekInstalled(ctx))
            return;

        var measured = new List<(string Path, long Bytes)>();
        long totalBytes = 0;

        foreach (var dir in existingDirs)
        {
            ct.ThrowIfCancellationRequested();
            long bytes = DiskAnalyzer.MeasureFolder(dir, ct);
            if (bytes <= 0) continue;
            measured.Add((dir, bytes));
            totalBytes += bytes;
        }

        if (totalBytes < MinLocalAiBytes || measured.Count == 0)
            return;

        string detail = "Найдены папки данных удалённой программы DeepSeek:\n" +
            string.Join("\n", measured.Select(m => $"• {m.Path} ({Sh.Size(m.Bytes)})")) +
            "\nСама программа DeepSeek не найдена среди установленных приложений.";

        items.Add(new SmartAuditItem
        {
            Id = "ai-deepseek-orphan",
            Category = SmartAuditCategory.LocalAiModels,
            Risk = SmartAuditRisk.Low,
            Title = "Удалить оставшиеся данные DeepSeek",
            Description = $"Программа DeepSeek не установлена, но её данные занимают {Sh.Size(totalBytes)}.",
            Detail = detail,
            Bytes = totalBytes,
            RequiresAdmin = false,
            IsSelected = true,
            SourcePath = measured[0].Path,
            ActionKind = SmartAuditActionKind.DeleteDirectories,
            TargetPaths = measured.Select(m => m.Path).ToList(),
            LockedHintAppName = "DeepSeek"
        });
    }

    private static void ScanRedundantAiInstallers(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryNormalizeExistingTraversalRoot(ctx.DownloadsDir, out string canonicalDownloads))
            return;

        var grouped = new Dictionary<string, List<FoundFileEntry>>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var fi in new DirectoryInfo(canonicalDownloads).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                string ext = fi.Extension;
                if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".msi", StringComparison.OrdinalIgnoreCase))
                    continue;

                long len;
                DateTime mtime;
                try
                {
                    len = fi.Length;
                    mtime = fi.LastWriteTimeUtc;
                }
                catch { continue; }

                if (len < MinLocalAiBytes)
                    continue;

                string? family = MatchAiInstallerFamily(fi.Name);
                if (family == null)
                    continue;

                if (!TryNormalizeSafeExistingFile(fi.FullName, out string canonicalFile))
                    continue;

                if (!grouped.TryGetValue(family, out var list))
                {
                    list = new List<FoundFileEntry>();
                    grouped[family] = list;
                }
                list.Add(new FoundFileEntry(canonicalFile, len, mtime));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { return; }

        DateTime staleCutoffUtc = DateTime.UtcNow.AddDays(-30);

        foreach (var (family, files) in grouped)
        {
            ct.ThrowIfCancellationRequested();
            if (files.Count == 0) continue;

            bool installed = IsAiAppFamilyInstalled(ctx, family);
            List<FoundFileEntry> redundant;
            string reason;

            if (installed)
            {
                redundant = files.OrderByDescending(f => f.Length).ToList();
                reason = $"Программа {family} уже установлена, поэтому файл установщика больше не нужен.";
            }
            else if (files.Count >= 2)
            {
                redundant = files
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(1)
                    .ToList();
                reason = $"В папке «Загрузки» есть более новая копия установщика {family}.";
            }
            else if (files[0].LastWriteTimeUtc <= staleCutoffUtc)
            {
                redundant = files;
                reason = $"Установщик {family} хранится в папке «Загрузки» дольше 30 дней.";
            }
            else
            {
                continue;
            }

            long totalBytes = redundant.Sum(f => f.Length);
            if (totalBytes < MinLocalAiBytes)
                continue;

            string title = redundant.Count == 1
                ? $"Удалить установщик {family} из Загрузок"
                : $"Удалить установщики {family} из Загрузок ({redundant.Count} шт.)";

            string descReason = installed
                ? "Программа уже установлена."
                : files.Count >= 2
                    ? "В Загрузках есть более свежая версия установщика."
                    : "Старый файл установщика в Загрузках.";

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-installer", family + "|" + redundant[0].Path),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Low,
                Title = title,
                Description = $"Крупный файл установщика занимает {Sh.Size(totalBytes)}. {descReason}",
                Detail = $"Папка: {canonicalDownloads}\nФайлы к удалению:\n{FormatFileListForDetail(redundant)}\n{reason}",
                Bytes = totalBytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = canonicalDownloads,
                ActionKind = SmartAuditActionKind.DeleteFiles,
                TargetPaths = redundant.Select(f => f.Path).ToList(),
                LockedHintAppName = null
            });
        }
    }

    private static void ScanHiddenLocalModels(AiScanContext ctx, List<SmartAuditItem> items, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var scanRoots = new (string Path, string Label, bool IsAppData)[]
        {
            (ctx.LocalLowAppData, "AppData\\LocalLow", true),
            (ctx.LocalAppData, "AppData\\Local", true),
            (ctx.RoamingAppData, "AppData\\Roaming", true),
            (ctx.DocumentsDir, "Документы", false),
            (ctx.DownloadsDir, "Загрузки", false)
        };

        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = new Dictionary<string, (string ScanRoot, string ScanRootLabel, bool IsAppData, List<FoundFileEntry> Files)>(
            StringComparer.OrdinalIgnoreCase);

        var enumOpts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        foreach (var (rawRoot, rootLabel, isAppData) in scanRoots)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryNormalizeExistingTraversalRoot(rawRoot, out string canonicalRoot))
                continue;

            int rootDepth = CountPathSeparators(canonicalRoot);
            int entryCounter = 0;

            try
            {
                var enumerable = new FileSystemEnumerable<(string Path, long Length, DateTime LastWriteUtc)>(
                    canonicalRoot,
                    (ref FileSystemEntry entry) =>
                    {
                        string fullPath = Path.Combine(entry.Directory.ToString(), entry.FileName.ToString());
                        return (fullPath, entry.Length, entry.LastWriteTimeUtc.UtcDateTime);
                    },
                    enumOpts)
                {
                    ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                            return false;

                        string dirName = entry.FileName.ToString();
                        if (HiddenModelSkipDirNames.Contains(dirName))
                            return false;

                        string parentDir = entry.Directory.ToString();
                        int childDepth = CountPathSeparators(parentDir) - rootDepth + 1;
                        if (childDepth > HiddenModelMaxDepth)
                            return false;

                        if (ShouldSkipHiddenModelSubdir(canonicalRoot, parentDir, dirName, ctx))
                            return false;

                        string fullDir = Path.Combine(parentDir, dirName);
                        return !ctx.IsAlreadyCheckedDir(fullDir);
                    },
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    {
                        if ((++entryCounter & 0xFF) == 0)
                            ct.ThrowIfCancellationRequested();

                        if (entry.IsDirectory)
                            return false;
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                            return false;
                        if (entry.Length < MinLocalAiBytes)
                            return false;

                        return IsHiddenModelWeightFileName(entry.FileName);
                    }
                };

                foreach (var hit in enumerable)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!TryNormalizeSafeExistingFile(hit.Path, out string canonicalFile))
                        continue;
                    if (!seenFiles.Add(canonicalFile))
                        continue;

                    string? parentFolder = Path.GetDirectoryName(canonicalFile);
                    if (string.IsNullOrWhiteSpace(parentFolder))
                        continue;

                    string canonicalFolder = parentFolder.TrimEnd('\\');
                    if (!groups.TryGetValue(canonicalFolder, out var bucket))
                    {
                        bucket = (canonicalRoot, rootLabel, isAppData, new List<FoundFileEntry>());
                        groups[canonicalFolder] = bucket;
                    }
                    bucket.Files.Add(new FoundFileEntry(canonicalFile, hit.Length, hit.LastWriteUtc));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Ignore inaccessible roots safely.
            }
        }

        foreach (var (folderPath, bucket) in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (bucket.Files.Count == 0) continue;

            long totalBytes = bucket.Files.Sum(f => f.Length);
            if (totalBytes < MinLocalAiBytes)
                continue;

            string label = DeriveFriendlyModelGroupLabel(folderPath, bucket.ScanRoot, bucket.ScanRootLabel);
            var orderedFiles = bucket.Files.OrderByDescending(f => f.Length).ToList();

            string detail =
                $"Папка: {folderPath}\n" +
                $"Крупные файлы моделей:\n{FormatFileListForDetail(orderedFiles)}\n" +
                "Внимание: игра или программа может скачать эту модель заново при следующем запуске. Будут удалены только перечисленные файлы моделей, остальные файлы папки не затрагиваются.";

            items.Add(new SmartAuditItem
            {
                Id = BuildAiItemId("ai-hidden-weights", folderPath),
                Category = SmartAuditCategory.LocalAiModels,
                Risk = SmartAuditRisk.Medium,
                Title = $"Удалить файлы ИИ-моделей в «{label}»",
                Description = $"Найдено файлов моделей: {orderedFiles.Count} ({Sh.Size(totalBytes)}). Удаляются только файлы моделей, сама папка сохранится.",
                Detail = detail,
                Bytes = totalBytes,
                RequiresAdmin = false,
                IsSelected = false,
                SourcePath = folderPath,
                ActionKind = SmartAuditActionKind.DeleteFiles,
                TargetPaths = orderedFiles.Select(f => f.Path).ToList(),
                LockedHintAppName = bucket.IsAppData ? label : null
            });
        }
    }

    private static bool IsHiddenModelWeightFileName(ReadOnlySpan<char> fileName)
    {
        ReadOnlySpan<char> ext = Path.GetExtension(fileName);
        if (ext.IsEmpty) return false;
        foreach (string candidate in HiddenModelWeightExtensions)
        {
            if (ext.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ShouldSkipHiddenModelSubdir(
        string scanRoot,
        string parentDir,
        string dirName,
        AiScanContext ctx)
    {
        string trimmedParent = parentDir.TrimEnd('\\');
        bool isDirectChildOfRoot = string.Equals(trimmedParent, scanRoot, StringComparison.OrdinalIgnoreCase);

        if (string.Equals(scanRoot, ctx.LocalAppData, StringComparison.OrdinalIgnoreCase))
        {
            if (isDirectChildOfRoot)
            {
                if (LocalAppDataSkipTopDirs.Contains(dirName))
                    return true;
                if (dirName.StartsWith("Opera", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            string relParent = GetRelativeSubpath(scanRoot, trimmedParent);
            if (string.Equals(relParent, "Google", StringComparison.OrdinalIgnoreCase) &&
                dirName.StartsWith("Chrome", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(relParent, "Microsoft", StringComparison.OrdinalIgnoreCase))
            {
                if (dirName.StartsWith("Edge", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("CLR_v4.0", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("CLR_v4.0_32", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Internet Explorer", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Terminal Server Client", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("TokenBroker", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Vault", StringComparison.OrdinalIgnoreCase) ||
                    dirName.Equals("Credentials", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (string.Equals(relParent, "Steam", StringComparison.OrdinalIgnoreCase) &&
                (dirName.Equals("htmlcache", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("appcache", StringComparison.OrdinalIgnoreCase)))
                return true;

            if (string.Equals(relParent, @"Steam\steamapps", StringComparison.OrdinalIgnoreCase) &&
                dirName.Equals("shadercache", StringComparison.OrdinalIgnoreCase))
                return true;

            // Skip Chromium-style browser profile folders under AppData\Local.
            if (dirName.Equals("User Data", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        else if (string.Equals(scanRoot, ctx.RoamingAppData, StringComparison.OrdinalIgnoreCase))
        {
            if (isDirectChildOfRoot)
            {
                if (RoamingAppDataSkipTopDirs.Contains(dirName))
                    return true;
                if (dirName.StartsWith("Opera", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            string relParent = GetRelativeSubpath(scanRoot, trimmedParent);
            if (string.Equals(relParent, "Microsoft", StringComparison.OrdinalIgnoreCase) &&
                (dirName.Equals("Windows", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Protect", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Crypto", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("SystemCertificates", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Credentials", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Vault", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        else if (string.Equals(scanRoot, ctx.LocalLowAppData, StringComparison.OrdinalIgnoreCase))
        {
            if (isDirectChildOfRoot && LocalLowAppDataSkipTopDirs.Contains(dirName))
                return true;

            string relParent = GetRelativeSubpath(scanRoot, trimmedParent);
            if (string.Equals(relParent, "Microsoft", StringComparison.OrdinalIgnoreCase) &&
                (dirName.Equals("CryptnetUrlCache", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Internet Explorer", StringComparison.OrdinalIgnoreCase) ||
                 dirName.Equals("Windows", StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    private static string DeriveFriendlyModelGroupLabel(string folderPath, string scanRoot, string scanRootLabel)
    {
        if (string.Equals(folderPath, scanRoot, StringComparison.OrdinalIgnoreCase))
            return scanRootLabel;

        string rel = GetRelativeSubpath(scanRoot, folderPath);
        if (string.IsNullOrWhiteSpace(rel))
            return scanRootLabel;

        var parts = rel.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return scanRootLabel;

        for (int i = parts.Length - 1; i >= 0; i--)
        {
            if (!GenericModelFolderNames.Contains(parts[i]))
                return parts[i];
        }

        return parts[^1];
    }

    private static bool IsDeepSeekInstalled(AiScanContext ctx)
    {
        if (ctx.InstalledDisplayNames.Any(n => n.Contains("deepseek", StringComparison.OrdinalIgnoreCase)))
            return true;

        var searchRoots = new[]
        {
            Path.Combine(ctx.LocalAppData, "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };

        foreach (var root in searchRoots)
        {
            if (!TryNormalizeExistingTraversalRoot(root, out string canonicalRoot))
                continue;

            foreach (var dir in EnumerateDirectSubdirsSafe(canonicalRoot, "*", CancellationToken.None))
            {
                string name = Path.GetFileName(dir);
                if (!name.Contains("deepseek", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (DirectoryContainsAnyExe(dir))
                    return true;
            }
        }

        return false;
    }

    private static bool IsAiAppFamilyInstalled(AiScanContext ctx, string family)
    {
        if (string.Equals(family, "DeepSeek", StringComparison.OrdinalIgnoreCase))
            return IsDeepSeekInstalled(ctx);

        if (string.Equals(family, "Ollama", StringComparison.OrdinalIgnoreCase))
        {
            string ollamaProg = Path.Combine(ctx.LocalAppData, "Programs", "Ollama");
            if (Directory.Exists(ollamaProg) && DirectoryContainsAnyExe(ollamaProg))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("ollama", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "LM Studio", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "LM Studio")) ||
                DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "LM-Studio")))
                return true;
            return ctx.InstalledDisplayNames.Any(n =>
                n.Contains("lm studio", StringComparison.OrdinalIgnoreCase) ||
                n.Contains("lmstudio", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "GPT4All", StringComparison.OrdinalIgnoreCase))
        {
            string chatExe = Path.Combine(ctx.LocalAppData, "nomic.ai", "GPT4All", "bin", "chat.exe");
            if (TryNormalizeSafeExistingFile(chatExe, out _))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("gpt4all", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "Jan", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "jan")))
                return true;
            return ctx.InstalledDisplayNames.Any(n =>
                n.Equals("Jan", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("Jan ", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "AnythingLLM", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "anythingllm-desktop")))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("anythingllm", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "Msty", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "Msty")))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("msty", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "Pinokio", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "Pinokio")))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("pinokio", StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(family, "ComfyUI", StringComparison.OrdinalIgnoreCase))
        {
            if (DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "ComfyUI")) ||
                DirectoryContainsAnyExe(Path.Combine(ctx.LocalAppData, "Programs", "@comfyorgcomfyui-electron")))
                return true;
            return ctx.InstalledDisplayNames.Any(n => n.Contains("comfyui", StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    private static string? MatchAiInstallerFamily(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;

        if (Regex.IsMatch(fileName, @"^deepseek[-_.]?(harness|desktop|setup|installer)", RegexOptions.IgnoreCase))
            return "DeepSeek";
        if (Regex.IsMatch(fileName, @"^OllamaSetup|^ollama[-_.]?windows", RegexOptions.IgnoreCase))
            return "Ollama";
        if (Regex.IsMatch(fileName, @"^LM[-_.]?Studio[-_.\s]", RegexOptions.IgnoreCase))
            return "LM Studio";
        if (Regex.IsMatch(fileName, @"^gpt4all[-_.]?(installer|setup)", RegexOptions.IgnoreCase))
            return "GPT4All";
        if (Regex.IsMatch(fileName, @"^jan[-_.]?(win|setup|installer)", RegexOptions.IgnoreCase))
            return "Jan";
        if (Regex.IsMatch(fileName, @"^AnythingLLMDesktop", RegexOptions.IgnoreCase))
            return "AnythingLLM";
        if (Regex.IsMatch(fileName, @"^Msty[-_.]", RegexOptions.IgnoreCase))
            return "Msty";
        if (Regex.IsMatch(fileName, @"^Pinokio[-_.]", RegexOptions.IgnoreCase))
            return "Pinokio";
        if (Regex.IsMatch(fileName, @"^ComfyUI.*(Setup|Installer)", RegexOptions.IgnoreCase))
            return "ComfyUI";

        return null;
    }

    private static List<string> ReadInstalledDisplayNames()
    {
        var names = new List<string>();
        var hives = new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine };
        var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };

        foreach (var hive in hives)
        foreach (var view in views)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var sub = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (sub == null) continue;
                foreach (var keyName in sub.GetSubKeyNames())
                {
                    try
                    {
                        using var entry = sub.OpenSubKey(keyName);
                        if (entry?.GetValue("DisplayName") is string dn && !string.IsNullOrWhiteSpace(dn))
                            names.Add(dn.Trim());
                    }
                    catch { }
                }
            }
            catch { }
        }

        return names;
    }

    private static bool DirectoryContainsAnyExe(string dir)
    {
        if (!TryNormalizeSafeExistingDir(dir, out string canonical))
            return false;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            if (Directory.EnumerateFiles(canonical, "*.exe", opts).Any())
                return true;

            foreach (var sub in Directory.EnumerateDirectories(canonical, "*", opts).Take(6))
            {
                if (Directory.EnumerateFiles(sub, "*.exe", opts).Any())
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static string FormatChromeChannelName(string folderName)
    {
        if (folderName.Equals("Chrome", StringComparison.OrdinalIgnoreCase)) return "Google Chrome";
        if (folderName.Equals("Chrome SxS", StringComparison.OrdinalIgnoreCase)) return "Google Chrome Canary";
        return "Google " + folderName;
    }

    private static string FormatEdgeChannelName(string folderName)
    {
        if (folderName.Equals("Edge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (folderName.Equals("Edge SxS", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge Canary";
        return "Microsoft " + folderName;
    }

    private static string FormatLocationTag(string path)
    {
        string? root = Path.GetPathRoot(path);
        string leaf = Path.GetFileName(path.TrimEnd('\\'));
        if (!string.IsNullOrEmpty(root) && root.Length >= 2)
            return $"{char.ToUpperInvariant(root[0])}: {leaf}";
        return leaf;
    }

    private static string FormatFileListForDetail(IReadOnlyList<FoundFileEntry> files, int maxShown = 12)
    {
        var lines = new List<string>();
        foreach (var f in files.OrderByDescending(x => x.Length).Take(maxShown))
            lines.Add($"• {Path.GetFileName(f.Path)} ({Sh.Size(f.Length)})");
        if (files.Count > maxShown)
            lines.Add($"• и ещё файлов: {files.Count - maxShown}");
        return string.Join("\n", lines);
    }

    private static string? GetExpandedEnvPath(string name, IReadOnlyDictionary<string, string> envMap)
    {
        string? raw = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Process);
        if (string.IsNullOrWhiteSpace(raw))
            raw = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        if (string.IsNullOrWhiteSpace(raw))
            raw = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.Trim().Trim('"');
        if (trimmed.Contains('%'))
            trimmed = ExpandEnvSoft(trimmed, envMap);
        if (trimmed.Contains('%'))
            return null;

        return trimmed;
    }

    private static bool TryNormalizeSafeExistingDir(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path) || SafeFs.IsProtectedSystemPath(path))
                return false;

            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !SafeFs.IsLocalNoLinks(full) || SafeFs.IsProtectedSystemPath(full))
                return false;

            if (!Directory.Exists(full))
                return false;

            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                return false;

            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static bool TryNormalizeExistingTraversalRoot(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path))
                return false;

            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !Directory.Exists(full))
                return false;

            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                return false;

            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static bool TryNormalizeSafeExistingFile(string? path, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!SafeFs.IsLocalNoLinks(path) || SafeFs.IsProtectedSystemPath(path))
                return false;

            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length <= 3 || !SafeFs.IsLocalNoLinks(full) || SafeFs.IsProtectedSystemPath(full))
                return false;

            if (!File.Exists(full))
                return false;

            if (!SafeFs.IsPlainOrWofFile(full))
                return false;

            canonical = full;
            return true;
        }
        catch { return false; }
    }

    private static List<string> DeduplicateDirectoriesNoOverlap(IEnumerable<string> rawPaths)
    {
        var candidates = new List<(string Canonical, string? Physical)>();
        var seenCanonical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenPhysical = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawPaths)
        {
            if (!TryNormalizeSafeExistingDir(raw, out string canonical))
                continue;
            string? physical = SafeFs.RootFinal(canonical);
            if (!seenCanonical.Add(canonical))
                continue;
            if (!string.IsNullOrEmpty(physical) && !seenPhysical.Add(physical))
                continue;
            candidates.Add((canonical, physical));
        }

        // Remove any parent/child overlaps, preferring more specific child paths when both are present.
        var result = new List<string>();
        foreach (var item in candidates.OrderByDescending(c => c.Canonical.Length))
        {
            bool overlapsExisting = result.Any(existing =>
                IsSameOrSubPath(existing, item.Canonical) || IsSameOrSubPath(item.Canonical, existing));
            if (!overlapsExisting)
                result.Add(item.Canonical);
        }

        return result;
    }

    private static bool IsSameOrSubPath(string candidate, string root) =>
        string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> EnumerateDirectSubdirsSafe(string parentDir, string pattern, CancellationToken ct)
    {
        IEnumerable<string> dirs;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            dirs = Directory.EnumerateDirectories(parentDir, pattern, opts).ToList();
        }
        catch { yield break; }

        foreach (var dir in dirs)
        {
            ct.ThrowIfCancellationRequested();
            if (!SafeFs.IsLocalNoLinks(dir))
                continue;
            bool isReparse;
            try { isReparse = (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0; }
            catch { continue; }
            if (isReparse) continue;
            yield return dir;
        }
    }

    private static long MeasureDirectoryBytesExcluding(
        string dir,
        HashSet<string>? excludedFiles,
        CancellationToken ct)
    {
        if (excludedFiles == null || excludedFiles.Count == 0)
            return DiskAnalyzer.MeasureFolder(dir, ct);

        long total = 0;
        int counter = 0;
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            var enumerable = new FileSystemEnumerable<long>(
                dir,
                (ref FileSystemEntry entry) => entry.Length,
                opts)
            {
                ShouldRecursePredicate = (ref FileSystemEntry entry) =>
                {
                    ct.ThrowIfCancellationRequested();
                    return (entry.Attributes & FileAttributes.ReparsePoint) == 0;
                },
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                {
                    if ((++counter & 0xFF) == 0)
                        ct.ThrowIfCancellationRequested();
                    if (entry.IsDirectory || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        return false;
                    string full = Path.Combine(entry.Directory.ToString(), entry.FileName.ToString());
                    return !excludedFiles.Contains(full);
                }
            };

            foreach (long len in enumerable)
                total += len;
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return total;
    }

    private static long GetFileLengthSafe(string filePath)
    {
        try { return new FileInfo(filePath).Length; }
        catch { return 0; }
    }

    private static string GetRelativeSubpath(string root, string fullPath)
    {
        if (fullPath.Length <= root.Length) return "";
        if (!fullPath.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return "";
        return fullPath[(root.Length + 1)..];
    }

    private static int CountPathSeparators(string path)
    {
        int count = 0;
        foreach (char c in path)
            if (c == '\\') count++;
        return count;
    }

    private static string BuildAiItemId(string prefix, string key)
    {
        uint hash = 2166136261u;
        foreach (char ch in key.ToLowerInvariant())
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return $"{prefix}-{hash:X8}";
    }

    private static void ApplyRecycleBin(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        string? root = item.SourcePath;
        if (string.IsNullOrWhiteSpace(root) || !SafeFs.IsLocal(root))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый диск.");
            return;
        }

        var (ok, error, usedFallback) = Cleaner.EmptyRecycleBin(root, timeout: null, ct: ct);
        if (ok)
        {
            result.AppliedCount++;
            result.BytesFreedTotal += item.Bytes;
            RecordTouchedDrive(result, root);
            string note = usedFallback ? " (быстрая очистка по SID)" : "";
            result.Messages.Add($"{item.Title}: готово{note}.");
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: {error ?? "не удалось очистить."}");
        }
    }

    private static void ApplyOffloadMove(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        string? src = item.SourcePath;
        string? dst = item.TargetPath;
        if (string.IsNullOrWhiteSpace(src) || string.IsNullOrWhiteSpace(dst))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не указан путь источника или назначения.");
            return;
        }

        if (!SafeFs.IsLocalNoLinks(src) || SafeFs.IsProtectedSystemPath(src) || IsProtectedUserFolderRoot(src))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: небезопасный или защищённый источник.");
            return;
        }

        string fullSrc;
        try { fullSrc = Path.GetFullPath(src).TrimEnd('\\'); }
        catch
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый путь источника.");
            return;
        }

        bool isFile = File.Exists(fullSrc);
        bool isDir = !isFile && Directory.Exists(fullSrc);
        if (!isFile && !isDir)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: источник не найден на диске.");
            return;
        }

        string fullDst;
        try { fullDst = Path.GetFullPath(dst).TrimEnd('\\'); }
        catch
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый путь назначения.");
            return;
        }

        if (!SafeFs.IsLocal(fullDst))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: диск назначения должен быть локальным.");
            return;
        }

        if (char.ToUpperInvariant(fullSrc[0]) == char.ToUpperInvariant(fullDst[0]))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: выберите другой диск назначения.");
            return;
        }

        if (Directory.Exists(fullDst) || File.Exists(fullDst))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: путь назначения уже существует ({fullDst}).");
            return;
        }

        string? dstParent = Path.GetDirectoryName(fullDst);
        if (string.IsNullOrWhiteSpace(dstParent) || !HasSafeExistingAncestor(dstParent))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: небезопасная папка назначения.");
            return;
        }

        if (isFile && !SafeFs.IsPlainOrWofFile(fullSrc))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: исходный файл является ссылкой и пропущен.");
            return;
        }

        long srcBytes = isFile ? GetFileLengthSafe(fullSrc) : DiskAnalyzer.MeasureFolder(fullSrc, ct);
        if (srcBytes <= 0)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось измерить размер источника.");
            return;
        }

        try
        {
            var destDrive = new DriveInfo(fullDst[..3]);
            if (!destDrive.IsReady || destDrive.AvailableFreeSpace < srcBytes + MinMoveFreeMarginBytes)
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: недостаточно свободного места на диске {destDrive.Name}.");
                return;
            }
        }
        catch
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось проверить свободное место на назначении.");
            return;
        }

        try
        {
            if (!Directory.Exists(dstParent))
                Directory.CreateDirectory(dstParent);
            if (!SafeFs.IsLocalNoLinks(dstParent))
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: папка назначения не прошла проверку безопасности.");
                return;
            }
        }
        catch (Exception ex)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось создать папку назначения ({ex.Message}).");
            return;
        }

        if (isFile)
        {
            if (!CopyFileVerified(fullSrc, fullDst, srcBytes, ct, out string? copyError))
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: {copyError ?? "ошибка копирования файла"}. Исходный файл сохранён.");
                return;
            }

            string? srcParent = Path.GetDirectoryName(fullSrc);
            string? srcParentRoot = !string.IsNullOrWhiteSpace(srcParent) ? SafeFs.RootFinal(srcParent) : null;
            if (string.IsNullOrEmpty(srcParentRoot))
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: копия проверена в {fullDst}, но исходный файл не удалось безопасно удалить.");
                return;
            }

            bool removed = SafeFs.DeleteUnder(fullSrc, srcParentRoot) || !File.Exists(fullSrc);
            if (removed)
            {
                result.AppliedCount++;
                result.BytesFreedTotal += srcBytes;
                RecordTouchedDrive(result, fullSrc);
                RecordTouchedDrive(result, fullDst);
                result.Messages.Add($"{item.Title}: перенесено {Sh.Size(srcBytes)} в {fullDst} (размер проверен байт-в-байт).");
            }
            else
            {
                result.AppliedCount++;
                RecordTouchedDrive(result, fullSrc);
                RecordTouchedDrive(result, fullDst);
                result.Messages.Add($"{item.Title}: копия проверена в {fullDst}, но исходный файл занят и остался на месте.");
            }
            return;
        }

        var (code, output) = Sh.Run(
            Sh.Sys32("robocopy.exe"),
            $"\"{fullSrc}\" \"{fullDst}\" /E /R:2 /W:2 /NP /NFL /NDL",
            timeoutMs: 1_800_000,
            quiet: true);

        if (code >= 8)
        {
            result.FailedCount++;
            string err = string.IsNullOrWhiteSpace(output) ? $"код {code}" : $"код {code}";
            result.Messages.Add($"{item.Title}: ошибка копирования robocopy ({err}). Исходная папка сохранена.");
            return;
        }

        long dstBytes = DiskAnalyzer.MeasureFolder(fullDst, ct);
        if (dstBytes != srcBytes)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: размер после копирования не совпал ({Sh.Size(srcBytes)} vs {Sh.Size(dstBytes)}). Исходная папка сохранена.");
            return;
        }

        string? rootFinal = SafeFs.RootFinal(fullSrc);
        if (rootFinal == null)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: копия проверена, но источник не удалось безопасно удалить (проверьте права).");
            return;
        }

        SafeFs.DeleteTree(fullSrc, rootFinal, withSelf: false);
        bool removedRoot = SafeFs.DeleteRoot(fullSrc, rootFinal);

        if (removedRoot || !Directory.Exists(fullSrc))
        {
            result.AppliedCount++;
            result.BytesFreedTotal += srcBytes;
            RecordTouchedDrive(result, fullSrc);
            RecordTouchedDrive(result, fullDst);
            result.Messages.Add($"{item.Title}: перенесено {Sh.Size(srcBytes)} в {fullDst} (размер проверен байт-в-байт).");
        }
        else
        {
            result.AppliedCount++;
            RecordTouchedDrive(result, fullSrc);
            RecordTouchedDrive(result, fullDst);
            result.Messages.Add($"{item.Title}: копия проверена в {fullDst}, но часть исходных файлов занята и осталась на месте.");
        }
    }

    internal static bool CopyFileVerified(
        string fullSrc,
        string fullDst,
        long expectedBytes,
        CancellationToken ct,
        out string? error)
    {
        error = null;
        try
        {
            const int bufferSize = 1024 * 1024;
            byte[] buffer = new byte[bufferSize];
            long copied = 0;

            using (var srcStream = new FileStream(fullSrc, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.SequentialScan))
            using (var dstStream = new FileStream(fullDst, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize))
            {
                int read;
                while ((read = srcStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    dstStream.Write(buffer, 0, read);
                    copied += read;
                }
                dstStream.Flush(flushToDisk: true);
            }

            long actualDst = new FileInfo(fullDst).Length;
            if (copied != expectedBytes || actualDst != expectedBytes)
            {
                TryDeletePartialFile(fullDst);
                error = $"размер после копирования не совпал ({Sh.Size(expectedBytes)} vs {Sh.Size(actualDst)})";
                return false;
            }

            try { File.SetLastWriteTimeUtc(fullDst, File.GetLastWriteTimeUtc(fullSrc)); }
            catch { }

            return true;
        }
        catch (OperationCanceledException)
        {
            TryDeletePartialFile(fullDst);
            error = "копирование отменено";
            return false;
        }
        catch (Exception ex)
        {
            TryDeletePartialFile(fullDst);
            error = $"ошибка копирования ({ex.Message})";
            return false;
        }
    }

    private static void TryDeletePartialFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static bool HasSafeExistingAncestor(string path)
    {
        if (!SafeFs.IsLocal(path))
            return false;

        try
        {
            string cur = Path.GetFullPath(path).TrimEnd('\\');
            string? root = Path.GetPathRoot(cur);
            if (string.IsNullOrEmpty(root))
                return false;

            while (!string.IsNullOrEmpty(cur))
            {
                if (cur.Length <= root.Length)
                    return SafeFs.IsLocal(root);

                if (Directory.Exists(cur))
                    return SafeFs.IsLocalNoLinks(cur);

                if (EntryExistsIncludingReparse(cur))
                    return false;

                string? next = Path.GetDirectoryName(cur);
                if (string.IsNullOrEmpty(next) || string.Equals(next, cur, StringComparison.OrdinalIgnoreCase))
                    break;
                cur = next;
            }
        }
        catch { }

        return false;
    }

    private static void ApplyDeleteToRecycleBin(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (item.TargetPaths is { Count: > 0 } multiTargets)
        {
            ApplyDeleteMultipleToRecycleBin(item, multiTargets, result, ct);
            return;
        }

        string? src = item.SourcePath;
        if (string.IsNullOrWhiteSpace(src) ||
            !SafeFs.IsLocalNoLinks(src) ||
            SafeFs.IsProtectedSystemPath(src) ||
            IsProtectedUserFolderRoot(src))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: небезопасный или защищённый путь.");
            return;
        }

        string fullSrc;
        try { fullSrc = Path.GetFullPath(src).TrimEnd('\\'); }
        catch
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый путь.");
            return;
        }

        bool isFile = File.Exists(fullSrc);
        bool isDir = !isFile && Directory.Exists(fullSrc);
        if (!isFile && !isDir)
        {
            result.AppliedCount++;
            result.Messages.Add($"{item.Title}: объект уже отсутствует.");
            return;
        }

        if (isFile && !SafeFs.IsPlainOrWofFile(fullSrc))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: файл является ссылкой и пропущен.");
            return;
        }

        long bytesBefore = isFile ? GetFileLengthSafe(fullSrc) : DiskAnalyzer.MeasureFolder(fullSrc, ct);
        var (ok, error) = TrySendToRecycleBin(fullSrc);
        if (ok)
        {
            result.AppliedCount++;
            result.BytesRecycledTotal += bytesBefore;
            RecordTouchedDrive(result, fullSrc);
            result.Messages.Add($"{item.Title}: перемещено в Корзину ({Sh.Size(bytesBefore)}). Можно восстановить из Корзины.");
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: {error ?? "не удалось переместить в Корзину."} Исходный объект сохранён на месте.");
        }
    }

    private static void ApplyDeleteMultipleToRecycleBin(
        SmartAuditItem item,
        IReadOnlyList<string> multiTargets,
        SmartAuditApplyResult result,
        CancellationToken ct)
    {
        long recycledBytes = 0;
        int recycledCount = 0;
        int alreadyAbsent = 0;
        int failedCount = 0;
        string? firstError = null;
        bool canceled = false;

        foreach (var raw in multiTargets)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(raw) ||
                !SafeFs.IsLocalNoLinks(raw) ||
                SafeFs.IsProtectedSystemPath(raw) ||
                IsProtectedUserFolderRoot(raw))
            {
                failedCount++;
                firstError ??= "небезопасный или защищённый путь.";
                continue;
            }

            string fullPath;
            try { fullPath = Path.GetFullPath(raw).TrimEnd('\\'); }
            catch
            {
                failedCount++;
                firstError ??= "недопустимый путь.";
                continue;
            }

            bool isFile = File.Exists(fullPath);
            bool isDir = !isFile && Directory.Exists(fullPath);
            if (!isFile && !isDir)
            {
                alreadyAbsent++;
                continue;
            }

            if (isFile && !SafeFs.IsPlainOrWofFile(fullPath))
            {
                failedCount++;
                firstError ??= "файл является ссылкой и пропущен.";
                continue;
            }

            long bytesBefore = isFile ? GetFileLengthSafe(fullPath) : DiskAnalyzer.MeasureFolder(fullPath, ct);
            var (ok, error) = TrySendToRecycleBin(fullPath);
            if (ok)
            {
                recycledBytes += bytesBefore;
                recycledCount++;
                RecordTouchedDrive(result, fullPath);
            }
            else
            {
                failedCount++;
                firstError ??= error ?? "не удалось переместить в Корзину.";
            }
        }

        if (recycledBytes > 0)
            result.BytesRecycledTotal += recycledBytes;

        if (canceled)
        {
            result.FailedCount++;
            result.Messages.Add(recycledBytes > 0
                ? $"{item.Title}: отменено (успело отправиться в Корзину {Sh.Size(recycledBytes)})."
                : $"{item.Title}: отменено.");
        }
        else if (failedCount == 0)
        {
            result.AppliedCount++;
            result.Messages.Add(recycledCount > 0
                ? $"{item.Title}: перемещено в Корзину ({recycledCount} шт., {Sh.Size(recycledBytes)}). Можно восстановить из Корзины."
                : $"{item.Title}: файлы уже отсутствуют ({alreadyAbsent} шт.).");
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add(recycledCount > 0
                ? $"{item.Title}: в Корзину отправлено {recycledCount} шт. ({Sh.Size(recycledBytes)}), ошибок: {failedCount} ({firstError})."
                : $"{item.Title}: {firstError ?? "не удалось переместить в Корзину."} Исходные файлы сохранены на месте.");
        }
    }

    /// <summary>
    /// Moves a local file or directory to the Recycle Bin on an STA thread using COM <c>IFileOperation</c>
    /// with <c>FOFX_RECYCLEONDELETE</c>, which refuses to silently permanently delete items exceeding Recycle Bin capacity.
    /// </summary>
    internal static (bool Ok, string? Error) TrySendToRecycleBin(string fullPath)
    {
        (bool Ok, string? Error) outcome = (false, "Не удалось выполнить операцию.");
        using var done = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            IFileOperation? fileOp = null;
            IShellItem? shellItem = null;
            try
            {
                Type? opType = Type.GetTypeFromCLSID(CLSID_FileOperation);
                if (opType == null)
                {
                    outcome = (false, "COM-служба IFileOperation недоступна.");
                    return;
                }

                fileOp = Activator.CreateInstance(opType) as IFileOperation;
                if (fileOp == null)
                {
                    outcome = (false, "Не удалось создать экземпляр IFileOperation.");
                    return;
                }

                uint flags = FOF_ALLOWUNDO | FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOFX_RECYCLEONDELETE;
                int hr = fileOp.SetOperationFlags(flags);
                if (hr < 0)
                {
                    outcome = (false, $"Не удалось настроить параметры Корзины (0x{hr:X8}).");
                    return;
                }

                Guid iid = IID_IShellItem;
                hr = SHCreateItemFromParsingName(fullPath, IntPtr.Zero, ref iid, out shellItem);
                if (hr < 0 || shellItem == null)
                {
                    outcome = (false, $"Не удалось открыть объект для перемещения в Корзину (0x{hr:X8}).");
                    return;
                }

                hr = fileOp.DeleteItem(shellItem, IntPtr.Zero);
                if (hr < 0)
                {
                    outcome = (false, $"Не удалось запланировать удаление в Корзину (0x{hr:X8}).");
                    return;
                }

                hr = fileOp.PerformOperations();
                fileOp.GetAnyOperationsAborted(out bool aborted);

                if (hr == COPYENGINE_E_RECYCLE_SIZE_TOO_BIG)
                {
                    outcome = (false, "объект больше лимита Корзины — безвозвратное удаление отменено, перенесите на другой диск или удалите вручную.");
                }
                else if (hr is COPYENGINE_E_RECYCLE_FORCE_NUKE or COPYENGINE_E_RECYCLE_BIN_NOT_FOUND)
                {
                    outcome = (false, "Корзина на этом диске отключена или недоступна — безвозвратное удаление отменено.");
                }
                else if (hr == COPYENGINE_E_RECYCLE_PATH_TOO_LONG)
                {
                    outcome = (false, "путь слишком длинный для Корзины.");
                }
                else if (hr < 0 || aborted)
                {
                    outcome = (false, aborted
                        ? "операция перемещения в Корзину была прервана."
                        : $"не удалось переместить в Корзину (код 0x{hr:X8}, возможно, файлы открыты).");
                }
                else if (Path.Exists(fullPath))
                {
                    outcome = (false, "объект остался на диске (возможно, файлы заняты другой программой).");
                }
                else
                {
                    outcome = (true, null);
                }
            }
            catch (Exception ex)
            {
                outcome = (false, $"ошибка Корзины: {ex.Message}");
            }
            finally
            {
                if (shellItem != null)
                {
                    try { Marshal.ReleaseComObject(shellItem); } catch { }
                }
                if (fileOp != null)
                {
                    try { Marshal.ReleaseComObject(fileOp); } catch { }
                }
                done.Set();
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        done.Wait();
        return outcome;
    }

    private static void ApplyStartupMove(SmartAuditItem item, SmartAuditApplyResult result)
    {
        string? srcExe = item.SourcePath;
        string? dstExe = item.TargetPath;
        string? hive = item.RegistryHive;
        string? regPath = item.RegistryPath;
        string? regName = item.RegistryName;
        string? rawCmd = item.OriginalCommand;

        if (string.IsNullOrWhiteSpace(srcExe) || string.IsNullOrWhiteSpace(dstExe) ||
            string.IsNullOrWhiteSpace(hive) || string.IsNullOrWhiteSpace(regPath) ||
            string.IsNullOrWhiteSpace(regName))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: неполные данные записи.");
            return;
        }

        if (!SafeFs.IsLocalNoLinks(srcExe) || !File.Exists(srcExe))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: исходный файл не найден или небезопасен.");
            return;
        }

        if (File.Exists(dstExe))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: файл назначения уже существует ({dstExe}).");
            return;
        }

        string? dstDir = Path.GetDirectoryName(dstExe);
        if (string.IsNullOrWhiteSpace(dstDir))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: некорректный путь назначения.");
            return;
        }

        bool wasRunning = false;
        try
        {
            var sampler = new ProcessSampler();
            var running = sampler.Sample()
                .Where(p => !string.IsNullOrWhiteSpace(p.ExecutablePath) &&
                            string.Equals(p.ExecutablePath, srcExe, StringComparison.OrdinalIgnoreCase))
                .ToList();

            wasRunning = running.Count > 0;
            foreach (var proc in running)
            {
                var (killed, killErr) = ProcessManager.Kill(proc.Pid, entireTree: false);
                if (!killed)
                {
                    result.FailedCount++;
                    result.Messages.Add($"{item.Title}: не удалось завершить процесс ({killErr ?? proc.Pid.ToString()}).");
                    return;
                }
            }

            if (wasRunning)
                Thread.Sleep(400);
        }
        catch (Exception ex)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: ошибка при проверке запущенных процессов: {ex.Message}");
            return;
        }

        try
        {
            Directory.CreateDirectory(dstDir);
            File.Move(srcExe, dstExe, overwrite: false);
        }
        catch (Exception ex)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось перенести файл: {ex.Message}");
            return;
        }

        string args = ExtractArguments(rawCmd, srcExe);
        string newCommand = string.IsNullOrWhiteSpace(args)
            ? $"\"{dstExe}\""
            : $"\"{dstExe}\" {args}";

        bool regSaved = false;
        try
        {
            using var session = Backup.Session();
            if (Backup.Current != null)
                Backup.Current.Title = $"Умный аудит: перенос автозапуска {regName}";
            regSaved = Reg.Set(hive, regPath, regName, newCommand, RegistryValueKind.String);
            Backup.Save();
        }
        catch (Exception ex)
        {
            result.Messages.Add($"{item.Title}: ошибка сохранения резервной копии реестра: {ex.Message}");
        }

        if (!regSaved)
        {
            try { File.Move(dstExe, srcExe, overwrite: false); } catch { }
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось обновить запись автозапуска. Файл возвращён.");
            return;
        }

        if (wasRunning)
        {
            bool restarted = Unelevated.Open(dstExe, string.IsNullOrWhiteSpace(args) ? null : args);
            string restartNote = restarted ? " и перезапущена" : ", но перезапустить не удалось";
            result.Messages.Add($"{item.Title}: перенесено в {dstExe}{restartNote}.");
        }
        else
        {
            result.Messages.Add($"{item.Title}: перенесено в {dstExe}.");
        }

        result.AppliedCount++;
        if (SafeFs.IsLocal(srcExe) && SafeFs.IsLocal(dstExe) &&
            char.ToUpperInvariant(srcExe[0]) != char.ToUpperInvariant(dstExe[0]))
        {
            RecordTouchedDrive(result, srcExe);
            RecordTouchedDrive(result, dstExe);
        }
    }

    private static void ApplyPathHygieneBatch(
        IReadOnlyList<SmartAuditItem> pathItems,
        SmartAuditApplyResult result,
        CancellationToken ct)
    {
        // 1. Delete broken allowlisted developer environment variables (each recorded in Backup).
        var envVarItems = pathItems
            .Where(i => i.ActionKind == SmartAuditActionKind.DeleteEnvVar)
            .ToList();

        foreach (var envItem in envVarItems)
        {
            if (ct.IsCancellationRequested)
            {
                result.Messages.Add("Выполнение отменено пользователем.");
                return;
            }

            var (ok, msg) = SystemHygieneAudit.DeleteDevEnvVar(
                envItem.RegistryHive ?? "",
                envItem.RegistryPath ?? "",
                envItem.RegistryName ?? "");
            if (ok)
                result.AppliedCount++;
            else
                result.FailedCount++;
            result.Messages.Add(msg);
        }

        // 2. Dead PATH entry removal & PATH deduplication per hive (HKCU / HKLM).
        var grouped = pathItems
            .Where(i => i.ActionKind != SmartAuditActionKind.DeleteEnvVar &&
                        !string.IsNullOrWhiteSpace(i.RegistryHive) &&
                        !string.IsNullOrWhiteSpace(i.RegistryPath))
            .GroupBy(i => (Hive: i.RegistryHive!, Path: i.RegistryPath!))
            .ToList();

        if (grouped.Count == 0)
            return;

        var envMap = BuildSoftEnvMap();
        bool anyChanged = false;
        try
        {
            using var session = Backup.Session();
            if (Backup.Current != null)
                Backup.Current.Title = "Умный аудит: очистка и дедупликация PATH";

            foreach (var group in grouped)
            {
                ct.ThrowIfCancellationRequested();
                bool isHklm = string.Equals(group.Key.Hive, "HKLM", StringComparison.OrdinalIgnoreCase);
                string scope = isHklm ? "System PATH" : "User PATH";

                if (isHklm && !Environment.IsPrivilegedProcess)
                {
                    result.FailedCount += group.Count();
                    result.Messages.Add("System PATH: требуются права администратора.");
                    continue;
                }

                if (Reg.Get(group.Key.Hive, group.Key.Path, "Path") is not string rawPath)
                {
                    result.FailedCount += group.Count();
                    result.Messages.Add($"{group.Key.Hive} PATH: не удалось прочитать текущее значение.");
                    continue;
                }

                var deadItems = group
                    .Where(i => i.ActionKind == SmartAuditActionKind.Default && !string.IsNullOrWhiteSpace(i.PathEntry))
                    .ToList();
                var dedupeItems = group
                    .Where(i => i.ActionKind == SmartAuditActionKind.DeduplicatePath && !string.IsNullOrWhiteSpace(i.NormalizedPathKey))
                    .ToList();

                string workingPath = rawPath;
                var removedDeadEntries = new List<string>();

                if (deadItems.Count > 0)
                {
                    var toRemove = new HashSet<string>(
                        deadItems.Select(i => i.PathEntry!.Trim()),
                        StringComparer.OrdinalIgnoreCase);

                    var currentParts = workingPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var kept = new List<string>(currentParts.Length);

                    foreach (var p in currentParts)
                    {
                        if (toRemove.Contains(p))
                        {
                            removedDeadEntries.Add(p);
                            continue;
                        }
                        kept.Add(p);
                    }

                    workingPath = string.Join(";", kept);
                }

                int dedupeRemoved = 0;
                if (dedupeItems.Count > 0)
                {
                    var dedupeKeys = dedupeItems
                        .Where(i => !i.IsCrossHivePathDuplicate)
                        .Select(i => i.NormalizedPathKey!)
                        .ToList();
                    var crossHiveDropKeys = dedupeItems
                        .Where(i => i.IsCrossHivePathDuplicate)
                        .Select(i => i.NormalizedPathKey!)
                        .ToList();

                    workingPath = SystemHygieneAudit.DeduplicatePathValue(
                        workingPath,
                        dedupeKeys,
                        crossHiveDropKeys,
                        envMap,
                        out dedupeRemoved);
                }

                if (removedDeadEntries.Count == 0 && dedupeRemoved == 0)
                    continue;

                if (Reg.Set(group.Key.Hive, group.Key.Path, "Path", workingPath, RegistryValueKind.ExpandString))
                {
                    anyChanged = true;

                    if (removedDeadEntries.Count > 0)
                    {
                        int removed = removedDeadEntries.Count;
                        result.AppliedCount += removed;
                        string detailMsg = removed switch
                        {
                            1 => $"{scope}: удалён нерабочий путь «{removedDeadEntries[0]}».",
                            <= 3 => $"{scope}: удалены нерабочие пути ({removed}): {string.Join(", ", removedDeadEntries)}.",
                            _ => $"{scope}: удалено нерабочих путей: {removed} ({string.Join(", ", removedDeadEntries.Take(2))} и ещё {removed - 2})."
                        };
                        result.Messages.Add(detailMsg);
                    }

                    if (dedupeRemoved > 0)
                    {
                        result.AppliedCount += dedupeItems.Count;
                        result.Messages.Add($"{scope}: удалено лишних дубликатов записей: {dedupeRemoved}.");
                    }
                }
                else
                {
                    result.FailedCount += group.Count();
                    result.Messages.Add($"{group.Key.Hive} PATH: не удалось записать обновлённое значение.");
                }
            }

            if (anyChanged)
                Backup.Save();
        }
        catch (Exception ex)
        {
            result.Messages.Add($"PATH: ошибка сохранения: {ex.Message}");
        }

        if (anyChanged)
            BroadcastEnvironmentChange();
    }

    private static void ApplyWslVhdxCompact(SmartAuditItem item, SmartAuditApplyResult result)
    {
        var (ok, freed, msg) = DevDiskAudit.CompactVhdx(item.SourcePath);
        if (freed > 0)
        {
            result.BytesFreedTotal += freed;
            RecordTouchedDrive(result, item.SourcePath);
        }

        if (ok)
            result.AppliedCount++;
        else
            result.FailedCount++;

        result.Messages.Add($"{item.Title}: {msg}");
    }

    private static void ApplyDevCacheClear(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        var dirs = item.TargetPaths != null && item.TargetPaths.Count > 0
            ? item.TargetPaths
            : (!string.IsNullOrWhiteSpace(item.SourcePath) ? new List<string> { item.SourcePath } : new List<string>());

        var (ok, freed, msg) = DevDiskAudit.ClearDevCache(dirs, item.Title, ct);
        if (freed > 0)
        {
            result.BytesFreedTotal += freed;
            RecordLocalAiTouchedDrives(result, item);
        }

        if (ok)
        {
            result.AppliedCount++;
            RecordLocalAiTouchedDrives(result, item);
        }
        else
        {
            result.FailedCount++;
        }

        result.Messages.Add(msg);
    }

    private static void ApplyBrokenStartupItem(SmartAuditItem item, SmartAuditApplyResult result)
    {
        var finding = new BrokenStartupFinding
        {
            Id = item.Id,
            Kind = item.StartupBrokenKind ?? (item.ActionKind == SmartAuditActionKind.DisableTask
                ? StartupBrokenKind.ScheduledTask
                : StartupBrokenKind.RegistryRun),
            Title = item.Title,
            Description = item.Description,
            Detail = item.Detail,
            Hive = item.RegistryHive,
            RegistryPath = item.RegistryPath,
            ValueName = item.RegistryName,
            TaskPath = item.TaskPath,
            RawCommand = item.OriginalCommand ?? "",
            MissingTarget = item.MissingTarget ?? "",
            RequiresAdmin = item.RequiresAdmin
        };

        var (ok, msg) = SystemHygieneAudit.ApplyBrokenStartupOrTask(finding);
        if (ok)
            result.AppliedCount++;
        else
            result.FailedCount++;
        result.Messages.Add(msg);
    }

    private static void ApplyBrokenServiceItem(SmartAuditItem item, SmartAuditApplyResult result)
    {
        var (ok, msg) = SystemHygieneAudit.DisableBrokenService(item.ServiceName ?? "");
        if (ok)
            result.AppliedCount++;
        else
            result.FailedCount++;
        result.Messages.Add(msg);
    }

    private static void ApplySdkLeftoverDelete(SmartAuditItem item, SmartAuditApplyResult result)
    {
        string? dir = item.SourcePath;
        if (string.IsNullOrWhiteSpace(dir) || !SafeFs.IsLocalNoLinks(dir) || SafeFs.IsProtectedSystemPath(dir))
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: недопустимый путь.");
            return;
        }

        if (!Directory.Exists(dir))
        {
            result.AppliedCount++;
            result.Messages.Add($"{item.Title}: папка уже удалена.");
            return;
        }

        string? rootFinal = SafeFs.RootFinal(dir);
        if (rootFinal == null)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: папка является ссылкой или недоступна.");
            return;
        }

        SafeFs.DeleteTree(dir, rootFinal, withSelf: false);
        bool ok = SafeFs.DeleteRoot(dir, rootFinal);
        if (ok || !Directory.Exists(dir))
        {
            result.AppliedCount++;
            result.BytesFreedTotal += item.Bytes;
            RecordTouchedDrive(result, dir);
            result.Messages.Add($"{item.Title}: удалено ({Sh.Size(item.Bytes)}).");
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не удалось удалить часть файлов (возможно, заняты).");
        }
    }

    private static void ApplyLocalAiItem(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        switch (item.ActionKind)
        {
            case SmartAuditActionKind.DeleteFiles:
                ApplyLocalAiDeleteFiles(item, result, ct);
                break;
            case SmartAuditActionKind.UninstallAppAndClean:
                ApplyLocalAiUninstallAndClean(item, result, ct);
                break;
            default:
                ApplyLocalAiDeleteDirectories(item, result, ct);
                break;
        }
    }

    private static void ApplyLocalAiDeleteFiles(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        var files = item.TargetPaths;
        if (files == null || files.Count == 0)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: список файлов к удалению пуст.");
            return;
        }

        var parentRoots = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        long freedBytes = 0;
        int deletedCount = 0;
        int failedCount = 0;
        bool canceled = false;

        foreach (var rawFile in files)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(rawFile))
                continue;

            string fullFile;
            try { fullFile = Path.GetFullPath(rawFile).TrimEnd('\\'); }
            catch
            {
                failedCount++;
                continue;
            }

            if (SafeFs.IsProtectedSystemPath(fullFile) || !SafeFs.IsLocal(fullFile))
            {
                failedCount++;
                continue;
            }

            if (!SafeFs.IsLocalNoLinks(fullFile))
            {
                if (IsAlreadyAbsentInSafeParent(fullFile))
                    continue;
                failedCount++;
                continue;
            }

            if (!File.Exists(fullFile))
                continue;

            if (!SafeFs.IsPlainOrWofFile(fullFile))
            {
                failedCount++;
                continue;
            }

            string? parentDir = Path.GetDirectoryName(fullFile);
            if (string.IsNullOrWhiteSpace(parentDir))
            {
                failedCount++;
                continue;
            }

            if (!parentRoots.TryGetValue(parentDir, out string? rootFinal))
            {
                rootFinal = SafeFs.RootFinal(parentDir);
                parentRoots[parentDir] = rootFinal;
            }

            if (string.IsNullOrEmpty(rootFinal))
            {
                failedCount++;
                continue;
            }

            long sizeBefore = GetFileLengthSafe(fullFile);
            bool ok = false;
            try
            {
                ok = SafeFs.DeleteUnder(fullFile, rootFinal) || !File.Exists(fullFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                ok = false;
            }

            if (ok)
            {
                freedBytes += sizeBefore;
                deletedCount++;
            }
            else
            {
                failedCount++;
            }
        }

        if (freedBytes > 0)
        {
            result.BytesFreedTotal += freedBytes;
            RecordLocalAiTouchedDrives(result, item);
        }

        if (canceled)
        {
            result.FailedCount++;
            result.Messages.Add(freedBytes > 0
                ? $"{item.Title}: отменено (успело освободиться {Sh.Size(freedBytes)})."
                : $"{item.Title}: отменено.");
        }
        else if (failedCount == 0)
        {
            result.AppliedCount++;
            RecordLocalAiTouchedDrives(result, item);
            result.Messages.Add(deletedCount > 0
                ? $"{item.Title}: удалено ({Sh.Size(freedBytes)})."
                : $"{item.Title}: файлы уже удалены.");
        }
        else
        {
            result.FailedCount++;
            string hint = BuildLockedFileHint(item.LockedHintAppName);
            result.Messages.Add(freedBytes > 0
                ? $"{item.Title}: освобождено {Sh.Size(freedBytes)}, но часть файлов занята — {hint}."
                : $"{item.Title}: не удалось удалить файлы (возможно, они заняты) — {hint}.");
        }
    }

    private static void ApplyLocalAiDeleteDirectories(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        var dirs = item.TargetPaths != null && item.TargetPaths.Count > 0
            ? item.TargetPaths
            : (!string.IsNullOrWhiteSpace(item.SourcePath) ? new List<string> { item.SourcePath } : new List<string>());

        if (dirs.Count == 0)
        {
            result.FailedCount++;
            result.Messages.Add($"{item.Title}: не указана папка для очистки.");
            return;
        }

        var excludedSet = item.ExcludedPaths != null && item.ExcludedPaths.Count > 0
            ? new HashSet<string>(item.ExcludedPaths, StringComparer.OrdinalIgnoreCase)
            : null;

        long totalFreed = 0;
        int failedDirs = 0;
        bool canceled = false;

        foreach (var rawDir in dirs)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(rawDir))
                continue;

            string fullDir;
            try { fullDir = Path.GetFullPath(rawDir).TrimEnd('\\'); }
            catch
            {
                failedDirs++;
                continue;
            }

            if (SafeFs.IsProtectedSystemPath(fullDir) || !SafeFs.IsLocal(fullDir))
            {
                failedDirs++;
                continue;
            }

            if (!SafeFs.IsLocalNoLinks(fullDir))
            {
                if (IsAlreadyAbsentInSafeParent(fullDir))
                    continue;
                failedDirs++;
                continue;
            }

            if (!Directory.Exists(fullDir))
                continue;

            string? rootFinal = SafeFs.RootFinal(fullDir);
            if (string.IsNullOrEmpty(rootFinal))
            {
                failedDirs++;
                continue;
            }

            long bytesBefore = MeasureDirectoryBytesExcluding(fullDir, excludedSet, ct);

            try
            {
                if (excludedSet == null || excludedSet.Count == 0)
                {
                    SafeFs.DeleteTree(fullDir, rootFinal, withSelf: false);
                    SafeFs.DeleteRoot(fullDir, rootFinal);
                }
                else
                {
                    DeleteTreeWithExclusions(fullDir, rootFinal, excludedSet, ct);
                    SafeFs.PruneEmpty(fullDir, rootFinal);
                    if (!DirectoryHasAnyEntries(fullDir))
                        SafeFs.DeleteRoot(fullDir, rootFinal);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Remaining files will be accounted for below.
            }

            long bytesAfter = Directory.Exists(fullDir)
                ? MeasureDirectoryBytesExcluding(fullDir, excludedSet, CancellationToken.None)
                : 0;
            totalFreed += Math.Max(0, bytesBefore - bytesAfter);

            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            bool hasRemaining = excludedSet == null || excludedSet.Count == 0
                ? Directory.Exists(fullDir)
                : Directory.Exists(fullDir) && DirectoryHasNonExcludedFiles(fullDir, excludedSet);

            if (hasRemaining)
                failedDirs++;
        }

        if (totalFreed > 0)
        {
            result.BytesFreedTotal += totalFreed;
            RecordLocalAiTouchedDrives(result, item);
        }

        if (canceled)
        {
            result.FailedCount++;
            result.Messages.Add(totalFreed > 0
                ? $"{item.Title}: отменено (успело освободиться {Sh.Size(totalFreed)})."
                : $"{item.Title}: отменено.");
        }
        else if (failedDirs == 0)
        {
            result.AppliedCount++;
            RecordLocalAiTouchedDrives(result, item);
            result.Messages.Add(totalFreed > 0
                ? $"{item.Title}: удалено ({Sh.Size(totalFreed)})."
                : $"{item.Title}: уже очищено.");
        }
        else
        {
            result.FailedCount++;
            string hint = BuildLockedFileHint(item.LockedHintAppName);
            result.Messages.Add(totalFreed > 0
                ? $"{item.Title}: освобождено {Sh.Size(totalFreed)}, но часть файлов занята — {hint}."
                : $"{item.Title}: не удалось удалить файлы (возможно, они открыты) — {hint}.");
        }
    }

    private static void ApplyLocalAiUninstallAndClean(SmartAuditItem item, SmartAuditApplyResult result, CancellationToken ct)
    {
        var targets = item.TargetPaths ?? new List<string>();
        long bytesBefore = MeasurePathsTotal(targets, ct);

        if (!string.IsNullOrWhiteSpace(item.UninstallerPath))
        {
            string unins = item.UninstallerPath;
            if (!SafeFs.IsLocal(unins) || SafeFs.IsProtectedSystemPath(unins))
            {
                result.FailedCount++;
                result.Messages.Add($"{item.Title}: файл удаления не прошёл проверку безопасности.");
                return;
            }

            bool uninsSafe = SafeFs.IsLocalNoLinks(unins);
            if (!uninsSafe)
            {
                if (!IsAlreadyAbsentInSafeParent(unins))
                {
                    result.FailedCount++;
                    result.Messages.Add($"{item.Title}: файл удаления не прошёл проверку безопасности.");
                    return;
                }
            }
            else if (File.Exists(unins))
            {
                if (!SafeFs.IsPlainOrWofFile(unins))
                {
                    result.FailedCount++;
                    result.Messages.Add($"{item.Title}: файл удаления не прошёл проверку безопасности.");
                    return;
                }

                string args = string.IsNullOrWhiteSpace(item.UninstallerArgs)
                    ? "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART"
                    : item.UninstallerArgs;

                DateTime started = DateTime.Now;
                // User-profile uninstallers always run unelevated via Explorer token, matching Uninstall.cs security policy.
                if (!Unelevated.RunAndWait(unins, args, timeoutMs: 10 * 60_000, out int err))
                {
                    result.FailedCount++;
                    string hint = BuildLockedFileHint(item.LockedHintAppName);
                    result.Messages.Add(err == Unelevated.ErrorElevationRequired
                        ? $"{item.Title}: не удалось запустить штатное удаление без прав администратора. Удалите программу через «Параметры» → «Приложения»."
                        : $"{item.Title}: не удалось запустить штатное удаление (код {err}) — {hint}.");
                    return;
                }

                // Inno Setup unins000.exe spawns a temporary copy and exits immediately; wait for the child uninstaller to finish.
                DateTime deadline = started.AddMinutes(5);
                while (DateTime.Now < deadline && IsInnoUninstallerRunning(started))
                {
                    if (ct.IsCancellationRequested)
                        break;
                    Thread.Sleep(500);
                }
            }
        }

        // Safely clean any leftover files or directories via SafeFs.
        int remainingCount = 0;
        bool canceled = ct.IsCancellationRequested;
        foreach (var rawPath in targets)
        {
            if (ct.IsCancellationRequested)
            {
                canceled = true;
                break;
            }

            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            string fullPath;
            try { fullPath = Path.GetFullPath(rawPath).TrimEnd('\\'); }
            catch
            {
                remainingCount++;
                continue;
            }

            if (SafeFs.IsProtectedSystemPath(fullPath) || !SafeFs.IsLocal(fullPath))
            {
                remainingCount++;
                continue;
            }

            if (!SafeFs.IsLocalNoLinks(fullPath))
            {
                if (IsAlreadyAbsentInSafeParent(fullPath))
                    continue;
                remainingCount++;
                continue;
            }

            try
            {
                if (Directory.Exists(fullPath))
                {
                    string? rootFinal = SafeFs.RootFinal(fullPath);
                    if (!string.IsNullOrEmpty(rootFinal))
                    {
                        SafeFs.DeleteTree(fullPath, rootFinal, withSelf: false);
                        SafeFs.DeleteRoot(fullPath, rootFinal);
                    }
                    if (Directory.Exists(fullPath))
                        remainingCount++;
                }
                else if (File.Exists(fullPath))
                {
                    string? parentDir = Path.GetDirectoryName(fullPath);
                    string? rootFinal = !string.IsNullOrWhiteSpace(parentDir) ? SafeFs.RootFinal(parentDir) : null;
                    if (!string.IsNullOrEmpty(rootFinal) && SafeFs.IsPlainOrWofFile(fullPath))
                        SafeFs.DeleteUnder(fullPath, rootFinal);
                    if (File.Exists(fullPath))
                        remainingCount++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                remainingCount++;
            }
        }

        long bytesAfter = MeasurePathsTotal(targets, CancellationToken.None);
        long freed = Math.Max(0, bytesBefore - bytesAfter);
        if (freed > 0)
        {
            result.BytesFreedTotal += freed;
            RecordLocalAiTouchedDrives(result, item);
        }

        if (canceled)
        {
            result.FailedCount++;
            result.Messages.Add(freed > 0
                ? $"{item.Title}: отменено (успело освободиться {Sh.Size(freed)})."
                : $"{item.Title}: отменено.");
        }
        else if (remainingCount == 0)
        {
            result.AppliedCount++;
            RecordLocalAiTouchedDrives(result, item);
            result.Messages.Add(freed > 0
                ? $"{item.Title}: удалено ({Sh.Size(freed)})."
                : $"{item.Title}: программа уже удалена.");
        }
        else
        {
            result.FailedCount++;
            string hint = BuildLockedFileHint(item.LockedHintAppName);
            result.Messages.Add(freed > 0
                ? $"{item.Title}: освобождено {Sh.Size(freed)}, но часть файлов занята — {hint}."
                : $"{item.Title}: файлы программы заняты — {hint}.");
        }
    }

    private static void DeleteTreeWithExclusions(
        string dir,
        string rootFinal,
        HashSet<string> excludedFiles,
        CancellationToken ct)
    {
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(dir).ToList(); }
        catch { return; }

        foreach (var entry in entries)
        {
            if (ct.IsCancellationRequested)
                return;

            FileAttributes attrs;
            try { attrs = File.GetAttributes(entry); }
            catch { continue; }

            if ((attrs & FileAttributes.Directory) != 0 && (attrs & FileAttributes.ReparsePoint) == 0)
            {
                DeleteTreeWithExclusions(entry, rootFinal, excludedFiles, ct);
                if (!DirectoryHasAnyEntries(entry))
                    SafeFs.DeleteUnder(entry, rootFinal);
            }
            else
            {
                string fullEntry;
                try { fullEntry = Path.GetFullPath(entry).TrimEnd('\\'); }
                catch { continue; }

                if (excludedFiles.Contains(fullEntry))
                    continue;

                SafeFs.DeleteUnder(entry, rootFinal);
            }
        }
    }

    private static bool DirectoryHasAnyEntries(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return true; }
    }

    private static bool DirectoryHasNonExcludedFiles(string dir, HashSet<string> excludedFiles)
    {
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in Directory.EnumerateFiles(dir, "*", opts))
            {
                string full = Path.GetFullPath(file).TrimEnd('\\');
                if (!excludedFiles.Contains(full))
                    return true;
            }
            return false;
        }
        catch { return true; }
    }

    private static long MeasurePathsTotal(IEnumerable<string> paths, CancellationToken ct)
    {
        long total = 0;
        foreach (var p in paths)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(p)) continue;
            if (!SafeFs.IsLocalNoLinks(p) || SafeFs.IsProtectedSystemPath(p)) continue;
            if (Directory.Exists(p))
                total += DiskAnalyzer.MeasureFolder(p, ct);
            else if (File.Exists(p) && SafeFs.IsPlainOrWofFile(p))
                total += GetFileLengthSafe(p);
        }
        return total;
    }

    private static bool IsInnoUninstallerRunning(DateTime started)
    {
        bool running = false;
        foreach (var pr in Process.GetProcesses())
        {
            try
            {
                if (!running)
                {
                    string name = pr.ProcessName;
                    bool matches = name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
                                   name.StartsWith("_iu", StringComparison.OrdinalIgnoreCase);
                    if (matches && pr.StartTime >= started.AddSeconds(-2))
                        running = true;
                }
            }
            catch { }
            finally
            {
                try { pr.Dispose(); } catch { }
            }
        }
        return running;
    }

    /// <summary>
    /// Returns true when <paramref name="fullPath"/> is local, non-protected, absent from disk
    /// (not even a dangling reparse point), and its nearest existing ancestor has no symbolic links.
    /// </summary>
    private static bool IsAlreadyAbsentInSafeParent(string fullPath)
    {
        if (!SafeFs.IsLocal(fullPath) || SafeFs.IsProtectedSystemPath(fullPath))
            return false;

        try
        {
            string normalized = Path.GetFullPath(fullPath).TrimEnd('\\');
            string? root = Path.GetPathRoot(normalized);
            if (string.IsNullOrEmpty(root) || normalized.Length <= root.Length)
                return false;

            string? cur = Path.GetDirectoryName(normalized);
            while (!string.IsNullOrEmpty(cur) && cur.Length >= root.Length)
            {
                if (SafeFs.IsLocalNoLinks(cur))
                    return !EntryExistsIncludingReparse(normalized);

                // Existing ancestor failed IsLocalNoLinks: symlink or inaccessible path.
                if (EntryExistsIncludingReparse(cur))
                    return false;

                string? next = Path.GetDirectoryName(cur);
                if (string.Equals(next, cur, StringComparison.OrdinalIgnoreCase))
                    break;
                cur = next;
            }
        }
        catch { }

        return false;
    }

    private static bool EntryExistsIncludingReparse(string fullPath)
    {
        if (Path.Exists(fullPath))
            return true;
        try
        {
            _ = File.GetAttributes(fullPath);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; }
    }

    private static void RecordTouchedDrive(SmartAuditApplyResult result, string? path)
    {
        if (!string.IsNullOrWhiteSpace(path) && SafeFs.IsLocal(path))
            result.TouchedDrives.Add(char.ToUpperInvariant(path[0]));
    }

    private static void RecordLocalAiTouchedDrives(SmartAuditApplyResult result, SmartAuditItem item)
    {
        RecordTouchedDrive(result, item.SourcePath);
        if (item.TargetPaths != null)
        {
            foreach (var path in item.TargetPaths)
                RecordTouchedDrive(result, path);
        }
        RecordTouchedDrive(result, item.UninstallerPath);
    }

    private static string BuildLockedFileHint(string? appName)
    {
        if (!string.IsNullOrWhiteSpace(appName))
            return $"закройте {appName} и повторите";
        return "закройте программу, которая использует эти файлы, и повторите";
    }

    private static List<SmartAuditDriveDelta> BuildDriveDeltas(
        IReadOnlyList<SmartAuditDriveSnapshot> before,
        IReadOnlyList<SmartAuditDriveSnapshot> after)
    {
        var afterMap = after.ToDictionary(d => d.Letter);
        var deltas = new List<SmartAuditDriveDelta>();

        foreach (var b in before)
        {
            if (!afterMap.TryGetValue(b.Letter, out var a))
                continue;

            double beforeGb = b.FreeBytes / BytesPerGb;
            double afterGb = a.FreeBytes / BytesPerGb;
            double growthPct = b.FreeBytes > 0
                ? (a.FreeBytes - b.FreeBytes) * 100.0 / b.FreeBytes
                : 0;

            deltas.Add(new SmartAuditDriveDelta(
                b.Letter,
                Math.Round(beforeGb, 2),
                Math.Round(afterGb, 2),
                Math.Round(growthPct, 1),
                Math.Round(b.UsedPercent, 1),
                Math.Round(a.UsedPercent, 1),
                b.IsSsd));
        }

        return deltas;
    }

    internal static Dictionary<string, string> BuildSoftEnvMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                map[key] = value;
        }

        foreach (System.Collections.DictionaryEntry de in Environment.GetEnvironmentVariables(EnvironmentVariableTarget.Machine))
            if (de.Key is string k && de.Value is string v) Add(k, v);

        foreach (System.Collections.DictionaryEntry de in Environment.GetEnvironmentVariables(EnvironmentVariableTarget.User))
            if (de.Key is string k && de.Value is string v) Add(k, v);

        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Add("SystemRoot", win);
        Add("windir", win);
        Add("SystemDrive", Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\'));
        Add("ProgramFiles", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add("ProgramW6432", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add("ProgramFiles(x86)", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add("CommonProgramFiles", Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles));
        Add("CommonProgramFiles(x86)", Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86));
        Add("ProgramData", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        Add("USERPROFILE", CleanupPaths.Profile);
        Add("LOCALAPPDATA", Path.Combine(CleanupPaths.Profile, "AppData", "Local"));
        Add("APPDATA", Path.Combine(CleanupPaths.Profile, "AppData", "Roaming"));

        return map;
    }

    internal static string ExpandEnvSoft(string input, IReadOnlyDictionary<string, string> env) =>
        Regex.Replace(input, @"%([^%]+)%", m =>
            env.TryGetValue(m.Groups[1].Value, out string? val) && !string.IsNullOrEmpty(val)
                ? val
                : m.Value);

    internal static string ExtractArguments(string? rawCommand, string resolvedExe)
    {
        if (string.IsNullOrWhiteSpace(rawCommand)) return "";
        string trimmed = rawCommand.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1 && endQuote + 1 < trimmed.Length)
                return trimmed[(endQuote + 1)..].Trim();
            return "";
        }

        if (trimmed.StartsWith(resolvedExe, StringComparison.OrdinalIgnoreCase) && trimmed.Length > resolvedExe.Length)
            return trimmed[resolvedExe.Length..].Trim();

        int idx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx > 0 && idx + 4 < trimmed.Length)
            return trimmed[(idx + 4)..].Trim();

        return "";
    }

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            _ = SendMessageTimeoutW(
                HWND_BROADCAST,
                WM_SETTINGCHANGE,
                UIntPtr.Zero,
                "Environment",
                SMTO_ABORTIFHUNG,
                2000,
                out _);
        }
        catch { }
    }

    private static void ScanDriverLeftovers(SmartAuditReport report, CancellationToken ct)
    {
        DriverAuditReport drvReport;
        try
        {
            drvReport = DriverAudit.Scan(ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Skip("Smart Audit (драйверы): " + ex.Message);
            return;
        }

        report.DriverAudit = drvReport;
        bool isAdmin = drvReport.IsAdmin;
        bool wmiOk = drvReport.ActiveQuerySucceeded;

        foreach (var f in drvReport.Findings)
        {
            bool isProtected = f.IsProtected || f.Kind == DriverFindingKind.ActiveProtected;
            bool isRemovableStorePkg = f.Kind is DriverFindingKind.OldInactive or DriverFindingKind.InactiveAltGpuVersion;
            bool blockedByWmi = isRemovableStorePkg && !wmiOk;
            bool requiresAdmin = !isProtected && !isAdmin;

            string verText = !string.IsNullOrEmpty(f.MarketingVersion) && !string.IsNullOrEmpty(f.Version) && f.MarketingVersion != f.Version
                ? $"{f.MarketingVersion} ({f.Version})"
                : (!string.IsNullOrEmpty(f.MarketingVersion) ? f.MarketingVersion : f.Version);

            var descParts = new List<string>();
            if (!string.IsNullOrEmpty(f.OemInf)) descParts.Add(f.OemInf);
            if (!string.IsNullOrEmpty(verText)) descParts.Add($"версия {verText}");
            if (!string.IsNullOrEmpty(f.Date)) descParts.Add($"от {f.Date}");
            string description = descParts.Count > 0
                ? string.Join(" · ", descParts)
                : (f.Note ?? "");

            if (!string.IsNullOrEmpty(f.Note) && descParts.Count > 0)
                description += "\n" + f.Note;

            var detailLines = new List<string>();
            if (!string.IsNullOrEmpty(f.OemInf)) detailLines.Add($"Пакет: {f.OemInf}");
            if (!string.IsNullOrEmpty(f.OriginalInfName)) detailLines.Add($"Исходный INF: {f.OriginalInfName}");
            if (!string.IsNullOrEmpty(verText)) detailLines.Add($"Версия: {verText}");
            if (!string.IsNullOrEmpty(f.Date)) detailLines.Add($"Дата: {f.Date}");
            if (!string.IsNullOrEmpty(f.RepositoryPath)) detailLines.Add($"Путь: {f.RepositoryPath}");
            if (!string.IsNullOrEmpty(f.Note)) detailLines.Add(f.Note);

            SmartAuditRisk risk = f.Kind switch
            {
                DriverFindingKind.ActiveProtected => SmartAuditRisk.Low,
                DriverFindingKind.InstallerLeftover => SmartAuditRisk.Low,
                DriverFindingKind.OrphanFolder => SmartAuditRisk.Low,
                DriverFindingKind.InactiveAltGpuVersion => SmartAuditRisk.Medium,
                DriverFindingKind.OldInactive => f.IsSuperseded ? SmartAuditRisk.Low : SmartAuditRisk.Medium,
                _ => SmartAuditRisk.Medium
            };

            // Safe defaults: never pre-select protected packages, newer/alt GPU versions, or non-superseded standalone packages.
            bool preSelect = !isProtected
                && !requiresAdmin
                && !blockedByWmi
                && (f.Kind == DriverFindingKind.OrphanFolder
                    || f.Kind == DriverFindingKind.InstallerLeftover
                    || (f.Kind == DriverFindingKind.OldInactive && f.IsSuperseded));

            report.Items.Add(new SmartAuditItem
            {
                Id = f.Id,
                Category = SmartAuditCategory.DriverLeftovers,
                Risk = risk,
                Title = f.DisplayName,
                Description = description,
                Detail = string.Join("\n", detailLines),
                Bytes = f.Bytes,
                RequiresAdmin = requiresAdmin || blockedByWmi,
                IsSelected = preSelect,
                SourcePath = f.RepositoryPath,
                DriverKind = f.Kind,
                DriverInf = f.OemInf,
                DriverVersion = verText,
                DriverDate = f.Date,
                IsProtected = isProtected,
                IsNewerThanActiveGpu = f.IsNewerThanActiveGpu
            });
        }
    }

    private static void ApplyDriverLeftoverItem(SmartAuditItem item, SmartAuditApplyResult result)
    {
        if (item.IsProtected || item.DriverKind == DriverFindingKind.ActiveProtected)
        {
            result.FailedCount++;
            result.Messages.Add($"Пропущен защищённый активный драйвер: {item.Title}");
            return;
        }

        if (!DriverAudit.IsCurrentProcessAdmin())
        {
            result.FailedCount++;
            result.Messages.Add($"Нужны права администратора для удаления: {item.Title}");
            return;
        }

        (bool Ok, string Message) outcome = item.DriverKind switch
        {
            DriverFindingKind.OldInactive or DriverFindingKind.InactiveAltGpuVersion
                => DriverAudit.DeleteDriverPackage(item.DriverInf),
            DriverFindingKind.OrphanFolder
                => DriverAudit.DeleteOrphanFolder(item.SourcePath),
            DriverFindingKind.InstallerLeftover
                => DriverAudit.DeleteInstallerLeftover(item.SourcePath),
            _ => (false, $"Неизвестный тип элемента драйвера: {item.Title}")
        };

        if (outcome.Ok)
        {
            result.AppliedCount++;
            result.BytesFreedTotal += item.Bytes;
            char driveLetter = !string.IsNullOrWhiteSpace(item.SourcePath) && item.SourcePath.Length >= 2 && item.SourcePath[1] == ':'
                ? char.ToUpperInvariant(item.SourcePath[0])
                : 'C';
            result.TouchedDrives.Add(driveLetter);
            result.Messages.Add(outcome.Message);
        }
        else
        {
            result.FailedCount++;
            result.Messages.Add(outcome.Message);
        }
    }
}
