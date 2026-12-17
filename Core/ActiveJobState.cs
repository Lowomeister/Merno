// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Merno.Core;

public sealed class ActiveJobInfo
{
    public string JobId { get; set; } = "";
    public int HelperPid { get; set; }
    public string Title { get; set; } = "";
    public string CurrentStep { get; set; } = "";
    public int Done { get; set; }
    public int Total { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Cross-process state of an active elevated Merno job stored atomically in %LOCALAPPDATA%\Merno\active-job.json.
/// </summary>
public static class ActiveJobState
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Merno",
        "active-job.json");

    public static void Write(ActiveJobInfo info, string? path = null)
    {
        if (info == null) return;
        string target = path ?? DefaultPath;
        try
        {
            string? dir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(info);
            AtomicFile.Write(target, json);
        }
        catch { /* non-fatal status tracking */ }
    }

    public static void Clear(string? jobId = null, string? path = null)
    {
        string target = path ?? DefaultPath;
        try
        {
            if (!File.Exists(target)) return;
            if (!string.IsNullOrEmpty(jobId))
            {
                try
                {
                    var existing = JsonSerializer.Deserialize<ActiveJobInfo>(File.ReadAllText(target));
                    if (existing != null && !string.IsNullOrEmpty(existing.JobId) &&
                        !string.Equals(existing.JobId, jobId, StringComparison.Ordinal))
                        return;
                }
                catch { /* corrupt file can be removed */ }
            }
            File.Delete(target);
        }
        catch { /* ignore cleanup race */ }
    }

    /// <summary>
    /// Reads the active job state if the file exists and HelperPid refers to a running Merno process.
    /// Returns null and cleans up stale state if the process is no longer alive.
    /// </summary>
    public static ActiveJobInfo? TryReadAlive(string? path = null, Func<int, bool>? isProcessAlive = null)
    {
        string target = path ?? DefaultPath;
        try
        {
            if (!File.Exists(target)) return null;
            string json = File.ReadAllText(target);
            var info = JsonSerializer.Deserialize<ActiveJobInfo>(json);
            if (info == null || info.HelperPid <= 0)
            {
                Clear(path: target);
                return null;
            }
            bool alive = (isProcessAlive ?? IsMernoProcessAlive)(info.HelperPid);
            if (!alive)
            {
                Clear(info.JobId, target);
                return null;
            }
            return info;
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsMernoProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            string name = proc.ProcessName;
            if (!string.Equals(name, "Merno", StringComparison.OrdinalIgnoreCase))
                return false;
            try { return !proc.HasExited; }
            catch (Win32Exception) { return true; } // elevated process inspected from non-admin UI
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch { return false; }
    }
}
