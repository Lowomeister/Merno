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

/// <summary>
/// Read-only diagnostics and safe, backup-backed fixes for low-space drives (SSD and HDD),
/// Recycle Bin, startup executables launched from Downloads, dead PATH entries,
/// orphaned SDK folders, and local AI models.
/// </summary>
public static partial class SmartAudit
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

}
