// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Merno.Core;

/// <summary>Значки программ прямо из их exe/ico/png — как в Проводнике. Кэшируются, безопасны для фонового потока.</summary>
public static class FileIcons
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint attr; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIcons(string lpszFile, int nIconIndex, int cxIcon, int cyIcon, IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);
    [DllImport("shell32.dll", EntryPoint = "#727")] static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; public SIZE(int w, int h) { cx = w; cy = h; } }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [ComImport, Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImageList
    {
        int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        int SetOverlayImage(int iImage, int iOverlay);
        int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        int Draw(IntPtr pimldp);
        int Remove(int i);
        int GetIcon(int i, int flags, out IntPtr picon);
    }

    const uint SHGFI_ICON = 0x100, SHGFI_LARGEICON = 0x0, SHGFI_SYSICONINDEX = 0x4000;
    const int SHIL_EXTRALARGE = 2; // 48x48
    const int ILD_TRANSPARENT = 1;
    static readonly Guid IID_IImageList = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Regex ExeCmdRx = new(@"^(.+?\.(?:exe|ico|dll|lnk|cpl|msc))(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex ShellAppRx = new(@"^shell:AppsFolder\\[A-Za-z0-9._-]+![A-Za-z0-9._-]+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex TargetSizeRx = new(@"targetsize-(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex ScaleRx = new(@"scale-(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Путь вида «C:\a.exe,0», «"C:\a.exe" /S» или «"C:\a.exe"» → файл и номер значка.</summary>
    internal static (string? File, int Index) Parse(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return (null, 0);
        spec = spec.Trim();
        int idx = 0, comma = spec.LastIndexOf(',');
        if (comma > 2 && int.TryParse(spec[(comma + 1)..].Trim(), out var i)) { idx = i; spec = spec[..comma].Trim(); }

        if (spec.StartsWith('"'))
        {
            int close = spec.IndexOf('"', 1);
            if (close > 1) spec = spec[1..close];
        }

        var direct = TrustedPaths.FromUser(spec);
        if (direct != null && File.Exists(direct)) return (direct, idx);

        var m = ExeCmdRx.Match(spec);
        if (m.Success)
        {
            var fromCmd = TrustedPaths.FromUser(m.Groups[1].Value.Trim().Trim('"'));
            if (fromCmd != null && File.Exists(fromCmd)) return (fromCmd, idx);
        }

        return (direct, idx);
    }

    public static ImageSource? Get(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        lock (Cache) if (Cache.TryGetValue(spec, out var c)) return c;
        ImageSource? img = null;
        try
        {
            if (ShellAppRx.IsMatch(spec.Trim()))
            {
                img = ExtractShellAppBitmap(spec.Trim(), 64);
                img?.Freeze();
                lock (Cache) Cache[spec] = img;
                return img;
            }
            var (file, idx) = Parse(spec);
            if (file != null && File.Exists(file) && SafeFs.IsLocalNoLinks(file))   // путь из реестра: по сети и ссылкам не ходим
            {
                if (Environment.IsPrivilegedProcess && !Helper.IsSystemPath(file) && !AppSettings.ReadOnly && Helper.IsInstalledBuild)
                {
                    // файл из HKCU/папки пользователя: администратор в установленной сборке не декодирует его, только копирует пиксели
                    var bytes = Helper.IconBytes(file, idx);
                    if (bytes != null)
                    {
                        img = BitmapSource.Create(48, 48, 96, 96, PixelFormats.Bgra32, null, bytes, 48 * 4);
                        img.Freeze();
                    }
                }
                else
                {
                    img = ExtractBitmap(file, idx, 64);
                    img?.Freeze();
                }
            }
        }
        catch { img = null; }
        lock (Cache) Cache[spec] = img;
        return img;
    }

    /// <summary>Извлекает значок в высоком разрешении (64×64 / 48×48 вместо устаревшего 32×32).</summary>
    internal static BitmapSource? ExtractBitmap(string file, int idx, int targetSize = 64)
    {
        var ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif")
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(file);
            bmp.DecodePixelWidth = targetSize;
            bmp.EndInit();
            return bmp;
        }

        if (ext == ".ico")
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var best = decoder.Frames
                    .Where(f => f.PixelWidth > 0 && f.PixelHeight > 0)
                    .OrderBy(f => f.PixelWidth >= targetSize ? 0 : 1)
                    .ThenBy(f => f.PixelWidth >= targetSize ? f.PixelWidth : -f.PixelWidth)
                    .ThenByDescending(f => f.Format.BitsPerPixel)
                    .FirstOrDefault();
                if (best != null) return best;
            }
            catch { }
        }

        IntPtr h = ExtractHighResHIcon(file, idx, targetSize);
        if (h == IntPtr.Zero) return null;
        try
        {
            return Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        finally { DestroyIcon(h); }
    }

    internal static IntPtr ExtractHighResHIcon(string file, int idx, int targetSize)
    {
        // 1. PrivateExtractIcons достаёт реальный кадр 64x64 / 48x48 из exe/dll/ico (поддерживает и -ID ресурсов)
        try
        {
            var hIcons = new IntPtr[1];
            var ids = new uint[1];
            if (PrivateExtractIcons(file, idx, targetSize, targetSize, hIcons, ids, 1, 0) > 0 && hIcons[0] != IntPtr.Zero)
                return hIcons[0];
        }
        catch { }

        // 2. Системный ImageList 48x48 (для .lnk и файлов без собственных ресурсов — как в Проводнике)
        if (idx == 0)
        {
            try
            {
                var info = new SHFILEINFO();
                if (SHGetFileInfo(file, 0, ref info, (uint)Marshal.SizeOf(info), SHGFI_SYSICONINDEX) != IntPtr.Zero)
                {
                    Guid iid = IID_IImageList;
                    if (SHGetImageList(SHIL_EXTRALARGE, ref iid, out var list) == 0 && list != null)
                    {
                        try
                        {
                            if (list.GetIcon(info.iIcon, ILD_TRANSPARENT, out var hImg) == 0 && hImg != IntPtr.Zero)
                                return hImg;
                        }
                        finally { Marshal.ReleaseComObject(list); }
                    }
                }
            }
            catch { }
        }

        // 3. Fallback на классический 32x32
        var large = new IntPtr[1];
        if (ExtractIconEx(file, idx, large, null, 1) > 0 && large[0] != IntPtr.Zero) return large[0];
        var shfi = new SHFILEINFO();
        SHGetFileInfo(file, 0, ref shfi, (uint)Marshal.SizeOf(shfi), SHGFI_ICON | SHGFI_LARGEICON);
        return shfi.hIcon;
    }

    static BitmapSource? ExtractShellAppBitmap(string shellUri, int targetSize)
    {
        IShellItemImageFactory? factory = null;
        try
        {
            SHCreateItemFromParsingName(shellUri, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
            if (factory == null) return null;
            const int SIIGBF_BIGGERSIZEOK = 0x1;
            const int SIIGBF_ICONONLY = 0x4;
            if (factory.GetImage(new SIZE(targetSize, targetSize), SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY, out var hbm) == 0 && hbm != IntPtr.Zero)
            {
                try { return Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
                finally { DeleteObject(hbm); }
            }
        }
        catch { }
        finally
        {
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
        return null;
    }

    /// <summary>Есть ли в exe/dll свои значки (у служебных помощников их часто нет — Windows рисует пустой «файл»).</summary>
    public static bool HasOwnIcon(string file)
    {
        if (!SafeFs.IsLocalNoLinks(file)) return true;
        if (!Helper.IsSystemPath(file)) return true;   // значок попробует helper, но в администраторе файл не разбираем
        try { return ExtractIconEx(file, -1, null, null, 0) > 0; } catch { return true; }
    }

    /// <summary>Логотип приложения Windows из папки пакета (Assets\StoreLogo.scale-100.png и т.п.).</summary>
    public static string? AppxLogo(string installDir, string logoRel)
    {
        try
        {
            if (string.IsNullOrEmpty(installDir) || string.IsNullOrEmpty(logoRel) || !SafeFs.IsLocalNoLinks(installDir)) return null;
            string root = Path.GetFullPath(installDir).TrimEnd('\\');
            string full = Path.GetFullPath(Path.Combine(root, logoRel));
            // логотип не может выходить за папку пакета
            if (!full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            var dir = Path.GetDirectoryName(full); var name = Path.GetFileNameWithoutExtension(full); var ext = Path.GetExtension(full);
            if (dir == null || !Directory.Exists(dir)) return null;
            if (File.Exists(full) && SafeFs.IsLocalNoLinks(full)) return full;
            try
            {
                return Directory.GetFiles(dir, name + "*" + ext).Where(SafeFs.IsLocalNoLinks)
                    .OrderBy(LogoRank)
                    .ThenBy(f => f.Contains("altform-unplated", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .FirstOrDefault();
            }
            catch
            {
                // В защищённой папке WindowsApps листинг часто запрещён без прав админа, но чтение по точному имени работает
                foreach (var s in new[] { ".targetsize-48_altform-unplated", ".targetsize-48", ".targetsize-64_altform-unplated", ".targetsize-64", ".scale-200", ".scale-150", ".scale-100" })
                {
                    var cand = Path.Combine(dir, name + s + ext);
                    if (File.Exists(cand) && SafeFs.IsLocalNoLinks(cand)) return cand;
                }
                return null;
            }
        }
        catch { return null; }
    }

    static int LogoRank(string path)
    {
        var fn = Path.GetFileName(path);
        int penalty = fn.Contains("contrast-", StringComparison.OrdinalIgnoreCase) ? 1000 : 0;
        var tm = TargetSizeRx.Match(fn);
        if (tm.Success && int.TryParse(tm.Groups[1].Value, out int ts))
        {
            if (ts is >= 48 and <= 96) return penalty + (ts - 48);
            if (ts > 96) return penalty + 60 + (ts - 96);
            if (ts >= 32) return penalty + 300 + (48 - ts);
            return penalty + 500 + (32 - ts);
        }
        var sm = ScaleRx.Match(fn);
        if (sm.Success && int.TryParse(sm.Groups[1].Value, out int sc))
        {
            return sc switch { 200 => penalty + 10, 150 => penalty + 15, 100 => penalty + 25, > 200 => penalty + 40, _ => penalty + 400 };
        }
        return penalty + 200;
    }
}
