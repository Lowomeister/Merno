// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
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
    private const int IdleTimeoutMs = 30_000;
    private const int ClientIdleTimeoutMs = 60_000;
    private const int MaxFrameBytes = 1024 * 1024;
    private static readonly long CooldownTicks = TimeSpan.FromSeconds(30).Ticks;
    private static readonly SemaphoreSlim SessionGate = new(1, 1);
    private static readonly Timer IdleTimer = new(_ => CloseIdleSession(), null, Timeout.Infinite, Timeout.Infinite);
    private static NamedPipeServerStream? _session;
    private static long _lastUsedTick;
    static volatile bool _untrustedBuild;
    static int _consecutiveFailures;
    static long _cooldownUntilTicks;
    static string? _exe;

    static Helper()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            IdleTimer.Change(Timeout.Infinite, Timeout.Infinite);
            if (SessionGate.Wait(200))
            {
                try { CloseSessionCore(); }
                finally { SessionGate.Release(); }
            }
            else
            {
                CloseSessionCore();
            }
        };
    }

    private static void CloseSessionCore()
    {
        var s = Interlocked.Exchange(ref _session, null);
        if (s != null)
        {
            try { s.Dispose(); } catch { }
        }
    }

    private static void CloseIdleSession()
    {
        if (!SessionGate.Wait(0)) return;
        try
        {
            if (_session != null && Environment.TickCount64 - Volatile.Read(ref _lastUsedTick) >= IdleTimeoutMs - 1000)
                CloseSessionCore();
        }
        finally { SessionGate.Release(); }
    }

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
        try
        {
            ProcessEnvironment.Initialize();
            Client(list[i + 1]);
        }
        catch { }
        return true;
    }

    /// <summary>
    /// Права на именованный канал helper-процесса. Канал создаёт повышенный Merno: без явного дескриптора
    /// безопасности Windows даёт каналу высокую метку целостности, и обычный helper (средняя целостность,
    /// запуск из Проводника) не может подключиться. С явным PipeSecurity канал получает среднюю метку;
    /// доступ разрешён текущему пользователю и его обычному токену из Проводника. Имя канала — случайный GUID.
    /// </summary>
    internal static PipeSecurity CreateHelperPipeSecurity()
    {
        var security = new PipeSecurity();
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User != null)
            security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return security;
    }

    private static bool ReadExact(Stream stream, byte[] buffer, int count, CancellationToken ct)
    {
        int offset = 0;
        while (offset < count)
        {
            int n = stream.ReadAsync(buffer, offset, count - offset, ct).GetAwaiter().GetResult();
            if (n == 0) return false;
            offset += n;
        }
        return true;
    }

    private static byte[]? ReadFrame(Stream stream, CancellationToken ct)
    {
        var lenBuf = new byte[4];
        if (!ReadExact(stream, lenBuf, 4, ct)) return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (len <= 0 || len > MaxFrameBytes) return null;
        var payload = new byte[len];
        return ReadExact(stream, payload, len, ct) ? payload : null;
    }

    private static void WriteFrame(Stream stream, byte[] payload, CancellationToken ct)
    {
        var packet = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(packet, payload.Length);
        Buffer.BlockCopy(payload, 0, packet, 4, payload.Length);
        stream.WriteAsync(packet, 0, packet.Length, ct).GetAwaiter().GetResult();
        stream.FlushAsync(ct).GetAwaiter().GetResult();
    }

    private static bool EnsureSessionLocked(string exe)
    {
        if (_session != null && _session.IsConnected) return true;
        CloseSessionCore();
        if (IsInCooldown(Volatile.Read(ref _cooldownUntilTicks), DateTime.UtcNow.Ticks)) return false;

        string pipe = "Merno.Helper." + Guid.NewGuid().ToString("N");
        var server = NamedPipeServerStreamAcl.Create(
            pipe,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            65536,
            65536,
            CreateHelperPipeSecurity());
        try
        {
            using var connectCts = new CancellationTokenSource(10_000);
            var wait = server.WaitForConnectionAsync(connectCts.Token);
            var launch = Task.Run(() => Unelevated.RunAndWait(exe, $"{Arg} {pipe}", 0, out _));
            var first = Task.WhenAny(wait, launch).GetAwaiter().GetResult();
            if (first == launch && !launch.GetAwaiter().GetResult())
            {
                connectCts.Cancel();
                try { wait.GetAwaiter().GetResult(); } catch { }
                RecordTransientFailure(ref _consecutiveFailures, ref _cooldownUntilTicks, DateTime.UtcNow.Ticks);
                server.Dispose();
                return false;
            }
            wait.GetAwaiter().GetResult();
            _session = server;
            return true;
        }
        catch (OperationCanceledException)
        {
            server.Dispose();
            RecordTransientFailure(ref _consecutiveFailures, ref _cooldownUntilTicks, DateTime.UtcNow.Ticks);
            return false;
        }
        catch
        {
            server.Dispose();
            return false;
        }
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

        byte[] req;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(kind);
            w.Write(index);
            w.Write(path);
            w.Flush();
            req = ms.ToArray();
        }

        SessionGate.Wait();
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool reused = _session != null && _session.IsConnected;
                if (!EnsureSessionLocked(exe)) return default;
                try
                {
                    using var ioCts = new CancellationTokenSource(10_000);
                    WriteFrame(_session!, req, ioCts.Token);
                    byte[]? resp = ReadFrame(_session!, ioCts.Token);
                    if (resp == null)
                    {
                        CloseSessionCore();
                        if (reused && attempt == 0) continue;
                        return default;
                    }

                    RecordSuccess(ref _consecutiveFailures, ref _cooldownUntilTicks);
                    using var ms = new MemoryStream(resp);
                    using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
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
                    CloseSessionCore();
                    RecordTransientFailure(ref _consecutiveFailures, ref _cooldownUntilTicks, DateTime.UtcNow.Ticks);
                    return default;
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    CloseSessionCore();
                    if (reused && attempt == 0) continue;
                    return default;
                }
                catch
                {
                    CloseSessionCore();
                    return default;
                }
            }
            return default;
        }
        finally
        {
            Volatile.Write(ref _lastUsedTick, Environment.TickCount64);
            if (_session != null) IdleTimer.Change(IdleTimeoutMs, Timeout.Infinite);
            SessionGate.Release();
        }
    }

    static void Client(string pipe)
    {
        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        client.Connect(5000);
        while (true)
        {
            using var idleCts = new CancellationTokenSource(ClientIdleTimeoutMs);
            byte[]? req = ReadFrame(client, idleCts.Token);
            if (req == null) break;

            byte kind;
            int index;
            string path;
            using (var ms = new MemoryStream(req))
            using (var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true))
            {
                kind = r.ReadByte();
                index = r.ReadInt32();
                path = r.ReadString();
            }

            byte[] resp;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                if (path.Length > 4096 || (kind != 3 && (!SafeFs.IsLocal(path) || !SafeFs.IsLocalNoLinks(path))))
                {
                    w.Write((byte)0);
                }
                else if (kind == 1)
                {
                    var bytes = RenderIcon(path, index);
                    if (bytes == null) w.Write((byte)0);
                    else { w.Write((byte)1); w.Write(bytes.Length); w.Write(bytes); }
                }
                else if (kind == 3)
                {
                    var text = Indirect(path);
                    if (text == null) w.Write((byte)0);
                    else { w.Write((byte)1); w.Write(text); }
                }
                else
                {
                    var text = Describe(path);
                    if (text == null) w.Write((byte)0);
                    else { w.Write((byte)1); w.Write(text); }
                }
                w.Flush();
                resp = ms.ToArray();
            }

            using var writeCts = new CancellationTokenSource(10_000);
            WriteFrame(client, resp, writeCts.Token);
        }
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
