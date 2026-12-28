// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Runtime.InteropServices;

namespace Merno.Core;

/// <summary>Point-in-time snapshot of Windows physical RAM, system cache, and commit charge.</summary>
public sealed record MemorySnapshot(
    long TotalPhysicalBytes,
    long AvailablePhysicalBytes,
    long UsedPhysicalBytes,
    int LoadPercent,
    long SystemCacheBytes,
    long CommitTotalBytes,
    long CommitLimitBytes)
{
    public static readonly MemorySnapshot Empty = new(0, 0, 0, 0, 0, 0, 0);
    public bool IsValid => TotalPhysicalBytes > 0;
}

/// <summary>
/// Reads live RAM statistics without requiring admin rights (used by WhySlow diagnostics).
/// </summary>
public static class MemoryCleaner
{
    /// <summary>Reads current physical RAM, system cache, and commit statistics without requiring admin rights.</summary>
    public static MemorySnapshot GetSnapshot()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status))
            return MemorySnapshot.Empty;

        long total = ClampToInt64(status.ullTotalPhys);
        long avail = Math.Min(total, ClampToInt64(status.ullAvailPhys));
        long used = Math.Max(0L, total - avail);
        int load = (int)Math.Clamp(status.dwMemoryLoad, 0u, 100u);

        long cache = 0;
        long commitTotal = 0;
        long commitLimit = 0;

        var perf = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        if (K32GetPerformanceInfo(out perf, perf.cb))
        {
            ulong pageSize = perf.PageSize;
            cache = ClampProductToInt64(perf.SystemCache, pageSize);
            commitTotal = ClampProductToInt64(perf.CommitTotal, pageSize);
            commitLimit = ClampProductToInt64(perf.CommitLimit, pageSize);
        }

        return new MemorySnapshot(total, avail, used, load, cache, commitTotal, commitLimit);
    }

    private static long ClampToInt64(ulong value) => value >= long.MaxValue ? long.MaxValue : (long)value;

    private static long ClampProductToInt64(nuint count, ulong pageSize)
    {
        if (count == 0 || pageSize == 0) return 0;
        ulong c = count;
        if (c > (ulong)long.MaxValue / pageSize) return long.MaxValue;
        return (long)(c * pageSize);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);
}
