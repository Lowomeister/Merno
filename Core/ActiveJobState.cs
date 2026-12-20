// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Merno.Core;

public sealed class ActiveJobItem
{
    public string Name { get; set; } = "";
    public string State { get; set; } = "Wait"; // Wait | Now | Done | Failed | Skipped
    public string? Note { get; set; }
}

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
    public List<ActiveJobItem> Items { get; set; } = new();

    public void UpdateStep(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        CurrentStep = message;
        UpdatedUtc = DateTime.UtcNow;
    }

    public void MarkItemNow(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Items.Count == 0) return;
        foreach (var it in Items)
        {
            if (string.Equals(it.State, "Now", StringComparison.OrdinalIgnoreCase))
                it.State = "Wait";
        }
        var target = Items.FirstOrDefault(x =>
            !IsTerminalState(x.State) &&
            string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (target != null)
            target.State = "Now";
        UpdatedUtc = DateTime.UtcNow;
    }

    public void MarkItemResult(string name, string status, string? note = null)
    {
        string normalized = NormalizeTerminalState(status);
        if (Items.Count > 0)
        {
            var target = Items.FirstOrDefault(x =>
                !IsTerminalState(x.State) &&
                string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? Items.FirstOrDefault(x =>
                string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (target != null)
            {
                target.State = normalized;
                target.Note = note;
            }
            Done = Items.Count(x => IsTerminalState(x.State));
            Total = Items.Count;
        }
        else if (Done < Total)
        {
            Done++;
        }
        UpdatedUtc = DateTime.UtcNow;
    }

    public static bool IsTerminalState(string? state) =>
        string.Equals(state, "Done", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, "Failed", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, "Fail", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state, "Skipped", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeTerminalState(string? state) => state switch
    {
        var s when string.Equals(s, "Failed", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(s, "Fail", StringComparison.OrdinalIgnoreCase) => "Failed",
        var s when string.Equals(s, "Skipped", StringComparison.OrdinalIgnoreCase) => "Skipped",
        _ => "Done"
    };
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
