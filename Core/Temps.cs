// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Management;

namespace Merno.Core;

public class TempReading
{
    public string? Name { get; set; }
    /// <summary>Температура в градусах. null — узнать не удалось.</summary>
    public int? C { get; set; }
    /// <summary>Дополнительная строка: загрузка, обороты вентилятора.</summary>
    public string? Extra { get; set; }
    /// <summary>Пояснение, если температуру узнать не получилось.</summary>
    public string? Why { get; set; }
    /// <summary>Видеокарта (обновляется часто), иначе диск.</summary>
    public bool Gpu { get; set; }
}

public class TempsResult
{
    public List<TempReading> Items { get; set; } = new();
    public bool NeedsAdmin { get; set; }
    public bool Any => Items.Any(i => i.C.HasValue);
}

/// <summary>Температура видеокарты и дисков.
///
/// Честно о том, что тут можно: надёжного общего API в Windows нет.
///  • видеокарта NVIDIA — nvidia-smi, точные данные, есть всегда вместе с драйвером;
///  • процессор и материнская плата — не показываем: без своего драйвера их не прочитать,
///    а зона ACPI (MSAcpi_ThermalZoneTemperature) — датчик платы, на многих ПК застывает на одном числе;
///  • диски — счётчик надёжности из Storage; на части накопителей пусто;
///  • видеокарты AMD и Intel — без сторонней программы (LibreHardwareMonitor) данных нет.
/// Поэтому пустой ответ — это нормально, а не ошибка: так и пишем пользователю.</summary>
public static class Temps
{
    static string? NvidiaSmi()
    {
        foreach (var p in new[]
        {
            Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
        })
            if (File.Exists(p)) return p;
        return null;
    }

    /// <summary>Прочитать датчики. disks=false — только видеокарта (быстро, для обновления в реальном времени).</summary>
    public static TempsResult Read(bool gpu = true, bool disks = true)
    {
        var r = new TempsResult();
        if (gpu) try { Gpu(r); } catch (Exception ex) { Log.Skip("Температура видеокарты: " + ex.Message); }
        if (disks) try { Disks(r); } catch (Exception ex) { Log.Skip("Температура дисков: " + ex.Message); }
        return r;
    }

    static void Gpu(TempsResult r)
    {
        string? smi = NvidiaSmi();
        if (smi == null) return;
        var (code, o) = Sh.Run(smi,
            "--query-gpu=name,temperature.gpu,utilization.gpu,memory.used,memory.total,fan.speed --format=csv,noheader,nounits", 15_000);
        if (code != 0 || string.IsNullOrWhiteSpace(o)) return;
        foreach (var line in o.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var p = line.Split(',').Select(x => x.Trim()).ToArray();
            if (p.Length < 2) continue;
            int? c = int.TryParse(p[1], out var v) && v > 0 && v < 130 ? v : null;
            var extra = new List<string>();
            if (p.Length > 2 && int.TryParse(p[2], out var load)) extra.Add($"загрузка {load} %");
            if (p.Length > 4 && long.TryParse(p[3], out var used) && long.TryParse(p[4], out var total) && total > 0)
                extra.Add($"память {used / 1024.0:0.#} из {total / 1024.0:0.#} ГБ");
            // 0 оборотов — вентилятор стоит (режим тишины), писать «0 %» незачем
            if (p.Length > 5 && int.TryParse(p[5], out var fan) && fan > 0) extra.Add($"вентилятор {fan} %");
            r.Items.Add(new TempReading
            {
                Name = p[0], C = c, Gpu = true,
                Extra = string.Join(" · ", extra),
                Why = c.HasValue ? null : "драйвер NVIDIA не предоставляет температуру"
            });
        }
    }

    static void Disks(TempsResult r)
    {
        if (!Environment.IsPrivilegedProcess)
        {
            r.NeedsAdmin = true;
            return;
        }

        // 1. Enumerate physical drives via Win32_DiskDrive (Index + Model) and read WinAPI SMART directly.
        var winApiHandled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var driveNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cimSearcher = new ManagementObjectSearcher(@"root\cimv2", "SELECT Index, Model FROM Win32_DiskDrive");
            using var cimResults = cimSearcher.Get();
            foreach (ManagementBaseObject row in cimResults)
            {
                using (row)
                {
                    long? idx = TryUInt(row, "Index");
                    string model = Wmi.Str(row, "Model").Trim();
                    if (idx is not (>= 0 and <= 64)) continue;
                    string id = idx.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (model.Length > 0) driveNames[id] = model;

                    var smart = SmartReader.TryReadPhysicalDrive((int)idx.Value);
                    if (smart == null || !smart.HasAny) continue;

                    winApiHandled.Add(id);
                    string health = FormatDiskHealth(smart.Wear, smart.Errors, null, smart.PowerOnHours);
                    r.Items.Add(new TempReading
                    {
                        Name = model.Length > 0 ? model : $"Диск {id}",
                        C = smart.Temperature,
                        Extra = string.IsNullOrEmpty(health) ? null : health,
                        Why = smart.Temperature == null ? "накопитель не предоставляет температуру" : null
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Log.Skip($"WinAPI SMART (Win32_DiskDrive): {ex.Message}");
        }

        // 2. Fallback to Storage WMI for any drives not handled by WinAPI (e.g. RAID/USB bridges).
        var names = new Dictionary<string, string>(driveNames, StringComparer.OrdinalIgnoreCase);
        try
        {
            using var diskSearcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, FriendlyName FROM MSFT_PhysicalDisk");
            using var diskResults = diskSearcher.Get();
            foreach (ManagementBaseObject row in diskResults)
            {
                using (row)
                {
                    string id = Wmi.Str(row, "DeviceId");
                    string name = Wmi.Str(row, "FriendlyName");
                    if (id.Length > 0 && name.Length > 0) names[id] = name;
                }
            }
        }
        catch (ManagementException ex)
        {
            Log.Skip($"Storage WMI (MSFT_PhysicalDisk): {ex.ErrorCode} ({ex.Message})");
            return;
        }
        catch (Exception ex)
        {
            Log.Skip($"Storage WMI (MSFT_PhysicalDisk): {ex.Message}");
            return;
        }

        try
        {
            using var cntSearcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT DeviceId, Temperature, Wear, ReadErrorsTotal, WriteErrorsTotal, PowerOnHours FROM MSFT_StorageReliabilityCounter");
            using var cntResults = cntSearcher.Get();
            foreach (ManagementBaseObject row in cntResults)
            {
                using (row)
                {
                    string id = Wmi.Str(row, "DeviceId");
                    if (winApiHandled.Contains(id)) continue;

                    string name = names.TryGetValue(id, out var n) ? n : "Диск";
                    long? rawT = TryUInt(row, "Temperature");
                    int? t = rawT is > 0 and < 100 ? (int)rawT.Value : null;
                    long? rawWear = TryUInt(row, "Wear");
                    int? wear = rawWear is >= 0 and <= 100 ? (int)rawWear.Value : null;
                    long? re = TryUInt(row, "ReadErrorsTotal");
                    long? we = TryUInt(row, "WriteErrorsTotal");
                    long? rawPoh = TryUInt(row, "PowerOnHours");
                    int? poh = rawPoh is > 0 and <= int.MaxValue ? (int)rawPoh.Value : null;
                    bool hasErr = (re is > 0) || (we is > 0);
                    if (t == null && wear == null && !hasErr && poh == null) continue;

                    string health = FormatDiskHealth(wear, re, we, poh);
                    r.Items.Add(new TempReading
                    {
                        Name = name,
                        C = t,
                        Extra = string.IsNullOrEmpty(health) ? null : health,
                        Why = t == null ? "накопитель не предоставляет температуру" : null
                    });
                }
            }
        }
        catch (ManagementException ex)
        {
            Log.Skip($"Storage WMI (MSFT_StorageReliabilityCounter): {ex.ErrorCode} ({ex.Message})");
        }
        catch (Exception ex)
        {
            Log.Skip($"Storage WMI (MSFT_StorageReliabilityCounter): {ex.Message}");
        }
    }

    static long? TryUInt(ManagementBaseObject row, string prop)
    {
        try
        {
            var v = row[prop];
            if (v == null) return null;
            ulong u = Convert.ToUInt64(v, System.Globalization.CultureInfo.InvariantCulture);
            return u <= long.MaxValue ? (long)u : null;
        }
        catch { return null; }
    }

    /// <summary>Краткая строка состояния диска (износ, ошибки SMART, наработка) для поля Extra.</summary>
    internal static string FormatDiskHealth(int? wear, long? readErrors, long? writeErrors, int? powerOnHours)
    {
        var parts = new List<string>();
        if (wear is int w and >= 0 and <= 100)
        {
            parts.Add(w >= 80
                ? $"износ {w} % (пора проверить диск)"
                : $"износ {w} %");
        }

        long errors = (readErrors is long re && re > 0 ? re : 0) + (writeErrors is long we && we > 0 ? we : 0);
        if (errors > 0)
            parts.Add($"ошибки SMART: {errors}");

        if (powerOnHours is int hours and > 0)
            parts.Add($"наработка {hours} ч");

        return string.Join(" · ", parts);
    }

    /// <summary>Цвет и подпись для готового значения: до 70 — норма, до 85 — тепло, выше — горячо.</summary>
    public static string? Level(int? c) =>
        c == null ? null : c < 70 ? "норма" : c < 85 ? "тепло" : "горячо";

    public static string Text(int? c) => c == null ? "нет данных" : $"{c} °C";
}
