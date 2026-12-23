// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Merno.Core;

/// <summary>
/// Безопасное удаление для очистки (Merno работает с правами администратора).
/// Обычное File.Delete(путь) идёт по пути заново: если кто-то успел подменить папку ссылкой (junction),
/// удалится чужой файл. Здесь файл сначала открывается (сама ссылка, а не то, куда она ведёт),
/// проверяется его настоящее место, и удаляется именно открытый файл — подмена после открытия ничего не даёт.
/// </summary>
public static class SafeFs
{
    const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80, FILE_WRITE_ATTRIBUTES = 0x100, SYNCHRONIZE = 0x00100000;
    const uint FILE_SHARE_ALL = 0x7, OPEN_EXISTING = 3;
    const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    const int FileBasicInfo = 0, FileDispositionInfo = 4, FileDispositionInfoEx = 21;
    const uint DISP_DELETE = 0x1, DISP_POSIX = 0x2, DISP_IGNORE_READONLY = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct FILE_BASIC_INFO { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint FileAttributes; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder buf, uint len, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref uint info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref byte info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref FILE_BASIC_INFO info, uint size);

    private static readonly ConcurrentDictionary<char, (DriveType Type, long ExpiresTick)> DriveTypeCache = new();
    private const long DriveTypeCacheTtlMs = 15_000;

    private static DriveType CachedDriveType(char driveLetter)
    {
        char key = char.ToUpperInvariant(driveLetter);
        long now = Environment.TickCount64;
        if (DriveTypeCache.TryGetValue(key, out var cached) && now < cached.ExpiresTick)
            return cached.Type;
        var type = new DriveInfo(key.ToString()).DriveType;
        DriveTypeCache[key] = (type, now + DriveTypeCacheTtlMs);
        return type;
    }

    /// <summary>
    /// Путь на диске этого компьютера: «C:\…», не сетевой (\\сервер, //, \\?\UNC, \\.\) и не на подключённом сетевом диске.
    /// Пути из реестра и чужих файлов проверять этим до File.Exists и чтения: иначе Merno с правами администратора
    /// пойдёт по сети (вход по NTLM, зависание на таймауте, разбор чужого файла).
    /// </summary>
    public static bool IsLocal(string path) => IsLocal(path, CachedDriveType);

    internal static bool IsLocal(string path, Func<char, DriveType> driveType)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 3) return false;
        if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return false;
        try { return driveType(path[0]) is not (DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown); }
        catch { return false; }
    }

    /// <summary>
    /// Локальный путь без символьных ссылок в компонентах. Junction (mount point) пропускаем: он ведёт только
    /// на локальный том. Symbolic link может вести на \\сервер\share, поэтому такой путь отвергаем.
    /// Проверяются только существующие пути (FindFirstFile).
    /// </summary>
    public static bool IsLocalNoLinks(string path)
    {
        try
        {
            if (!IsLocal(path)) return false;
            string full = System.IO.Path.GetFullPath(path);
            string? root = System.IO.Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || full.Length <= root.Length) return true;
            string cur = root.TrimEnd('\\') + "\\";
            foreach (var part in full[root.Length..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length == 0 || part.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return false;
                cur = System.IO.Path.Combine(cur, part);
                if (!SafeComponent(cur)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FindTime { public uint Low, High; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WIN32_FIND_DATA
    {
        public uint FileAttributes;
        public FindTime CreationTime, LastAccessTime, LastWriteTime;
        public uint FileSizeHigh, FileSizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr FindFirstFileW(string name, out WIN32_FIND_DATA data);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool FindClose(IntPtr h);

    const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
    const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x00000004;
    const uint IO_REPARSE_TAG_MOUNT_POINT = 0xA0000003;
    const uint IO_REPARSE_TAG_WOF = 0x80000017;
    const uint IO_REPARSE_TAG_APPEXECLINK = 0x8000001B;
    const uint IO_REPARSE_TAG_CLOUD = 0x9000001A;
    const int ERROR_ACCESS_DENIED = 5;
    const int FileAttributeTagInfo = 9;
    const int GetFileExInfoStandard = 0;

    [StructLayout(LayoutKind.Sequential)]
    struct FILE_ATTRIBUTE_TAG_INFO { public uint FileAttributes, ReparseTag; }

    [StructLayout(LayoutKind.Sequential)]
    struct WIN32_FILE_ATTRIBUTE_DATA
    {
        public uint FileAttributes;
        public FindTime CreationTime, LastAccessTime, LastWriteTime;
        public uint FileSizeHigh, FileSizeLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int FileInformationClass, out FILE_ATTRIBUTE_TAG_INFO lpFileInformation, uint dwBufferSize);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetFileAttributesExW(string lpFileName, int fInfoLevelId, out WIN32_FILE_ATTRIBUTE_DATA lpFileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MoveFileExW(string lpExistingFileName, string? lpNewFileName, uint dwFlags);

    internal static bool IsSafeReparseTag(uint tag) =>
        tag == IO_REPARSE_TAG_MOUNT_POINT ||
        tag == IO_REPARSE_TAG_WOF ||
        tag == IO_REPARSE_TAG_APPEXECLINK ||
        (tag & 0xFFFF0FFF) == IO_REPARSE_TAG_CLOUD;

    /// <summary>true if path is a regular file or WOF-compressed file (transparent NTFS compression, not a symlink/junction/alias).</summary>
    internal static bool IsPlainOrWofFile(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) == 0) return true;
            using var fh = Open(path, FILE_READ_ATTRIBUTES);
            return !fh.IsInvalid &&
                GetFileInformationByHandleEx(fh, FileAttributeTagInfo, out var tagInfo, (uint)Marshal.SizeOf<FILE_ATTRIBUTE_TAG_INFO>()) &&
                tagInfo.ReparseTag == IO_REPARSE_TAG_WOF;
        }
        catch { return false; }
    }

    /// <summary>true — обычный компонент или безопасная точка повторного разбора (junction/WOF/AppExecLink/Cloud); false — symlink, другая ссылка или нет доступа.</summary>
    static bool SafeComponent(string path)
    {
        IntPtr h = FindFirstFileW(path, out var data);
        if (h != new IntPtr(-1))
        {
            try
            {
                if ((data.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0) return true;
                return IsSafeReparseTag(data.Reserved0);
            }
            finally { FindClose(h); }
        }

        if (Marshal.GetLastWin32Error() != ERROR_ACCESS_DENIED) return false;

        using var fh = Open(path, FILE_READ_ATTRIBUTES);
        if (!fh.IsInvalid && GetFileInformationByHandleEx(fh, FileAttributeTagInfo, out var tagInfo, (uint)Marshal.SizeOf<FILE_ATTRIBUTE_TAG_INFO>()))
        {
            if ((tagInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0) return true;
            return IsSafeReparseTag(tagInfo.ReparseTag);
        }

        if (GetFileAttributesExW(path, GetFileExInfoStandard, out var attrData))
            return (attrData.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0;

        return false;
    }

    static SafeFileHandle Open(string path, uint access) =>
        CreateFileW(path, access, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);

    static string? Final(SafeFileHandle h)
    {
        var sb = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
        if (n == 0) return null;
        if (n >= sb.Capacity) { sb = new StringBuilder((int)n + 1); n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0); if (n == 0) return null; }
        return sb.ToString().TrimEnd('\\');
    }

    /// <summary>Настоящий путь папки-корня очистки. null — папки нет, к ней нет доступа или она сама — ссылка (такую не чистим).</summary>
    public static string? RootFinal(string dir)
    {
        try
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return null;
            using var h = Open(dir, FILE_READ_ATTRIBUTES | SYNCHRONIZE);
            if (h.IsInvalid) return null;
            return Final(h);
        }
        catch { return null; }
    }

    /// <summary>Удалить файл или пустую папку, только если открытый объект действительно лежит внутри root (root — из RootFinal).
    /// Ссылка (junction/symlink) удаляется сама, без того, на что она указывает.</summary>
    public static bool DeleteUnder(string path, string rootFinal) =>
        !string.IsNullOrEmpty(rootFinal) && DeleteChecked(path, real => real.StartsWith(rootFinal + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>Удалить саму (уже пустую) папку-корень, только если это та же папка, что дала RootFinal.</summary>
    public static bool DeleteRoot(string dir, string rootFinal) =>
        !string.IsNullOrEmpty(rootFinal) && DeleteChecked(dir, real => string.Equals(real, rootFinal, StringComparison.OrdinalIgnoreCase));

    static bool DeleteChecked(string path, Func<string, bool> placeOk)
    {
        try
        {
            using var h = Open(path, DELETE | FILE_READ_ATTRIBUTES | FILE_WRITE_ATTRIBUTES | SYNCHRONIZE);
            if (h.IsInvalid) return false;   // занят (открыт без права на удаление) или нет доступа — пропускаем
            var real = Final(h);
            if (real == null || !placeOk(real)) return false;
            uint flags = DISP_DELETE | DISP_POSIX | DISP_IGNORE_READONLY;
            if (SetFileInformationByHandle(h, FileDispositionInfoEx, ref flags, 4)) return true;
            // старая Windows 10 (до 1809): снимаем «только чтение» через тот же открытый файл и удаляем по-старому
            var basic = new FILE_BASIC_INFO { FileAttributes = 0x80 };   // FILE_ATTRIBUTE_NORMAL, время не меняем (0)
            SetFileInformationByHandle(h, FileBasicInfo, ref basic, (uint)Marshal.SizeOf<FILE_BASIC_INFO>());
            byte del = 1;
            return SetFileInformationByHandle(h, FileDispositionInfo, ref del, 1);
        }
        catch { return false; }
    }

    /// <summary>Удалить содержимое папки dir (и саму папку, если withSelf), не выходя за rootFinal. Ссылки удаляются как ссылки.</summary>
    public static void DeleteTree(string dir, string rootFinal, bool withSelf)
    {
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(dir).ToList(); } catch { entries = Array.Empty<string>(); }
        foreach (var e in entries)
        {
            FileAttributes a;
            try { a = File.GetAttributes(e); } catch { continue; }
            if ((a & FileAttributes.Directory) != 0 && (a & FileAttributes.ReparsePoint) == 0) DeleteTree(e, rootFinal, true);
            else DeleteUnder(e, rootFinal);
        }
        if (withSelf) DeleteUnder(dir, rootFinal);
    }

    /// <summary>Убрать опустевшие папки внутри dir (снизу вверх), не заходя в ссылки. Непустые папки не удаляются (Windows не даст).</summary>
    public static void PruneEmpty(string dir, string rootFinal)
    {
        IEnumerable<string> subs;
        try { subs = Directory.EnumerateDirectories(dir).ToList(); } catch { return; }
        foreach (var d in subs)
        {
            FileAttributes a;
            try { a = File.GetAttributes(d); } catch { continue; }
            if ((a & FileAttributes.ReparsePoint) != 0) continue;
            PruneEmpty(d, rootFinal);
            try { if (!Directory.EnumerateFileSystemEntries(d).Any()) DeleteUnder(d, rootFinal); } catch { }
        }
    }

    /// <summary>Returns true if path is a drive root, Windows directory (or inside it), Program Files root, Users/profile root, or AppData/ProgramData root.</summary>
    internal static bool IsProtectedSystemPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;
        if (path.IndexOf('\0') >= 0) return true;
        string normalized;
        try
        {
            string trimmed = path.Trim().Replace('/', '\\');
            if (trimmed.Length < 3 || !char.IsAsciiLetter(trimmed[0]) || trimmed[1] != ':' || trimmed[2] != '\\') return true;
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            normalized = Path.GetFullPath(trimmed).TrimEnd('\\');
        }
        catch { return true; }

        if (normalized.Length <= 3) return true;

        var protectedExact = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Path.Combine(Path.GetPathRoot(normalized) ?? "C:\\", "Users"),
            Path.Combine(Path.GetPathRoot(normalized) ?? "C:\\", "Program Files"),
            Path.Combine(Path.GetPathRoot(normalized) ?? "C:\\", "Program Files (x86)"),
            Path.Combine(Path.GetPathRoot(normalized) ?? "C:\\", "ProgramData"),
            Path.Combine(Path.GetPathRoot(normalized) ?? "C:\\", "System Volume Information"),
            Path.Combine(Path.GetPathRoot(normalized) ?? "C:\\", "$Recycle.Bin")
        };

        foreach (var exact in protectedExact)
        {
            if (string.IsNullOrWhiteSpace(exact)) continue;
            string p = exact.TrimEnd('\\');
            if (string.Equals(normalized, p, StringComparison.OrdinalIgnoreCase)) return true;
        }

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
        if (string.IsNullOrEmpty(winDir)) winDir = Path.Combine(Path.GetPathRoot(normalized) ?? "C:\\", "Windows");
        if (string.Equals(normalized, winDir, StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith(winDir + "\\", StringComparison.OrdinalIgnoreCase))
            return true;

        // Protect user profile root folders (Desktop, Documents, Downloads, etc.).
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (!string.IsNullOrEmpty(userProfile))
        {
            foreach (var sub in new[]
            {
                "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos",
                "Contacts", "Favorites", "Links", "Saved Games", "Searches", "OneDrive",
                "AppData"
            })
            {
                string profSub = Path.Combine(userProfile, sub);
                if (string.Equals(normalized, profSub, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        // Also block protected system/shared subtrees on any drive.
        string driveRoot = Path.GetPathRoot(normalized) ?? "";
        if (driveRoot.Length == 3)
        {
            static bool IsSameOrUnder(string path, string root) =>
                string.Equals(path, root, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

            string[] protectedSubtrees =
            {
                Path.Combine(driveRoot, "Windows"),
                Path.Combine(driveRoot, "System Volume Information"),
                Path.Combine(driveRoot, "$Recycle.Bin"),
                Path.Combine(driveRoot, "Program Files", "WindowsApps"),
                Path.Combine(driveRoot, "Program Files", "Windows Defender"),
                Path.Combine(driveRoot, "Program Files", "Windows NT"),
                Path.Combine(driveRoot, "Program Files", "Windows Mail"),
                Path.Combine(driveRoot, "Program Files", "Windows Media Player"),
                Path.Combine(driveRoot, "Program Files", "Windows PowerShell"),
                Path.Combine(driveRoot, "Program Files", "Common Files", "Microsoft Shared"),
                Path.Combine(driveRoot, "Program Files (x86)", "WindowsApps"),
                Path.Combine(driveRoot, "Program Files (x86)", "Windows Defender"),
                Path.Combine(driveRoot, "Program Files (x86)", "Windows NT"),
                Path.Combine(driveRoot, "Program Files (x86)", "Windows Mail"),
                Path.Combine(driveRoot, "Program Files (x86)", "Windows Media Player"),
                Path.Combine(driveRoot, "Program Files (x86)", "Windows PowerShell"),
                Path.Combine(driveRoot, "Program Files (x86)", "Common Files", "Microsoft Shared"),
                Path.Combine(driveRoot, "ProgramData", "Microsoft")
            };

            foreach (var sub in protectedSubtrees)
                if (IsSameOrUnder(normalized, sub)) return true;

            string users = Path.Combine(driveRoot, "Users");
            if (string.Equals(normalized, users, StringComparison.OrdinalIgnoreCase))
                return true;

            // Block other users' profiles under Users\<other> (allow only current user's profile subtree).
            if (normalized.StartsWith(users + "\\", StringComparison.OrdinalIgnoreCase))
            {
                bool insideCurrentProfile = !string.IsNullOrEmpty(userProfile) &&
                    normalized.StartsWith(userProfile + "\\", StringComparison.OrdinalIgnoreCase);
                if (!insideCurrentProfile)
                    return true;
            }
        }

        return false;
    }

    /// <summary>Checks whether any existing component of path (including dangling links) is a symlink, junction, or other reparse point.</summary>
    internal static bool HasAnyReparsePoint(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return true;
            string cur = root.TrimEnd('\\') + "\\";
            foreach (var part in full[root.Length..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                cur = Path.Combine(cur, part);
                if (GetFileAttributesExW(cur, GetFileExInfoStandard, out var attrData))
                {
                    if ((attrData.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                        return true;
                    continue;
                }
                if (Path.Exists(cur))
                {
                    var attrs = File.GetAttributes(cur);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        return true;
                }
            }
            return false;
        }
        catch { return true; }
    }

    /// <summary>
    /// Strict path validation for pending delete on reboot via MoveFileEx(MOVEFILE_DELAY_UNTIL_REBOOT).
    /// Allows only fixed local drives, non-system paths, and paths with no symlink/junction/reparse points.
    /// </summary>
    internal static bool IsValidPendingDeletePath(
        string? path,
        Func<char, DriveType>? driveType = null,
        Func<string, bool>? isSystemPath = null,
        Func<string, bool>? hasReparsePoint = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.IndexOf('\0') >= 0 || path.Any(char.IsControl)) return false;

        string candidate = path.Trim().Replace('/', '\\');
        if (candidate.Length < 4 || !char.IsAsciiLetter(candidate[0]) || candidate[1] != ':' || candidate[2] != '\\') return false;
        if (candidate.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        // Reject alternate data streams (colon after drive prefix).
        if (candidate[3..].Contains(':')) return false;
        // Reject trailing dot or space in path segments.
        foreach (var seg in candidate[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg is "." or "..") return false;
            if (seg.EndsWith('.') || seg.EndsWith(' ')) return false;
            if (seg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        }

        string full;
        try { full = Path.GetFullPath(candidate).TrimEnd('\\'); }
        catch { return false; }

        if (full.Length <= 3) return false;

        try
        {
            var dt = (driveType ?? CachedDriveType)(full[0]);
            if (dt != DriveType.Fixed) return false;
        }
        catch { return false; }

        if ((isSystemPath ?? IsProtectedSystemPath)(full)) return false;
        if ((hasReparsePoint ?? HasAnyReparsePoint)(full)) return false;

        return true;
    }

    /// <summary>
    /// Schedules a locked file or empty directory for deletion on next Windows reboot using MoveFileExW.
    /// Must run inside the elevated helper process. Strictly rejects system paths, non-fixed drives, and reparse points.
    /// </summary>
    internal static bool ScheduleDeleteOnReboot(string path)
    {
        if (!Environment.IsPrivilegedProcess) return false;
        if (!IsValidPendingDeletePath(path)) return false;
        try
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (!File.Exists(full) && !Directory.Exists(full)) return false;
            if (HasAnyReparsePoint(full)) return false;
            return MoveFileExW(full, null, MOVEFILE_DELAY_UNTIL_REBOOT);
        }
        catch { return false; }
    }

    /// <summary>
    /// Schedules remaining locked files and subdirectories inside a verified root directory for deletion on reboot (bottom-up).
    /// Returns the number of entries successfully scheduled.
    /// </summary>
    internal static int ScheduleTreeDeleteOnReboot(string dir, string rootFinal)
    {
        if (!Environment.IsPrivilegedProcess) return 0;
        if (string.IsNullOrEmpty(rootFinal) || !IsValidPendingDeletePath(dir)) return 0;
        int scheduled = 0;
        try
        {
            string full = Path.GetFullPath(dir).TrimEnd('\\');
            string? actual = RootFinal(full);
            if (actual == null) return 0;
            bool isRoot = string.Equals(actual, rootFinal, StringComparison.OrdinalIgnoreCase);
            bool isUnder = actual.StartsWith(rootFinal + "\\", StringComparison.OrdinalIgnoreCase);
            if (!isRoot && !isUnder) return 0;

            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(full).ToList(); }
            catch { entries = Array.Empty<string>(); }

            foreach (var entry in entries)
            {
                FileAttributes attrs;
                try { attrs = File.GetAttributes(entry); } catch { continue; }
                if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                if ((attrs & FileAttributes.Directory) != 0)
                    scheduled += ScheduleTreeDeleteOnReboot(entry, rootFinal);
                else if (ScheduleDeleteOnReboot(entry))
                    scheduled++;
            }

            if (ScheduleDeleteOnReboot(full))
                scheduled++;
        }
        catch { }
        return scheduled;
    }

    /// <summary>Rejects any reparse point (junction or symlink) on any existing component of path.</summary>
    internal static bool HasNoReparsePoints(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string full = Path.GetFullPath(path);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return false;
            string cur = root.TrimEnd('\\') + "\\";
            foreach (var part in full[root.Length..].Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                cur = Path.Combine(cur, part);
                if (File.Exists(cur) || Directory.Exists(cur))
                {
                    if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0)
                        return false;
                }
            }
            return true;
        }
        catch { return false; }
    }
}
