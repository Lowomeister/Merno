// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Merno.Core;

/// <summary>Пути очистки не берутся из TEMP, APPDATA или перенаправлений папок в HKCU.</summary>
internal static class CleanupPaths
{
    private static readonly Lazy<string> ProfilePath = new(ReadProfile);
    internal static string Profile => ProfilePath.Value;

    [DllImport("userenv.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserProfileDirectory(IntPtr token, StringBuilder? path, ref uint size);

    private static string ReadProfile()
    {
        using var identity = WindowsIdentity.GetCurrent();
        uint size = 0;
        GetUserProfileDirectory(identity.Token, null, ref size);
        if (size == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var path = new StringBuilder(checked((int)size));
        if (!GetUserProfileDirectory(identity.Token, path, ref size))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return Normalize(path.ToString()) ?? throw new IOException("Не удалось определить папку профиля для очистки.");
    }

    internal static string Expand(string template, string profile, string windows, string programData)
    {
        // Только известные подстановки. ExpandEnvironmentVariables здесь запрещён.
        var result = template
            .Replace("%LOCALAPPDATA%", Path.Combine(profile, "AppData", "Local"), StringComparison.OrdinalIgnoreCase)
            .Replace("%APPDATA%", Path.Combine(profile, "AppData", "Roaming"), StringComparison.OrdinalIgnoreCase)
            .Replace("%TEMP%", Path.Combine(profile, "AppData", "Local", "Temp"), StringComparison.OrdinalIgnoreCase)
            .Replace("%SystemRoot%", windows, StringComparison.OrdinalIgnoreCase)
            .Replace("%ProgramData%", programData, StringComparison.OrdinalIgnoreCase);
        if (result.Contains('%')) throw new ArgumentException("Неизвестная переменная в пути очистки.", nameof(template));
        return result;
    }

    /// <summary>Returns exact catalog root paths for supported browser caches across stable and preview channels.</summary>
    internal static string[] BrowserCachePaths(string profile, string windows, string programData)
    {
        string E(string template) => Expand(template, profile, windows, programData);
        return new[]
        {
            // Google Chrome (Stable, Beta, Dev, Canary/SxS)
            E(@"%LOCALAPPDATA%\Google\Chrome\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Google\Chrome\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Google\Chrome\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\Google\Chrome\User Data\Default\GrShaderCache"),
            E(@"%LOCALAPPDATA%\Google\Chrome Beta\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Google\Chrome Beta\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Google\Chrome Beta\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\Google\Chrome Beta\User Data\Default\GrShaderCache"),
            E(@"%LOCALAPPDATA%\Google\Chrome Dev\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Google\Chrome Dev\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Google\Chrome Dev\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\Google\Chrome Dev\User Data\Default\GrShaderCache"),
            E(@"%LOCALAPPDATA%\Google\Chrome SxS\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Google\Chrome SxS\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Google\Chrome SxS\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\Google\Chrome SxS\User Data\Default\GrShaderCache"),
            // Microsoft Edge (Stable, Beta, Dev, Canary/SxS)
            E(@"%LOCALAPPDATA%\Microsoft\Edge\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\Microsoft\EdgeUpdate\Download"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge Beta\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge Beta\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge Beta\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge Dev\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge Dev\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge Dev\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge SxS\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge SxS\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Microsoft\Edge SxS\User Data\Default\GPUCache"),
            // Brave (Stable, Beta, Nightly)
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser-Beta\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser-Beta\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser-Beta\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser-Nightly\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser-Nightly\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\BraveSoftware\Brave-Browser-Nightly\User Data\Default\GPUCache"),
            // Opera (Stable, GX, Beta/Next, Developer)
            E(@"%LOCALAPPDATA%\Opera Software\Opera Stable\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Opera Software\Opera GX Stable\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Opera Software\Opera Next\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Opera Software\Opera Developer\Cache\Cache_Data"),
            // Vivaldi (Stable, Snapshot)
            E(@"%LOCALAPPDATA%\Vivaldi\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Vivaldi\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Vivaldi\User Data\Default\GPUCache"),
            E(@"%LOCALAPPDATA%\Vivaldi Snapshot\User Data\Default\Cache\Cache_Data"),
            E(@"%LOCALAPPDATA%\Vivaldi Snapshot\User Data\Default\Code Cache"),
            E(@"%LOCALAPPDATA%\Vivaldi Snapshot\User Data\Default\GPUCache")
        };
    }

    internal static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Replace('/', '\\');
        // Никаких UNC, устройств, относительных путей и alternate data streams.
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' || path[3..].Contains(':')) return null;
        if (path.Split('\\').Skip(1).Any(p => p.Length > 0 && p is not "." and not ".." && (p.EndsWith('.') || p.EndsWith(' ')))) return null;
        try
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            return full.Length > 3 ? full : null;
        }
        catch { return null; }
    }

    internal static bool Allowed(string path, IEnumerable<string> allowedRoots)
    {
        string? full = Normalize(path);
        return full != null && allowedRoots.Any(p => string.Equals(full, Normalize(p), StringComparison.OrdinalIgnoreCase));
    }

    internal static string? ApprovedRoot(string path, IEnumerable<string> allowedRoots)
    {
        if (!Allowed(path, allowedRoots)) return null;
        string? final = SafeFs.RootFinal(path);
        // RootFinal отвергает ссылку в корне. Сравнение с лексическим путём отвергает и junction в родителе.
        string? physical = final?.StartsWith(@"\\?\", StringComparison.Ordinal) == true ? final[4..] : final;
        return string.Equals(Normalize(path), Normalize(physical), StringComparison.OrdinalIgnoreCase) && final != null ? final : null;
    }
}
