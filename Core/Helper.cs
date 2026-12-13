// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Merno.Core;

/// <summary>
/// «Шаг 0» для разбора чужих файлов: установленный Merno.exe запускается без прав администратора
/// как helper (<c>--helper &lt;pipe&gt;</c>). Администратор передаёт только путь, а получает
/// готовые 48×48 BGRA или короткую строку описания. Так значки/описания из HKCU не разбирает
/// повышенный процесс.
/// </summary>
internal static class Helper
{
    const string Arg = "--helper";
    const int Size = 48, Stride = Size * 4, Bytes = Size * Size * 4;
    static volatile bool _unavailable;
    static string? _exe;

    /// <summary>Путь из защищённой системной папки — его можно разбирать и администратору.</summary>
    internal static bool IsSystemPath(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            foreach (var folder in new[]
            {
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.Windows
            })
            {
                string root = Environment.GetFolderPath(folder).TrimEnd('\\');
                if (root.Length > 0 && full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>Значок 48×48 BGRA или null. Вызывается только из административного процесса.</summary>
    internal static byte[]? IconBytes(string file, int index)
    {
        var r = Exchange(1, file, index);
        return r.Ok ? r.Icon : null;
    }

    /// <summary>Короткое описание файла или null. Вызывается только из административного процесса.</summary>
    internal static string? Text(string file)
    {
        var r = Exchange(2, file, 0);
        return r.Ok ? r.Text : null;
    }

    /// <summary>Разобрать строку ресурса @… в helper без прав.</summary>
    internal static string? IndirectString(string value)
    {
        var r = Exchange(3, value, 0);
        return r.Ok ? r.Text : null;
    }

    /// <summary>true — это helper-режим; администратор и WPF в нём не запускаются.</summary>
    internal static bool TryRun(string[]? args)
    {
        var list = args ?? Array.Empty<string>();
        int i = Array.FindIndex(list, a => a.Equals(Arg, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= list.Length) return false;
        try { Client(list[i + 1]); } catch { }
        return true;
    }

    static (bool Ok, byte[]? Icon, string? Text) Exchange(byte kind, string path, int index)
    {
        if (_unavailable || string.IsNullOrWhiteSpace(path)) return default;
        string? exe = _exe ??= Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !ProtectedCode.IsTrustedFile(exe, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)))
        {
            _unavailable = true;
            return default;
        }
        string pipe = "Merno.Helper." + Guid.NewGuid().ToString("N");
        Task<bool>? launch = null;
        try
        {
            using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            launch = Task.Run(() => Unelevated.RunAndWait(exe, $"--helper {pipe}", 20_000, out _));
            using var cts = new CancellationTokenSource(10_000);
            var wait = server.WaitForConnectionAsync(cts.Token);
            var first = Task.WhenAny(wait, launch).GetAwaiter().GetResult();
            if (launch != null && first == launch && !launch.GetAwaiter().GetResult()) { _unavailable = true; return default; }
            wait.GetAwaiter().GetResult();
            using var w = new BinaryWriter(server, Encoding.UTF8, true);
            using var r = new BinaryReader(server, Encoding.UTF8, true);
            w.Write(kind); w.Write(index); w.Write(path); w.Flush();
            if (r.ReadByte() == 0) return default;
            if (kind == 1)
            {
                int n = r.ReadInt32();
                if (n != Bytes) return default;
                var bytes = r.ReadBytes(n);
                return bytes.Length == n ? (true, bytes, null) : default;
            }
            return (true, null, r.ReadString());
        }
        catch (OperationCanceledException) { _unavailable = true; return default; }
        catch { return default; }
        finally
        {
            try { launch?.Wait(2000); } catch { }
        }
    }

    static void Client(string pipe)
    {
        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
        client.Connect(5000);
        using var r = new BinaryReader(client, Encoding.UTF8, true);
        using var w = new BinaryWriter(client, Encoding.UTF8, true);
        byte kind = r.ReadByte(); int index = r.ReadInt32(); string path = r.ReadString();
        if (path.Length > 4096 || (kind != 3 && (!SafeFs.IsLocal(path) || !SafeFs.IsLocalNoLinks(path)))) { w.Write((byte)0); w.Flush(); return; }
        if (kind == 1)
        {
            var bytes = RenderIcon(path, index);
            if (bytes == null) { w.Write((byte)0); }
            else { w.Write((byte)1); w.Write(bytes.Length); w.Write(bytes); }
        }
        else if (kind == 3)
        {
            var text = Indirect(path);
            if (text == null) { w.Write((byte)0); }
            else { w.Write((byte)1); w.Write(text); }
        }
        else
        {
            var text = Describe(path);
            if (text == null) { w.Write((byte)0); }
            else { w.Write((byte)1); w.Write(text); }
        }
        w.Flush();
    }

    static string? Describe(string file)
    {
        try
        {
            var d = FileVersionInfo.GetVersionInfo(file);
            string t = (d.FileDescription ?? "").Trim();
            if (t.Length < 3) t = (d.ProductName ?? "").Trim();
            t = Startup.CleanDescription(t);
            return t.Length >= 3 ? t : null;
        }
        catch { return null; }
    }

    static string? Indirect(string value)
    {
        try
        {
            var sb = new StringBuilder(512);
            return SHLoadIndirectString(value, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
        }
        catch { return null; }
    }

    static byte[]? RenderIcon(string file, int index)
    {
        try
        {
            BitmapSource? src = null;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".ico")
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(file);
                bmp.DecodePixelWidth = Size;
                bmp.EndInit();
                bmp.Freeze();
                src = bmp;
            }
            else
            {
                IntPtr hIcon = ExtractHIcon(file, index);
                if (hIcon == IntPtr.Zero) return null;
                try
                {
                    src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(Size, Size));
                    src.Freeze();
                }
                finally { DestroyIcon(hIcon); }
            }
            if (src == null || src.PixelWidth <= 0 || src.PixelHeight <= 0) return null;
            BitmapSource resized = src.PixelWidth == Size && src.PixelHeight == Size
                ? src
                : new TransformedBitmap(src, new ScaleTransform(Size / (double)src.PixelWidth, Size / (double)src.PixelHeight));
            var bgra = new FormatConvertedBitmap(resized, PixelFormats.Bgra32, null, 0);
            var bytes = new byte[Bytes];
            bgra.CopyPixels(bytes, Stride, 0);
            return bytes;
        }
        catch { return null; }
    }

    static IntPtr ExtractHIcon(string file, int index)
    {
        var large = new IntPtr[1];
        if (ExtractIconEx(file, index, large, null, 1) > 0 && large[0] != IntPtr.Zero) return large[0];
        var shfi = new ShFileInfo();
        const uint ShgfiIcon = 0x000000100;
        if (SHGetFileInfoW(file, 0, ref shfi, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon) != IntPtr.Zero)
            return shfi.hIcon;
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[]? small, uint count);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref ShFileInfo info, uint size, uint flags);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string src, StringBuilder buf, int size, IntPtr reserved);
    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);
}
