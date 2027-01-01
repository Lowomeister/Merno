// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>Снимок ёмкости для вкладки и шкалы. Свойства DriveInfo обращаются к диску при каждом чтении.</summary>
internal sealed record CleanDriveSnapshot(string Name, long TotalSize, long AvailableFreeSpace, bool IsNtfs = false)
{
    internal static List<CleanDriveSnapshot> ReadFixed()
    {
        var drives = new List<CleanDriveSnapshot>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                long total = drive.TotalSize;
                bool isNtfs = string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
                if (total > 0) drives.Add(new(drive.Name, total, Math.Clamp(drive.AvailableFreeSpace, 0, total), isNtfs));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Один отключившийся диск не должен сорвать обновление остальных вкладок.
                Log.Skip($"Не удалось получить размер диска ({ex.GetType().Name}).");
            }
        }
        return drives;
    }

    // Размеры получены в разное время и могут пересекаться. Каждую категорию ограничиваем
    // оставшимся местом, не складывая потенциально пересекающиеся оценки.
    internal CleanStorageUsage Usage(long cleanable, long system, long apps = 0)
    {
        long total = Math.Max(1, TotalSize);
        long free = Math.Clamp(AvailableFreeSpace, 0, total);
        long remaining = total - free;
        cleanable = Math.Clamp(cleanable, 0, remaining);
        remaining -= cleanable;
        system = Math.Clamp(system, 0, remaining);
        remaining -= system;
        apps = Math.Clamp(apps, 0, remaining);
        return new(total, free, system, apps, remaining - apps, cleanable);
    }
}

internal readonly record struct CleanStorageUsage(long Total, long Free, long SystemBytes, long AppsBytes,
    long DataBytes, long CleanableBytes)
{
    // Минимальная ширина сегмента касается только отображения. Для легенды остаются точные байты.
    internal (double System, double Apps, double Data, double Cleanable, double Free) Shares(double minCleanShare)
    {
        double system = SystemBytes / (double)Total;
        double apps = AppsBytes / (double)Total;
        double data = DataBytes / (double)Total;
        double cleanable = CleanableBytes / (double)Total;
        double free = Free / (double)Total;
        if (cleanable > 0 && cleanable < minCleanShare)
        {
            double boost = minCleanShare - cleanable;
            if (data > boost + 0.01) data -= boost;
            else if (apps > boost + 0.01) apps -= boost;
            else if (free > boost + 0.01) free -= boost;
            else if (system > boost) system -= boost;
            else return (system, apps, data, cleanable, free);
            cleanable = minCleanShare;
        }
        return (system, apps, data, cleanable, free);
    }
}
