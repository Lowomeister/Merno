// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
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
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] static extern int GetObjectBitmap(IntPtr hgdiobj, int cbBuffer, out BITMAP lpvObject);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[]? lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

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

    readonly record struct CacheEntry(ImageSource? Img, long Tick);
    const long NegativeTtlMs = 60_000;
    static readonly Dictionary<string, CacheEntry> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, Lazy<ImageSource?>> InFlight = new(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim AsyncGate = new(8, 8);
    static readonly BlockingCollection<Action> StaQueue = new();
    static readonly Thread StaThread = StartStaThread();
    static readonly Regex ExeCmdRx = new(@"^(.+?\.(?:exe|ico|dll|lnk|cpl|msc))(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex ShellAppRx = new(@"^shell:AppsFolder\\[A-Za-z0-9._\-$ +/]+![A-Za-z0-9._\-$ +/]+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex TargetSizeRx = new(@"targetsize-(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex ScaleRx = new(@"scale-(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static Thread StartStaThread()
    {
        var t = new Thread(() =>
        {
            foreach (var work in StaQueue.GetConsumingEnumerable())
            {
                try { work(); } catch { }
            }
        })
        {
            IsBackground = true,
            Name = "Merno.ShellIconSTA"
        };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return t;
    }

    static T RunOnSta<T>(Func<T> func)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return func();
        T result = default!;
        Exception? error = null;
        using var done = new ManualResetEventSlim(false);
        StaQueue.Add(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        });
        done.Wait();
        if (error != null) throw error;
        return result;
    }

    public static void ClearCache()
    {
        lock (Cache) Cache.Clear();
        InFlight.Clear();
    }

    public static bool TryGetCached(string? spec, out ImageSource? img)
    {
        img = null;
        if (string.IsNullOrWhiteSpace(spec)) return true;
        string key = spec.Trim();
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var entry))
            {
                if (entry.Img != null || Environment.TickCount64 - entry.Tick < NegativeTtlMs)
                {
                    img = entry.Img;
                    return true;
                }
                Cache.Remove(key);
            }
        }
        return false;
    }

    public static async Task<ImageSource?> GetAsync(string spec)
    {
        if (TryGetCached(spec, out var cached)) return cached;
        await AsyncGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (TryGetCached(spec, out cached)) return cached;
            return await Task.Run(() => Get(spec)).ConfigureAwait(false);
        }
        finally { AsyncGate.Release(); }
    }

    static string? ResolveBareSystemFile(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains('/') || name.Contains('%') || Path.IsPathRooted(name))
            return null;
        foreach (var folder in new[] { Environment.SpecialFolder.System, Environment.SpecialFolder.Windows })
        {
            var dir = Environment.GetFolderPath(folder);
            if (string.IsNullOrEmpty(dir)) continue;
            var cand = Path.Combine(dir, name);
            if (File.Exists(cand) && SafeFs.IsLocalNoLinks(cand)) return cand;
        }
        return null;
    }

    /// <summary>Путь вида «C:\a.exe,0», «"C:\a.exe" /S» или «"C:\a.exe"» → файл и номер значка.</summary>
    internal static (string? File, int Index) Parse(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return (null, 0);
        spec = spec.Trim();
        if (spec.StartsWith('@')) spec = spec[1..].TrimStart();

        int idx = 0;
        if (spec.StartsWith('"'))
        {
            int close = spec.IndexOf('"', 1);
            if (close > 1)
            {
                string quoted = spec[1..close].Trim();
                string rest = spec[(close + 1)..].Trim();
                if (rest.StartsWith(',') && int.TryParse(rest[1..].Trim(), out var idxOut))
                {
                    idx = idxOut;
                }
                else
                {
                    int qComma = quoted.LastIndexOf(',');
                    if (qComma > 0 && int.TryParse(quoted[(qComma + 1)..].Trim(), out var idxIn))
                    {
                        idx = idxIn;
                        quoted = quoted[..qComma].Trim();
                    }
                }
                spec = quoted;
            }
        }
        else
        {
            int comma = spec.LastIndexOf(',');
            if (comma > 0 && int.TryParse(spec[(comma + 1)..].Trim(), out var i))
            {
                idx = i;
                spec = spec[..comma].Trim();
            }
        }

        var direct = TrustedPaths.FromUser(spec);
        if (direct != null && File.Exists(direct)) return (direct, idx);

        var bare = ResolveBareSystemFile(spec);
        if (bare != null) return (bare, idx);

        var m = ExeCmdRx.Match(spec);
        if (m.Success)
        {
            var candidate = m.Groups[1].Value.Trim().Trim('"');
            var fromCmd = TrustedPaths.FromUser(candidate) ?? ResolveBareSystemFile(candidate);
            if (fromCmd != null && File.Exists(fromCmd)) return (fromCmd, idx);
        }

        return (direct, idx);
    }

    public static ImageSource? Get(string spec)
    {
        if (TryGetCached(spec, out var cached)) return cached;
        string key = spec.Trim();
        var lazy = InFlight.GetOrAdd(key, static k => new Lazy<ImageSource?>(() => LoadCore(k), LazyThreadSafetyMode.ExecutionAndPublication));
        try { return lazy.Value; }
        finally { InFlight.TryRemove(new KeyValuePair<string, Lazy<ImageSource?>>(key, lazy)); }
    }

    static ImageSource? LoadCore(string key)
    {
        if (TryGetCached(key, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            if (ShellAppRx.IsMatch(key))
            {
                img = ExtractShellAppBitmap(key, 64);
                img?.Freeze();
                lock (Cache) Cache[key] = new CacheEntry(img, Environment.TickCount64);
                return img;
            }
            var (file, idx) = Parse(key);
            if (file != null && File.Exists(file) && SafeFs.IsLocalNoLinks(file))   // путь из реестра: по сети и ссылкам не ходим
            {
                if (Environment.IsPrivilegedProcess && !Helper.IsSystemPath(file) && !AppSettings.ReadOnly && Helper.IsInstalledBuild)
                {
                    // файл из HKCU/папки пользователя: администратор в установленной сборке не декодирует его, только копирует пиксели
                    var bytes = Helper.IconBytes(file, idx);
                    if (bytes != null)
                    {
                        int px = (int)Math.Sqrt(bytes.Length / 4);
                        if (px > 0 && px * px * 4 == bytes.Length)
                        {
                            img = BitmapSource.Create(px, px, 96, 96, PixelFormats.Bgra32, null, bytes, px * 4);
                            img.Freeze();
                        }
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
        lock (Cache) Cache[key] = new CacheEntry(img, Environment.TickCount64);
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
                var hImg = RunOnSta(() =>
                {
                    var info = new SHFILEINFO();
                    if (SHGetFileInfo(file, 0, ref info, (uint)Marshal.SizeOf(info), SHGFI_SYSICONINDEX) != IntPtr.Zero)
                    {
                        Guid iid = IID_IImageList;
                        if (SHGetImageList(SHIL_EXTRALARGE, ref iid, out var list) == 0 && list != null)
                        {
                            try
                            {
                                if (list.GetIcon(info.iIcon, ILD_TRANSPARENT, out var hOut) == 0 && hOut != IntPtr.Zero)
                                    return hOut;
                            }
                            finally { Marshal.ReleaseComObject(list); }
                        }
                    }
                    return IntPtr.Zero;
                });
                if (hImg != IntPtr.Zero) return hImg;
            }
            catch { }
        }

        // 3. Fallback на классический 32x32
        var large = new IntPtr[1];
        if (ExtractIconEx(file, idx, large, null, 1) > 0 && large[0] != IntPtr.Zero) return large[0];
        return RunOnSta(() =>
        {
            var shfi = new SHFILEINFO();
            SHGetFileInfo(file, 0, ref shfi, (uint)Marshal.SizeOf(shfi), SHGFI_ICON | SHGFI_LARGEICON);
            return shfi.hIcon;
        });
    }

    static BitmapSource? ExtractShellAppBitmap(string shellUri, int targetSize)
    {
        try
        {
            return RunOnSta(() =>
            {
                IShellItemImageFactory? factory = null;
                try
                {
                    SHCreateItemFromParsingName(shellUri, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out factory);
                    if (factory == null) return null;
                    const int SIIGBF_BIGGERSIZEOK = 0x1;
                    const int SIIGBF_ICONONLY = 0x4;
                    IntPtr hbm = IntPtr.Zero;
                    if ((factory.GetImage(new SIZE(targetSize, targetSize), SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY, out hbm) == 0 && hbm != IntPtr.Zero) ||
                        (factory.GetImage(new SIZE(targetSize, targetSize), SIIGBF_BIGGERSIZEOK, out hbm) == 0 && hbm != IntPtr.Zero))
                    {
                        try { return HBitmapToBgra32(hbm); }
                        finally { DeleteObject(hbm); }
                    }
                }
                finally
                {
                    if (factory != null) Marshal.ReleaseComObject(factory);
                }
                return null;
            });
        }
        catch { return null; }
    }

    static BitmapSource? HBitmapToBgra32(IntPtr hbm)
    {
        if (GetObjectBitmap(hbm, Marshal.SizeOf<BITMAP>(), out var bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0)
            return null;
        if (bm.bmBitsPixel == 32)
        {
            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = bm.bmWidth,
                biHeight = -bm.bmHeight,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };
            var pixels = new byte[bm.bmWidth * bm.bmHeight * 4];
            IntPtr hdc = CreateCompatibleDC(IntPtr.Zero);
            if (hdc != IntPtr.Zero)
            {
                try
                {
                    if (GetDIBits(hdc, hbm, 0, (uint)bm.bmHeight, pixels, ref bmi, 0) > 0)
                    {
                        bool hasAlpha = false;
                        for (int i = 3; i < pixels.Length; i += 4)
                        {
                            if (pixels[i] != 0) { hasAlpha = true; break; }
                        }
                        if (hasAlpha)
                            return BitmapSource.Create(bm.bmWidth, bm.bmHeight, 96, 96, PixelFormats.Bgra32, null, pixels, bm.bmWidth * 4);
                    }
                }
                finally { DeleteDC(hdc); }
            }
        }
        return Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
    }

    /// <summary>Есть ли в exe/dll свои значки (у служебных помощников их часто нет — Windows рисует пустой «файл»).</summary>
    public static bool HasOwnIcon(string file)
    {
        if (!SafeFs.IsLocalNoLinks(file)) return false;
        if (Environment.IsPrivilegedProcess && !Helper.IsSystemPath(file) && !AppSettings.ReadOnly && Helper.IsInstalledBuild)
            return true;   // значок попробует helper, но в администраторе файл не разбираем
        try { uint n = ExtractIconEx(file, -1, null, null, 0); return n > 0 && n != uint.MaxValue; } catch { return false; }
    }

    /// <summary>Логотип приложения Windows из папки пакета (Assets\StoreLogo.scale-100.png и т.п.).</summary>
    public static string? AppxLogo(string installDir, string logoRel)
    {
        try
        {
            if (string.IsNullOrEmpty(installDir) || string.IsNullOrEmpty(logoRel) || !SafeFs.IsLocalNoLinks(installDir)) return null;
            string rel = logoRel.Trim().TrimStart('\\', '/');
            if (string.IsNullOrEmpty(rel)) return null;
            string root = Path.GetFullPath(installDir).TrimEnd('\\');
            string full = Path.GetFullPath(Path.Combine(root, rel));
            // логотип не может выходить за папку пакета
            if (!full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            var dir = Path.GetDirectoryName(full); var name = Path.GetFileNameWithoutExtension(full); var ext = Path.GetExtension(full);
            if (dir == null || !Directory.Exists(dir)) return null;
            if (File.Exists(full) && SafeFs.IsLocalNoLinks(full)) return full;
            try
            {
                var searchDirs = new List<string> { dir };
                foreach (var sub in new DirectoryInfo(dir).EnumerateDirectories())
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) == 0 || SafeFs.IsLocalNoLinks(sub.FullName))
                        searchDirs.Add(sub.FullName);
                }
                var candidates = new List<string>();
                foreach (var sd in searchDirs)
                {
                    var exact = Path.Combine(sd, name + ext);
                    if (File.Exists(exact)) candidates.Add(exact);
                    candidates.AddRange(Directory.GetFiles(sd, name + ".*" + ext));
                    candidates.AddRange(Directory.GetFiles(sd, name + "_*" + ext));
                }
                return candidates
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(LogoRank)
                    .ThenBy(f => f.Contains("altform-unplated", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .FirstOrDefault(SafeFs.IsLocalNoLinks);
            }
            catch
            {
                // В защищённой папке WindowsApps листинг часто запрещён без прав админа, но чтение по точному имени работает
                foreach (var s in new[] { ".targetsize-48_altform-unplated", ".targetsize-48", ".targetsize-64_altform-unplated", ".targetsize-64", ".scale-200", ".scale-150", ".scale-100" })
                {
                    var cand = Path.Combine(dir, name + s + ext);
                    if (File.Exists(cand) && SafeFs.IsLocalNoLinks(cand)) return cand;
                }
                foreach (var subName in new[] { "scale-200", "targetsize-48", "scale-150", "scale-100" })
                {
                    var cand = Path.Combine(dir, subName, name + ext);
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
