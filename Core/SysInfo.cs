// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using System.Text;

namespace Merno.Core;

public class Issue
{
    public string Kind = "";
    public string? DeviceId = "";
    public string? DriverVersion = "";
    public string Text = "";
    public string Advice = "";
    public int Severity { get; set; } // 0 — инфо/хорошо, 1 — совет, 2 — важно
    /// <summary>Где это исправить в Merno: раздел (как в ShowPageByName) и элемент, который подсветить. null — исправляется не в Merno.</summary>
    public string? Page { get; set; }
    public string? Target { get; set; }
}

/// <summary>Сведения о компьютере (WMI + реестр).</summary>
public class SysInfo
{
    public string Computer = "", Board = "", Bios = "", OS = "", Edition = "", DisplayVersion = "", Cpu = "", Gpu = "", GpuDriver = "", Screens = "", Disks = "", Volumes = "";
    /// <summary>Сетевые адаптеры: (название, MAC, IPv4). В ToText не попадает — по MAC можно узнать компьютер.</summary>
    public List<(string Name, string Mac, string Ip)> Nics = new();
    /// <summary>Значение SysDisk, когда тип диска определить не удалось.</summary>
    public const string UnknownDisk = "Неизвестно";
    public string SysDisk = UnknownDisk, SysBus = "", PowerPlan = "", Vbs = "Неизвестно", Hvci = "Неизвестно", SecureBoot = "Неизвестно", Tpm = "Неизвестно";
    public int Build, Ubr, Cores, Threads, RamGB, RamSticks, RamSpeed, RamMaxSpeed;
    /// <summary>Тип памяти (DDR4/DDR5…) и модели планок — по модели можно найти тайминги (сами тайминги Windows не отдаёт).</summary>
    public string RamType = "", RamModels = "";
    public DateTime InstallDate, LastBoot;
    public bool HagsSupported, HasSysMain, HasHibernationFile, HasHighPerformancePlan;
    public bool IsVM, HasDGpu, IsNvidia, IsAmd;
    private bool? _laptop;
    public bool Laptop { get => _laptop == true; set => _laptop = value; }
    // Ошибка WMI и отсутствие батареи сами по себе не подтверждают настольный ПК.
    internal bool IsDesktop => _laptop == false && !IsVM;
    internal static bool? MobileComputer(long type, string model) => type switch
    {
        2 => true,
        1 or 3 when !string.IsNullOrWhiteSpace(model) => false,
        _ => null
    };
    public bool IsWin11 => Build >= 22000;
    public bool IsHome => (Edition ?? "").StartsWith("Core", StringComparison.OrdinalIgnoreCase);
    /// <summary>Редакции с документированной поддержкой управляемых политик. Неизвестная редакция не считается Pro.</summary>
    public bool HasManagedPolicies => (Edition ?? "").StartsWith("Professional", StringComparison.OrdinalIgnoreCase)
        || (Edition ?? "").StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase)
        || (Edition ?? "").StartsWith("Education", StringComparison.OrdinalIgnoreCase)
        || (Edition ?? "").StartsWith("IoTEnterprise", StringComparison.OrdinalIgnoreCase);
    public bool HasEnterprisePolicies => HasManagedPolicies && !(Edition ?? "").StartsWith("Professional", StringComparison.OrdinalIgnoreCase);
    public bool SupportsRecallPolicy => HasManagedPolicies && (Build > 26100 || Build == 26100 && Ubr >= 3915);
    public bool SupportsLegacyCopilotPolicy => HasManagedPolicies &&
        (Build is 19044 or 19045 && Ubr >= 3758 || Build == 22621 && Ubr >= 2361 || Build >= 22631);
    public DateTime? GpuDriverDate;
    /// <summary>Версии драйверов NVIDIA в привычном виде (566.36) — по одной на видеокарту.</summary>
    public List<string> GpuNvVersions = new();
    public List<GpuDriverState> GpuDriverStates = new();
    public List<Issue> Issues = new();

    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(5);

    [System.Runtime.InteropServices.DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [System.Runtime.InteropServices.DllImport("powrprof.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint PowerReadFriendlyName(
        IntPtr rootPowerKey,
        ref Guid schemeGuid,
        IntPtr subGroupOfPowerSettingsGuid,
        IntPtr powerSettingGuid,
        byte[]? buffer,
        ref uint bufferSize);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static string? ReadActivePowerPlanName()
    {
        IntPtr pGuid = IntPtr.Zero;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out pGuid) != 0 || pGuid == IntPtr.Zero) return null;
            Guid scheme = System.Runtime.InteropServices.Marshal.PtrToStructure<Guid>(pGuid);
            uint size = 0;
            uint rc = PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if ((rc != 0 && rc != 234) || size == 0 || size > 4096) return null;
            var buf = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return null;
            int len = Math.Min((int)size, buf.Length);
            return Encoding.Unicode.GetString(buf, 0, len).TrimEnd('\0').Trim();
        }
        catch { return null; }
        finally
        {
            if (pGuid != IntPtr.Zero) LocalFree(pGuid);
        }
    }

    private static void Query(string query, Action<List<ManagementObject>> parse, string scope = @"root\cimv2")
    {
        var list = new List<ManagementObject>();
        try
        {
            var options = new System.Management.EnumerationOptions
            {
                Timeout = WmiTimeout,
                ReturnImmediately = true,
                Rewindable = false
            };
            var scopeObj = new ManagementScope(scope);
            scopeObj.Options.Timeout = WmiTimeout;
            using var s = new ManagementObjectSearcher(scopeObj, new ObjectQuery(query), options);
            using var col = s.Get();
            foreach (var obj in col)
                if (obj is ManagementObject mo) list.Add(mo);
            parse(list);
        }
        catch { }
        finally
        {
            foreach (var o in list) { try { o.Dispose(); } catch { } }
        }
    }

    public static string Plural(int n, string one, string few, string many)
    {
        int m100 = Math.Abs(n) % 100, m10 = m100 % 10;
        if (m100 is >= 11 and <= 14) return many;
        return m10 == 1 ? one : m10 is >= 2 and <= 4 ? few : many;
    }

    static string Uptime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} дн. {t.Hours} ч";
        if (t.TotalHours >= 1) return $"{t.Hours} ч {t.Minutes} мин";
        return $"{t.Minutes} мин";
    }
    private static string S(ManagementObject o, string p) { try { return o[p]?.ToString()?.Trim() ?? ""; } catch { return ""; } }
    private static long L(ManagementObject o, string p) { try { return Convert.ToInt64(o[p] ?? 0); } catch { return 0; } }
    /// <summary>Windows хранит версию драйвера в своём формате (32.0.16.1088). У NVIDIA привычный номер — последние 5 цифр: 610.88.</summary>
    private static string VendorDriver(string name, string ver)
    {
        if (string.IsNullOrEmpty(ver)) return "?";
        if (name != null && name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            var parts = ver.Split('.');
            if (parts.Length == 4)
            {
                var digits = parts[2] + parts[3].PadLeft(4, '0');
                if (digits.Length >= 5) { var d = digits[^5..]; return $"{d[..3]}.{d[3..]} (в Windows: {ver})"; }
            }
        }
        return ver;
    }
    private static DateTime? D(ManagementObject o, string p)
    {
        try { var v = o[p]?.ToString(); return string.IsNullOrEmpty(v) ? null : ManagementDateTimeConverter.ToDateTime(v); } catch { return null; }
    }

    public static SysInfo Collect() => Collect(new Lazy<List<MonitorInfo>>(Display.Monitors));

    internal static SysInfo Collect(Lazy<List<MonitorInfo>> monitors)
    {
        var s = new SysInfo();
        DriveInfo[]? fixedDrives = null;

        var opts = new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8) };
        Parallel.Invoke(opts,
            // Система + батарея
            () =>
            {
                long pcType = 0;
                Query("SELECT Manufacturer, Model, TotalPhysicalMemory, PCSystemType FROM Win32_ComputerSystem", list =>
                {
                    var cs = list.FirstOrDefault();
                    if (cs == null) return;
                    s.Computer = $"{S(cs, "Manufacturer")} {S(cs, "Model")}".Trim();
                    s.RamGB = (int)Math.Round(L(cs, "TotalPhysicalMemory") / 1073741824.0);
                    pcType = L(cs, "PCSystemType");
                    s._laptop = MobileComputer(pcType, s.Computer);
                    string model = S(cs, "Model") + " " + S(cs, "Manufacturer");
                    s.IsVM = System.Text.RegularExpressions.Regex.IsMatch(model, "Virtual|VMware|KVM|QEMU|VirtualBox|innotek|Xen|HVM", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                });
                // ИБП по USB тоже виден как Win32_Battery — на настольных ПК (PCSystemType 1/3/4/5/7) его не учитываем
                if (!s.Laptop && pcType is not (1 or 3 or 4 or 5 or 7))
                {
                    Query("SELECT DeviceID FROM Win32_Battery", list =>
                    {
                        if (list.Count > 0) s.Laptop = true;
                    });
                }
            },
            // ОС + реестр CurrentVersion
            () =>
            {
                Query("SELECT Caption, BuildNumber, InstallDate, LastBootUpTime FROM Win32_OperatingSystem", list =>
                {
                    var os = list.FirstOrDefault();
                    if (os == null) return;
                    s.OS = S(os, "Caption").Replace("Майкрософт ", "").Replace("Microsoft ", "");
                    int.TryParse(S(os, "BuildNumber"), out s.Build);
                    s.InstallDate = D(os, "InstallDate") ?? DateTime.MinValue;
                    s.LastBoot = D(os, "LastBootUpTime") ?? DateTime.Now;
                });
                var cv = Reg.Get("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID");
                s.Edition = cv?.ToString() ?? "";
                s.DisplayVersion = Reg.Get("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion")?.ToString() ?? "";
                var ubr = Reg.Get("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR");
                int.TryParse(ubr?.ToString(), out s.Ubr);
                s.OS = $"{s.OS} {s.DisplayVersion} (сборка {s.Build}.{ubr})";
            },
            // Процессор, BIOS, плата
            () =>
            {
                Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor", list =>
                {
                    var cpu = list.FirstOrDefault();
                    if (cpu == null) return;
                    s.Cpu = S(cpu, "Name");
                    s.Cores = (int)L(cpu, "NumberOfCores");
                    s.Threads = (int)L(cpu, "NumberOfLogicalProcessors");
                });
                Query("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", list =>
                {
                    var bios = list.FirstOrDefault();
                    if (bios != null) s.Bios = $"{S(bios, "SMBIOSBIOSVersion")} ({D(bios, "ReleaseDate")?.ToString("yyyy-MM-dd") ?? "?"})";
                });
                Query("SELECT Manufacturer, Product FROM Win32_BaseBoard", list =>
                {
                    var mb = list.FirstOrDefault();
                    if (mb != null) s.Board = $"{S(mb, "Manufacturer")} {S(mb, "Product")}".Trim();
                });
            },
            // ОЗУ
            () =>
            {
                Query("SELECT ConfiguredClockSpeed, Speed, SMBIOSMemoryType, Manufacturer, PartNumber FROM Win32_PhysicalMemory", ram =>
                {
                    s.RamSticks = ram.Count;
                    if (ram.Count > 0) { s.RamSpeed = (int)L(ram[0], "ConfiguredClockSpeed"); s.RamMaxSpeed = (int)L(ram[0], "Speed"); }
                    s.RamType = ram.Select(r => L(r, "SMBIOSMemoryType") switch { 20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 29 => "LPDDR3", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => "" })
                                   .FirstOrDefault(t => t != "") ?? "";
                    s.RamModels = string.Join("\n", ram
                        .Select(r => $"{S(r, "Manufacturer")} {S(r, "PartNumber")}".Trim())
                        .Where(m => m.Length > 0 && !m.Contains("Unknown", StringComparison.OrdinalIgnoreCase))
                        .GroupBy(m => m).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key));
                });
            },
            // Видеокарты и мониторы
            () =>
            {
                var foundGpu = false;
                Query("SELECT Name, PNPDeviceID, DriverVersion, DriverDate, CurrentRefreshRate, CurrentHorizontalResolution, CurrentVerticalResolution FROM Win32_VideoController", rawGpus =>
                {
                    var gpus = rawGpus
                        .Where(g => !System.Text.RegularExpressions.Regex.IsMatch(S(g, "Name"), "Basic Display|Remote|Virtual|Parsec|Meta|Mirage|DisplayLink|Indirect", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
                    if (gpus.Count > 0)
                    {
                        foundGpu = true;
                        s.Gpu = string.Join(" + ", gpus.Select(g => S(g, "Name")));
                        s.GpuDriverStates = gpus.Select(g => new GpuDriverState
                        {
                            DeviceId = S(g, "PNPDeviceID"),
                            Name = S(g, "Name"),
                            Version = S(g, "DriverVersion"),
                            Date = D(g, "DriverDate")
                        }).ToList();
                        s.GpuDriver = string.Join("; ", gpus.Select(g => $"{S(g, "Name")}: {VendorDriver(S(g, "Name"), S(g, "DriverVersion"))} от {D(g, "DriverDate")?.ToString("dd.MM.yyyy") ?? "?"}"));
                        s.GpuNvVersions = gpus.Where(g => S(g, "Name").Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
                                              .Select(g => Drivers.NvidiaVersion(S(g, "DriverVersion"))).Where(v => v != null).Select(v => v!).ToList();
                        s.GpuDriverDate = gpus.Select(g => D(g, "DriverDate")).Where(d => d.HasValue).OrderBy(d => d).FirstOrDefault();
                        s.IsNvidia = gpus.Any(g => S(g, "Name").Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
                        s.IsAmd = gpus.Any(g => System.Text.RegularExpressions.Regex.IsMatch(S(g, "Name"), "Radeon RX|Radeon Pro|Radeon (HD|R[579]) ", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                        s.HasDGpu = s.IsNvidia || s.IsAmd || gpus.Any(g => System.Text.RegularExpressions.Regex.IsMatch(S(g, "Name"), "Arc A|Arc B", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                    }
                    // видеокарта сообщает только один режим, даже если мониторов два, — берём каждый монитор отдельно
                    var mons = monitors.Value;
                    s.Screens = mons.Count > 0
                        ? string.Join("; ", mons.Select(m => $"{m.Width}×{m.Height} @ {m.Now}\u00A0Гц" + (m.Primary && mons.Count > 1 ? " (основной)" : "")))
                        : string.Join("; ", gpus.Where(g => L(g, "CurrentRefreshRate") > 0)
                            .Select(g => $"{L(g, "CurrentHorizontalResolution")}×{L(g, "CurrentVerticalResolution")} @ {L(g, "CurrentRefreshRate")}\u00A0Гц"));
                });
                if (!foundGpu)
                {
                    // После DDU драйвера ещё нет (или стоит только базовый адаптер Microsoft) —
                    // Win32_VideoController либо пуст, либо отфильтрован. Берём физические PCI-видеокарты из PnP.
                    var fallback = new List<(string DeviceId, string Name, bool IsBasic, string Maker)>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    Query("SELECT Name, DeviceID, PNPClass, Service FROM Win32_PnPEntity WHERE DeviceID LIKE 'PCI\\\\%'", pnp =>
                    {
                        foreach (var row in pnp)
                        {
                            string devId = S(row, "DeviceID");
                            if (string.IsNullOrWhiteSpace(devId) || !seen.Add(devId)) continue;
                            string name = S(row, "Name");
                            string cls = S(row, "PNPClass");
                            if (!Drivers.IsPhysicalDisplayDevice(devId, cls, name)) continue;
                            bool isBasic = Drivers.IsBasicDisplayAdapter(name, S(row, "Service"));
                            var (_, maker) = Drivers.HwId(devId);
                            fallback.Add((devId, Drivers.FormatFallbackGpuName(name, devId, isBasic), isBasic, maker));
                        }
                    });
                    if (fallback.Count > 0)
                    {
                        s.Gpu = string.Join(" + ", fallback.Select(f => f.Name));
                        s.GpuDriver = string.Join("; ", fallback.Select(f => $"{f.Name}: {(f.IsBasic ? "базовый драйвер Windows" : "драйвер не установлен")}"));
                        s.GpuDriverStates = fallback.Select(f => new GpuDriverState { DeviceId = f.DeviceId, Name = f.Name }).ToList();
                        s.IsNvidia = fallback.Any(f => string.Equals(f.Maker, "NVIDIA", StringComparison.OrdinalIgnoreCase));
                        s.IsAmd = fallback.Any(f => string.Equals(f.Maker, "AMD", StringComparison.OrdinalIgnoreCase));
                        s.HasDGpu = s.IsNvidia;
                    }
                    if (string.IsNullOrEmpty(s.Screens))
                    {
                        var mons = monitors.Value;
                        if (mons.Count > 0)
                            s.Screens = string.Join("; ", mons.Select(m => $"{m.Width}×{m.Height} @ {m.Now}\u00A0Гц" + (m.Primary && mons.Count > 1 ? " (основной)" : "")));
                    }
                }
            },
            // Диски и тома
            () =>
            {
                var disks = QueryDiskDrivesCimv2();
                var letterToDisk = QueryDriveToDiskIndexCimv2();
                var diskToLetter = new Dictionary<int, char>();
                foreach (var kv in letterToDisk)
                    if (!diskToLetter.ContainsKey(kv.Value)) diskToLetter[kv.Value] = kv.Key;

                var storageMeta = new Dictionary<int, (string Media, string Bus)>();
                if (Environment.IsPrivilegedProcess)
                {
                    Query("SELECT MediaType, BusType, DeviceId FROM MSFT_PhysicalDisk", pdisks =>
                    {
                        string Media(ManagementObject d) => L(d, "MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => UnknownDisk };
                        string Bus(ManagementObject d) => L(d, "BusType") switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 10 => "SAS", _ => "" };
                        foreach (var d in pdisks)
                            if (int.TryParse(S(d, "DeviceId"), out int idx))
                                storageMeta[idx] = (Media(d), Bus(d));
                    }, @"root\Microsoft\Windows\Storage");
                }

                var formattedDisks = new List<string>();
                var diskResolved = new Dictionary<int, (string Media, string Bus)>();
                foreach (var d in disks)
                {
                    string media = UnknownDisk;
                    string bus = "";
                    if (diskToLetter.TryGetValue(d.Index, out char letter))
                    {
                        bool? seekPenalty = TryDetectSeekPenalty(letter);
                        if (seekPenalty == false) media = "SSD";
                        else if (seekPenalty == true) media = "HDD";
                    }
                    if (d.Model.Contains("NVMe", StringComparison.OrdinalIgnoreCase))
                    {
                        bus = "NVMe";
                    }
                    else if (d.InterfaceType.Contains("USB", StringComparison.OrdinalIgnoreCase))
                    {
                        bus = "USB";
                    }
                    else if (d.InterfaceType.Contains("SCSI", StringComparison.OrdinalIgnoreCase) ||
                             d.InterfaceType.Contains("IDE", StringComparison.OrdinalIgnoreCase))
                    {
                        bus = "SATA";
                    }

                    if (storageMeta.TryGetValue(d.Index, out var sm))
                    {
                        if (media == UnknownDisk && sm.Media != UnknownDisk) media = sm.Media;
                        if (!string.IsNullOrEmpty(sm.Bus)) bus = sm.Bus;
                    }

                    diskResolved[d.Index] = (media, bus);
                    string tag = string.IsNullOrEmpty(bus) ? media : $"{media} {bus}";
                    formattedDisks.Add($"{d.Model} [{tag}, {d.Size / 1_000_000_000} ГБ]");
                }
                if (formattedDisks.Count > 0) s.Disks = string.Join("; ", formattedDisks);

                try
                {
                    char sysLetter = char.ToUpperInvariant(Environment.GetFolderPath(Environment.SpecialFolder.Windows)[0]);
                    if (letterToDisk.TryGetValue(sysLetter, out int sysDiskIdx) && diskResolved.TryGetValue(sysDiskIdx, out var sd))
                    {
                        s.SysDisk = sd.Media;
                        s.SysBus = sd.Bus;
                    }
                    else
                    {
                        bool? sp = TryDetectSeekPenalty(sysLetter);
                        if (sp == false) s.SysDisk = "SSD";
                        else if (sp == true) s.SysDisk = "HDD";
                    }
                }
                catch { }
                try
                {
                    fixedDrives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).ToArray();
                    s.Volumes = string.Join("; ", fixedDrives.Select(d => $"{d.Name.TrimEnd('\\')}: {Sh.FreeOf(d.AvailableFreeSpace, d.TotalSize)}"));
                }
                catch { }
            },
            // Безопасность (DeviceGuard + SecureBoot)
            () =>
            {
                Query("SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard", list =>
                {
                    var dg = list.FirstOrDefault();
                    if (dg == null) return;
                    s.Vbs = L(dg, "VirtualizationBasedSecurityStatus") switch { 2 => "Включена", 1 => "Настроена, не запущена", _ => "Выключена" };
                    try
                    {
                        var run = dg["SecurityServicesRunning"] as Array;
                        s.Hvci = run != null && run.Cast<object>().Any(x => Convert.ToInt32(x) == 2) ? "Включена" : "Выключена";
                    }
                    catch { }
                }, @"root\Microsoft\Windows\DeviceGuard");
                var sb = Reg.Get("HKLM", @"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
                s.SecureBoot = sb is int sbi ? (sbi == 1 ? "Включена" : "Выключена") : "Нет (старый режим загрузки)";
            },
            // TPM
            () =>
            {
                Query("SELECT SpecVersion FROM Win32_Tpm", list =>
                {
                    var tpm = list.FirstOrDefault();
                    s.Tpm = tpm != null ? $"Есть ({S(tpm, "SpecVersion").Split(',').FirstOrDefault()})" : "Нет или выключен";
                }, @"root\cimv2\Security\MicrosoftTpm");
            },
            // Сеть
            () =>
            {
                try
                {
                    // настоящие адаптеры (проводной и Wi-Fi), без виртуальных VPN/VirtualBox/Hyper-V
                    foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (n.NetworkInterfaceType is not (System.Net.NetworkInformation.NetworkInterfaceType.Ethernet or System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 or System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet)) continue;
                        if (System.Text.RegularExpressions.Regex.IsMatch(n.Description, "Virtual|VPN|TAP-|Hyper-V|VMware|Loopback|WAN Miniport|Bluetooth|Wintun|WireGuard|ZeroTier|Radmin|Hamachi", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
                        var b = n.GetPhysicalAddress().GetAddressBytes();
                        if (b.Length != 6) continue;
                        string ip = n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                            ? n.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address.ToString() ?? ""
                            : "";
                        s.Nics.Add((n.Description, string.Join("-", b.Select(x => x.ToString("X2"))), ip));
                    }
                }
                catch (Exception ex) { Log.Skip("Сеть: " + ex.Message); }
            },
            () =>
            {
                s.HagsSupported = GamingCapabilities.DetectHags();
                // Не включаем отключённую службу под видом оптимизации.
                s.HasSysMain = Reg.ServiceStart("SysMain") is 2 or 3;
                s.HasHibernationFile = File.Exists(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "hiberfil.sys"));
                s.HasHighPerformancePlan = Reg.KeyExists("HKLM",
                    @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\" + Catalog.HP);
            },
            // План питания
            () =>
            {
                string? name = ReadActivePowerPlanName();
                if (!string.IsNullOrEmpty(name))
                {
                    s.PowerPlan = name;
                    return;
                }
                var (_, pp) = Sh.Run(Sh.Sys32("powercfg.exe"), "/getactivescheme", 10_000);
                var m = System.Text.RegularExpressions.Regex.Match(pp, @"\((.+)\)\s*$");
                s.PowerPlan = m.Success ? m.Groups[1].Value : "";
            });

        s.BuildIssues(fixedDrives);
        return s;
    }

    private void BuildIssues(DriveInfo[]? fixedDrives = null)
    {
        Issues.Clear();
        if (RamSticks == 1 && IsDesktop)
            Issues.Add(new Issue { Severity = 2, Text = "Установлена одна планка оперативной памяти", Advice = "Игры и программы могут работать медленнее. Если планируете обновление компьютера, вторая совместимая планка может помочь." });
        if (RamMaxSpeed > 0 && RamSpeed > 0 && RamSpeed < RamMaxSpeed)
            Issues.Add(new Issue { Severity = 1, Text = $"Память работает на {RamSpeed}\u00A0МГц вместо {RamMaxSpeed}", Advice = "Возможно, память работает не на полной скорости. Профиль XMP или EXPO включается в BIOS/UEFI, но есть не на всех платах. Если не уверен, лучше не трогать; при сбоях выключи обратно." });
        else if (RamSpeed is > 0 and <= 2666 && IsDesktop && Build > 0)
            Issues.Add(new Issue { Severity = 1, Text = $"Память работает на {RamSpeed}\u00A0МГц", Advice = "Возможно, память может работать быстрее. Профиль XMP или EXPO настраивается в BIOS/UEFI и поддерживается не на всех платах и модулях. Если не уверены, попросите помощь." });
        if (RamGB > 0 && RamGB < 8)
            Issues.Add(new Issue { Severity = 2, Text = $"Небольшой объём оперативной памяти: {RamGB}\u00A0ГБ", Advice = "Программы и браузер могут работать медленнее при большом числе открытых окон. Для обычной работы комфортнее от 8\u00A0ГБ, для игр от 16\u00A0ГБ." });
        if (SysDisk == "HDD")
            Issues.Add(new Issue { Severity = 2, Text = "Windows установлена на жёстком диске (HDD)", Advice = "Жёсткий диск обычно медленнее твердотельного накопителя (SSD). При переносе системы на SSD загрузка Windows и запуск программ могут заметно ускориться." });
        var drives = fixedDrives ?? DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).ToArray();
        foreach (var d in drives.Where(d => d.TotalSize > 20L << 30))
            if (d.AvailableFreeSpace < d.TotalSize / 10)
                Issues.Add(new Issue { Severity = 2, Text = $"На диске {d.Name.TrimEnd('\\')} свободно меньше 10\u00A0% ({d.AvailableFreeSpace >> 30}\u00A0ГБ)", Page = "PageClean", Target = "CleanList", Advice = "Можно запустить очистку диска и удалить неиспользуемые программы или игры." });
        // рекомендованный драйвер (свежий от NVIDIA, последний для GTX 900/10) — совет не нужен; старый 566.36 — нужен (Drivers.GoodDrivers)
        foreach (var driver in GpuDriverStates.Where(driver => HasDGpu && driver.Date < DateTime.Now.AddMonths(-12) &&
            !(driver.Name?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true && Drivers.IsGood(Drivers.NvidiaVersion(driver.Version)))))
            Issues.Add(new Issue { Kind = "gpu_driver_age", DeviceId = driver.DeviceId, DriverVersion = driver.Version, Severity = 1,
                Text = $"Драйвер видеокарты установлен больше года назад: {driver.Name}", Page = "PageDrivers", Target = "DrvCardGpu",
                Advice = "Если всё работает стабильно, обновлять драйвер необязательно. При желании проверь рекомендованные версии в разделе «Драйверы» или отметь «Оставить эту версию»." });
        if ((DateTime.Now - LastBoot).TotalDays > 7)
            Issues.Add(new Issue { Severity = 1, Text = $"Компьютер не перезагружался\n{(int)(DateTime.Now - LastBoot).TotalDays}\u00A0дн.", Advice = "При включённом «Быстром запуске» обычное выключение не всегда сбрасывает сессию полностью. Перезагрузка помогает завершить установку обновлений и обновить состояние служб." });
        if (Issues.Count == 0)
            Issues.Add(new Issue { Severity = 0, Text = "Среди доступных проверок проблем не обнаружено", Advice = "Программа не проверяет всё оборудование и не гарантирует отсутствие неисправностей." });
    }

    public string OneLine()
    {
        var parts = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(Cpu)) parts.Add(Cpu.Trim());
        if (RamGB > 0) parts.Add($"{RamGB} ГБ ОЗУ");
        if (!string.IsNullOrWhiteSpace(Gpu)) parts.Add(Gpu.Trim());
        if (!string.IsNullOrWhiteSpace(SysDisk)) parts.Add(SysDisk.Trim());
        if (parts.Count > 0 && (IsVM || _laptop.HasValue))
            parts.Add(IsVM ? "Виртуальная машина" : Laptop ? "Ноутбук" : "Настольный");
        return string.Join(" • ", parts);
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        void A(string k, string v) => sb.AppendLine($"{k,-17}{v}");
        A("Компьютер:", Computer);
        A("Плата / BIOS:", $"{Board} / {Bios}");
        A("Система:", $"{OS}, {Edition}");
        A("Установлена:", InstallDate == DateTime.MinValue ? "?" : InstallDate.ToString("dd.MM.yyyy"));
        A("Без перезагрузки:", Uptime(DateTime.Now - LastBoot));
        A("Процессор:", $"{Cpu} ({Cores} {Plural(Cores, "ядро", "ядра", "ядер")} / {Threads} {Plural(Threads, "поток", "потока", "потоков")})");
        A("ОЗУ:", $"{RamGB} ГБ, планок: {RamSticks}, {RamSpeed} МГц");
        A("Видеокарта:", Gpu);
        A("Драйвер видеокарты:", GpuDriver);
        A("Экран:", Screens);
        A("Диски:", Disks);
        A("Тома:", Volumes);
        A("Системный диск:", $"{SysDisk} {SysBus}");
        A("Тип:", IsVM ? "Виртуальная машина" : Laptop ? "Ноутбук" : IsDesktop ? "Настольный компьютер" : "Неизвестно");
        A("План питания:", PowerPlan);
        A("Безопасность:", $"VBS: {Vbs}; целостность памяти: {Hvci}; Secure Boot: {SecureBoot}; TPM: {Tpm}");
        sb.AppendLine();
        sb.AppendLine("ЗАМЕЧАНИЯ:");
        foreach (var i in Issues) sb.AppendLine($"  • {i.Text.Replace('\n', ' ').TrimEnd('.')}. {i.Advice}");
        return sb.ToString();
    }

    private sealed record CimDiskDrive(int Index, string Model, long Size, string InterfaceType);

    private static List<CimDiskDrive> QueryDiskDrivesCimv2()
    {
        var list = new List<CimDiskDrive>();
        Query("SELECT Index, Model, Size, InterfaceType FROM Win32_DiskDrive", rows =>
        {
            foreach (var r in rows)
            {
                int idx = (int)L(r, "Index");
                string model = S(r, "Model");
                if (string.IsNullOrWhiteSpace(model)) model = $"Диск {idx}";
                list.Add(new CimDiskDrive(idx, model, L(r, "Size"), S(r, "InterfaceType")));
            }
        });
        return list.OrderBy(d => d.Index).ToList();
    }

    private static readonly Regex RxAssocId = new("DeviceID=\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RxDiskNum = new(@"PHYSICALDRIVE(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Maps uppercase drive letter ('C') to physical disk index (0, 1, ...) via root\cimv2 (no admin required).</summary>
    private static Dictionary<char, int> QueryDriveToDiskIndexCimv2()
    {
        var partToDisk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        Query("SELECT Antecedent, Dependent FROM Win32_DiskDriveToDiskPartition", rows =>
        {
            foreach (var r in rows)
            {
                var ant = S(r, "Antecedent");
                var dep = S(r, "Dependent");
                var dm = RxDiskNum.Match(ant);
                var pm = RxAssocId.Match(dep);
                if (dm.Success && pm.Success && int.TryParse(dm.Groups[1].Value, out int diskIdx))
                    partToDisk[pm.Groups[1].Value] = diskIdx;
            }
        });

        var map = new Dictionary<char, int>();
        if (partToDisk.Count == 0) return map;

        Query("SELECT Antecedent, Dependent FROM Win32_LogicalDiskToPartition", rows =>
        {
            foreach (var r in rows)
            {
                var ant = S(r, "Antecedent");
                var dep = S(r, "Dependent");
                var pm = RxAssocId.Match(ant);
                var lm = RxAssocId.Match(dep);
                if (pm.Success && lm.Success && partToDisk.TryGetValue(pm.Groups[1].Value, out int diskIdx))
                {
                    string logical = lm.Groups[1].Value;
                    if (logical.Length >= 1 && char.IsLetter(logical[0]))
                        map[char.ToUpperInvariant(logical[0])] = diskIdx;
                }
            }
        });
        return map;
    }

    /// <summary>Maps drive root ("C:\") to disk model via root\cimv2 (works without admin rights).</summary>
    public static Dictionary<string, string> QueryDriveDiskModels()
    {
        var drives = QueryDiskDrivesCimv2().ToDictionary(d => d.Index, d => d.Model);
        var letters = QueryDriveToDiskIndexCimv2();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in letters)
        {
            if (drives.TryGetValue(kv.Value, out string? model) && !string.IsNullOrWhiteSpace(model))
                map[$"{kv.Key}:\\"] = model;
        }
        return map;
    }

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY
    {
        public uint PropertyId;
        public uint QueryType;
        public byte AdditionalParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVICE_SEEK_PENALTY_DESCRIPTOR
    {
        public uint Version;
        public uint Size;
        [MarshalAs(UnmanagedType.U1)]
        public bool IncursSeekPenalty;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        ref STORAGE_PROPERTY_QUERY lpInBuffer, uint nInBufferSize,
        out DEVICE_SEEK_PENALTY_DESCRIPTOR lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    /// <summary>Returns false for SSD (no seek penalty), true for HDD (seek penalty), or null if unavailable. Works without admin.</summary>
    public static bool? TryDetectSeekPenalty(char driveLetter)
    {
        if (!char.IsLetter(driveLetter)) return null;
        try
        {
            using var handle = CreateFileW(
                $@"\\.\{char.ToUpperInvariant(driveLetter)}:",
                0,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);
            if (handle.IsInvalid) return null;

            var query = new STORAGE_PROPERTY_QUERY { PropertyId = 7 /* StorageDeviceSeekPenaltyProperty */, QueryType = 0 };
            if (!DeviceIoControl(
                    handle,
                    IOCTL_STORAGE_QUERY_PROPERTY,
                    ref query,
                    (uint)Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                    out var desc,
                    (uint)Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>(),
                    out uint returned,
                    IntPtr.Zero))
                return null;
            return ReadSeekPenalty(returned, desc.Version, desc.Size, desc.IncursSeekPenalty);
        }
        catch { return null; }
    }

    internal static bool? ReadSeekPenalty(uint returned, uint version, uint size, bool incursPenalty)
    {
        // В усечённом ответе отсутствующий флаг иначе выглядел бы как false (SSD).
        int minimum = Marshal.SizeOf<DEVICE_SEEK_PENALTY_DESCRIPTOR>();
        return version >= minimum && size >= version && returned >= size ? incursPenalty : null;
    }
}
