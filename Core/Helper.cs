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
    const int Size = 64, Stride = Size * 4, Bytes = Size * Size * 4;
    private const int TransientFailureThreshold = 3;
    private static readonly long CooldownTicks = TimeSpan.FromSeconds(30).Ticks;
    static readonly SemaphoreSlim IconGate = new(3, 3);
    static volatile bool _untrustedBuild;
    static int _consecutiveFailures;
    static long _cooldownUntilTicks;
    static string? _exe;

    internal static bool IsInCooldown(long cooldownUntilTicks, long nowTicks) => nowTicks < cooldownUntilTicks;

    internal static bool RecordTransientFailure(ref int consecutiveFailures, ref long cooldownUntilTicks, long nowTicks,
        int threshold = TransientFailureThreshold, long cooldownTicks = 0)
    {
        if (cooldownTicks <= 0) cooldownTicks = CooldownTicks;
        int count = Interlocked.Increment(ref consecutiveFailures);
        if (count >= threshold)
        {
            Volatile.Write(ref cooldownUntilTicks, nowTicks + cooldownTicks);
            Interlocked.Exchange(ref consecutiveFailures, 0);
            return true;
        }
        return false;
    }

    internal static void RecordSuccess(ref int consecutiveFailures, ref long cooldownUntilTicks)
    {
        Interlocked.Exchange(ref consecutiveFailures, 0);
        Volatile.Write(ref cooldownUntilTicks, 0);
    }

    /// <summary>true — текущий процесс запущен из защищённой папки установки, где разрешён запуск --helper.</summary>
    internal static bool IsInstalledBuild
    {
        get
        {
            string? exe = _exe ??= Environment.ProcessPath;
            return !string.IsNullOrEmpty(exe) && ProtectedCode.IsTrustedInstalledFile(exe);
        }
    }

    /// <summary>Путь из защищённой системной папки — проверяет реальный ACL и отсутствие reparse point, а не только префикс.</summary>
    internal static bool IsSystemPath(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            if (!SafeFs.IsLocal(full)) return false;
            foreach (var folder in new[]
            {
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.Windows
            })
            {
                string root = Environment.GetFolderPath(folder).TrimEnd('\\');
                if (root.Length == 0 || !full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(full)) return SafeFs.IsLocalNoLinks(full) && ProtectedCode.IsTrustedFile(full, root);
                if (Directory.Exists(full)) return SafeFs.IsLocalNoLinks(full) && ProtectedCode.IsTrustedDirectory(full, root);
                // Non-existent path: walk up to the deepest existing ancestor inside root and verify its ACL & no reparse points.
                string? cur = Path.GetDirectoryName(full);
                while (!string.IsNullOrEmpty(cur) &&
                       (string.Equals(cur.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase) ||
                        cur.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)))
                {
                    if (Directory.Exists(cur)) return SafeFs.IsLocalNoLinks(cur) && ProtectedCode.IsTrustedDirectory(cur, root);
                    cur = Path.GetDirectoryName(cur);
                }
                return false;
            }
            if (File.Exists(full) && ProtectedCode.IsTrustedInstalledFile(full)) return true;
        }
        catch { }
        return false;
    }

    /// <summary>Значок 64×64 BGRA или null. Вызывается только из административного процесса.</summary>
    internal static byte[]? IconBytes(string file, int index)
    {
        IconGate.Wait();
        try
        {
            var r = Exchange(1, file, index);
            return r.Ok ? r.Icon : null;
        }
        finally { IconGate.Release(); }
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
        try
        {
            ProcessEnvironment.Initialize();
            Client(list[i + 1]);
        }
        catch { }
        return true;
    }

    static (bool Ok, byte[]? Icon, string? Text) Exchange(byte kind, string path, int index)
    {
        if (_untrustedBuild || string.IsNullOrWhiteSpace(path)) return default;
        if (IsInCooldown(Volatile.Read(ref _cooldownUntilTicks), DateTime.UtcNow.Ticks)) return default;
        string? exe = _exe ??= Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe) || !ProtectedCode.IsTrustedInstalledFile(exe))
        {
            _untrustedBuild = true;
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
            if (launch != null && first == launch && !launch.GetAwaiter().GetResult())
            {
                RecordTransientFailure(ref _consecutiveFailures, ref _cooldownUntilTicks, DateTime.UtcNow.Ticks);
                return default;
            }
            wait.GetAwaiter().GetResult();
            using var w = new BinaryWriter(server, Encoding.UTF8, true);
            using var r = new BinaryReader(server, Encoding.UTF8, true);
            w.Write(kind); w.Write(index); w.Write(path); w.Flush();
            RecordSuccess(ref _consecutiveFailures, ref _cooldownUntilTicks);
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
        catch (OperationCanceledException)
        {
            RecordTransientFailure(ref _consecutiveFailures, ref _cooldownUntilTicks, DateTime.UtcNow.Ticks);
            return default;
        }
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
            var src = FileIcons.ExtractBitmap(file, index, Size);
            if (src == null || src.PixelWidth <= 0 || src.PixelHeight <= 0) return null;
            if (src.PixelWidth == Size && src.PixelHeight == Size)
            {
                var exactBgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                var exactBytes = new byte[Bytes];
                exactBgra.CopyPixels(exactBytes, Stride, 0);
                return exactBytes;
            }

            double scale = Math.Min(Size / (double)src.PixelWidth, Size / (double)src.PixelHeight);
            int w = Math.Clamp((int)Math.Round(src.PixelWidth * scale), 1, Size);
            int h = Math.Clamp((int)Math.Round(src.PixelHeight * scale), 1, Size);
            var resized = new TransformedBitmap(src, new ScaleTransform(w / (double)src.PixelWidth, h / (double)src.PixelHeight));
            var bgra = new FormatConvertedBitmap(resized, PixelFormats.Bgra32, null, 0);
            int srcStride = w * 4;
            var srcBytes = new byte[srcStride * h];
            bgra.CopyPixels(srcBytes, srcStride, 0);

            var bytes = new byte[Bytes];
            int ox = (Size - w) / 2;
            int oy = (Size - h) / 2;
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(srcBytes, y * srcStride, bytes, ((oy + y) * Size + ox) * 4, srcStride);
            return bytes;
        }
        catch { return null; }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string src, StringBuilder buf, int size, IntPtr reserved);
}
