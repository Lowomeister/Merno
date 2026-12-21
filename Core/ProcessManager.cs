// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Merno.Core;

public enum ProcessOrigin { App, ThirdParty, Windows }

public sealed record ProcessEntry(
    int Pid,
    int ParentPid,
    string Name,
    string WindowTitle,
    double CpuPercent,
    long MemoryBytes,
    int ThreadCount,
    string ExecutablePath,
    string Publisher,
    string Description,
    ProcessOrigin Origin,
    bool IsElevated,
    bool IsSuspended,
    bool IsProtected,
    ProcessPriorityClass? Priority);

/// <summary>
/// Stateful process sampler that computes per-process CPU utilization across successive snapshots
/// and caches executable metadata to keep periodic UI refreshes fast.
/// </summary>
public sealed class ProcessSampler
{
    private readonly object _lock = new();
    private Dictionary<int, (TimeSpan TotalCpu, DateTime StartTime)> _prevCpu = new();
    private DateTime _prevSampleUtc;

    /// <summary>Captures a fresh list of running processes with CPU %, memory, elevation, and suspension state.</summary>
    public List<ProcessEntry> Sample()
    {
        var toolhelp = ProcessManager.SnapshotToolhelpInfo();
        DateTime nowUtc = DateTime.UtcNow;
        var nextCpu = new Dictionary<int, (TimeSpan TotalCpu, DateTime StartTime)>();

        Dictionary<int, (TimeSpan TotalCpu, DateTime StartTime)> prevCpu;
        double elapsedMs;
        lock (_lock)
        {
            prevCpu = _prevCpu;
            elapsedMs = _prevSampleUtc != default ? (nowUtc - _prevSampleUtc).TotalMilliseconds : 0;
        }

        double cpuDenom = elapsedMs > 50 ? elapsedMs * Math.Max(1, Environment.ProcessorCount) : 0;
        var result = new List<ProcessEntry>();
        var processes = Process.GetProcesses();
        try
        {
            foreach (var p in processes)
            {
                int pid;
                string name;
                try
                {
                    pid = p.Id;
                    name = p.ProcessName;
                }
                catch
                {
                    continue;
                }

                toolhelp.TryGetValue(pid, out var th);
                int parentPid = th.ParentPid;
                int threadCount = th.ThreadCount;

                string windowTitle = "";
                try { windowTitle = p.MainWindowTitle?.Trim() ?? ""; } catch { }

                long memoryBytes = 0;
                try { memoryBytes = p.WorkingSet64; } catch { }

                double cpuPercent = 0;
                try
                {
                    TimeSpan totalCpu = p.TotalProcessorTime;
                    DateTime startTime = DateTime.MinValue;
                    try { startTime = p.StartTime; } catch { }
                    nextCpu[pid] = (totalCpu, startTime);

                    if (cpuDenom > 0 && prevCpu.TryGetValue(pid, out var prev) && prev.StartTime == startTime)
                    {
                        double deltaMs = (totalCpu - prev.TotalCpu).TotalMilliseconds;
                        if (deltaMs > 0)
                            cpuPercent = Math.Clamp(deltaMs / cpuDenom * 100.0, 0.0, 100.0);
                    }
                }
                catch { }

                bool isSuspended = false;
                try
                {
                    var tc = p.Threads;
                    threadCount = tc.Count;
                    if (threadCount > 0)
                    {
                        bool allSuspended = true;
                        foreach (ProcessThread t in tc)
                        {
                            if (t.ThreadState != System.Diagnostics.ThreadState.Wait || t.WaitReason != ThreadWaitReason.Suspended)
                            {
                                allSuspended = false;
                                break;
                            }
                        }
                        isSuspended = allSuspended;
                    }
                }
                catch { }

                ProcessPriorityClass? priority = null;
                try { priority = p.PriorityClass; } catch { }

                ProcessManager.QueryProcessImageAndElevation(pid, out string exePath, out bool isElevated);
                var (publisher, description) = ProcessManager.GetExeMetadataCached(exePath);
                bool isProtected = ProcessManager.IsProtectedProcess(pid, name);
                var origin = ProcessManager.ClassifyOrigin(pid, name, windowTitle, exePath, publisher);

                result.Add(new ProcessEntry(
                    pid,
                    parentPid,
                    name,
                    windowTitle,
                    cpuPercent,
                    memoryBytes,
                    threadCount,
                    exePath,
                    publisher,
                    description,
                    origin,
                    isElevated,
                    isSuspended,
                    isProtected,
                    priority));
            }
        }
        finally
        {
            foreach (var p in processes)
            {
                try { p.Dispose(); } catch { }
            }
        }

        lock (_lock)
        {
            _prevCpu = nextCpu;
            _prevSampleUtc = nowUtc;
        }

        return result;
    }
}

/// <summary>
/// Process control utilities (kill, priority, suspend/resume, Explorer reveal) with protection against terminating critical Windows processes.
/// </summary>
public static class ProcessManager
{
    private const uint Th32csSnapProcess = 0x00000002;
    private const uint ProcessSuspendResume = 0x0800;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationInfoClass = 20;

    private static readonly string WinDirPrefix = NormalizeDirPrefix(Environment.GetFolderPath(Environment.SpecialFolder.Windows));

    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Idle",
        "Registry",
        "Memory Compression",
        "Secure System",
        "LsaIso",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "dwm",
        "fontdrvhost",
        "MsMpEng",
        "NisSrv",
        "SecurityHealthService"
    };

    private static readonly HashSet<string> ShellHostNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "ApplicationFrameHost",
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "SearchHost",
        "TextInputHost",
        "LockApp"
    };

    private static readonly ConcurrentDictionary<string, (string Publisher, string Description)> ExeMetaCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed class SafeWinHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeWinHandle() : base(ownsHandle: true) { }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    /// <summary>Terminates a process (or its entire process tree), refusing critical Windows processes and Merno itself.</summary>
    public static (bool Ok, string? Error) Kill(int pid, bool entireTree)
    {
        if (pid <= 4 || pid == Environment.ProcessId)
            return (false, "Этот процесс защищён от завершения.");

        try
        {
            using var p = Process.GetProcessById(pid);
            string name = p.ProcessName;
            if (IsProtectedProcess(pid, name))
                return (false, $"Системный процесс «{name}» защищён от завершения.");

            p.Kill(entireProcessTree: entireTree);
            Log.Ok(entireTree ? $"Завершено дерево процесса: {name} (PID {pid})" : $"Завершён процесс: {name} (PID {pid})");
            return (true, null);
        }
        catch (ArgumentException)
        {
            return (false, "Процесс уже завершён.");
        }
        catch (Win32Exception)
        {
            return (false, "Недостаточно прав для завершения этого процесса. Попробуйте перезапустить Merno от имени администратора.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Завершение процесса {pid}: {ex.Message}");
            return (false, "Не удалось завершить процесс. Подробности записаны в журнал.");
        }
    }

    /// <summary>Changes the scheduling priority of a non-protected process.</summary>
    public static (bool Ok, string? Error) SetPriority(int pid, ProcessPriorityClass priority)
    {
        if (pid <= 4 || pid == Environment.ProcessId)
            return (false, "Приоритет этого процесса защищён от изменения.");

        try
        {
            using var p = Process.GetProcessById(pid);
            string name = p.ProcessName;
            if (IsProtectedProcess(pid, name))
                return (false, $"Приоритет системного процесса «{name}» защищён от изменения.");

            p.PriorityClass = priority;
            Log.Ok($"Приоритет процесса {name} (PID {pid}) → {FormatPriority(priority)}");
            return (true, null);
        }
        catch (ArgumentException)
        {
            return (false, "Процесс уже завершён.");
        }
        catch (Win32Exception)
        {
            return (false, "Недостаточно прав для изменения приоритета этого процесса. Попробуйте перезапустить Merno от имени администратора.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Приоритет процесса {pid}: {ex.Message}");
            return (false, "Не удалось изменить приоритет процесса. Подробности записаны в журнал.");
        }
    }

    /// <summary>Suspends or resumes all threads of a non-protected process via NtSuspendProcess / NtResumeProcess.</summary>
    public static (bool Ok, string? Error) SetSuspended(int pid, bool suspend)
    {
        if (pid <= 4 || pid == Environment.ProcessId)
            return (false, "Этот процесс защищён от приостановки.");

        string name;
        try
        {
            using var p = Process.GetProcessById(pid);
            name = p.ProcessName;
            if (IsProtectedProcess(pid, name))
                return (false, $"Системный процесс «{name}» защищён от приостановки.");
        }
        catch (ArgumentException)
        {
            return (false, "Процесс уже завершён.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Доступ к процессу {pid}: {ex.Message}");
            return (false, "Не удалось получить доступ к процессу. Подробности записаны в журнал.");
        }

        using var hProc = OpenProcess(ProcessSuspendResume, false, unchecked((uint)pid));
        if (hProc.IsInvalid)
            return (false, "Недостаточно прав для управления этим процессом. Попробуйте перезапустить Merno от имени администратора.");

        int nt = suspend ? NtSuspendProcess(hProc) : NtResumeProcess(hProc);
        if (nt != 0)
        {
            Log.Warn($"Не удалось {(suspend ? "приостановить" : "возобновить")} процесс {name} (PID {pid}): 0x{nt:X8}");
            return (false, $"Не удалось {(suspend ? "приостановить" : "возобновить")} процесс. Подробности записаны в журнал.");
        }

        Log.Ok(suspend ? $"Процесс приостановлен: {name} (PID {pid})" : $"Процесс возобновлён: {name} (PID {pid})");
        return (true, null);
    }

    /// <summary>Opens Windows Explorer selecting the given local executable file.</summary>
    public static bool OpenFileLocation(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;
        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(executablePath.Trim());
            if (!SafeFs.IsLocal(expanded) || !File.Exists(expanded))
                return false;

            string fullPath = Path.GetFullPath(expanded);
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var psi = new ProcessStartInfo(explorer, $"/select,\"{fullPath}\"")
            {
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string FormatPriority(ProcessPriorityClass? priority) => priority switch
    {
        ProcessPriorityClass.RealTime => "Реального времени",
        ProcessPriorityClass.High => "Высокий",
        ProcessPriorityClass.AboveNormal => "Выше обычного",
        ProcessPriorityClass.Normal => "Обычный",
        ProcessPriorityClass.BelowNormal => "Ниже обычного",
        ProcessPriorityClass.Idle => "Низкий",
        _ => "Неизвестно"
    };

    internal static bool IsProtectedProcess(int pid, string? name) =>
        pid <= 4
        || pid == Environment.ProcessId
        || (!string.IsNullOrWhiteSpace(name) && ProtectedProcessNames.Contains(name));

    internal static ProcessOrigin ClassifyOrigin(int pid, string name, string windowTitle, string exePath, string publisher)
    {
        if (pid <= 4 || ProtectedProcessNames.Contains(name))
            return ProcessOrigin.Windows;

        if (!string.IsNullOrEmpty(windowTitle) && !ShellHostNames.Contains(name))
            return ProcessOrigin.App;

        bool inWinDir = !string.IsNullOrEmpty(exePath)
            && exePath.StartsWith(WinDirPrefix, StringComparison.OrdinalIgnoreCase);
        bool isMsOrInbox = string.IsNullOrWhiteSpace(publisher)
            || publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

        return inWinDir && isMsOrInbox ? ProcessOrigin.Windows : ProcessOrigin.ThirdParty;
    }

    internal static Dictionary<int, (int ParentPid, int ThreadCount)> SnapshotToolhelpInfo()
    {
        var map = new Dictionary<int, (int ParentPid, int ThreadCount)>();
        using var snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap.IsInvalid) return map;

        var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
        if (Process32FirstW(snap, ref entry))
        {
            do
            {
                map[unchecked((int)entry.th32ProcessID)] = (unchecked((int)entry.th32ParentProcessID), unchecked((int)entry.cntThreads));
            }
            while (Process32NextW(snap, ref entry));
        }
        return map;
    }

    internal static void QueryProcessImageAndElevation(int pid, out string exePath, out bool isElevated)
    {
        exePath = "";
        isElevated = false;
        if (pid <= 4) return;

        using var hProc = OpenProcess(ProcessQueryLimitedInformation, false, unchecked((uint)pid));
        if (hProc.IsInvalid) return;

        char[] buf = new char[1024];
        uint size = (uint)buf.Length;
        if (QueryFullProcessImageNameW(hProc, 0, buf, ref size) && size > 0)
        {
            string candidate = new string(buf, 0, (int)size);
            if (SafeFs.IsLocal(candidate))
                exePath = candidate;
        }

        bool hasToken = OpenProcessToken(hProc, TokenQuery, out var hToken);
        using (hToken)
        {
            if (hasToken
                && hToken != null
                && !hToken.IsInvalid
                && GetTokenInformation(hToken, TokenElevationInfoClass, out uint elevation, sizeof(uint), out _))
            {
                isElevated = elevation != 0;
            }
        }
    }

    internal static (string Publisher, string Description) GetExeMetadataCached(string exePath)
    {
        if (string.IsNullOrEmpty(exePath)) return ("", "");
        if (ExeMetaCache.TryGetValue(exePath, out var cached))
            return cached;

        string pub = "";
        string desc = "";
        try
        {
            if (SafeFs.IsLocal(exePath) && File.Exists(exePath))
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                pub = info.CompanyName?.Trim() ?? "";
                desc = info.FileDescription?.Trim() ?? "";
            }
        }
        catch { }

        if (ExeMetaCache.Count > 1024)
            ExeMetaCache.Clear();
        var value = (pub, desc);
        ExeMetaCache[exePath] = value;
        return value;
    }

    private static string NormalizeDirPrefix(string dir) =>
        dir.EndsWith('\\') ? dir : dir + "\\";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeWinHandle CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeWinHandle hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeWinHandle hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeWinHandle OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeWinHandle hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeWinHandle processHandle, uint desiredAccess, out SafeWinHandle tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        SafeWinHandle tokenHandle,
        int tokenInformationClass,
        out uint tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(SafeWinHandle processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(SafeWinHandle processHandle);
}
