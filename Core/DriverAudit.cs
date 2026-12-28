// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Globalization;
using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Merno.Core;

public enum DriverFindingKind
{
    ActiveProtected,
    OldInactive,
    InactiveAltGpuVersion,
    OrphanFolder,
    InstallerLeftover
}

public sealed record ActiveDriverRecord(
    string DeviceName,
    string DeviceId,
    string DeviceClass,
    string DriverVersion,
    string DriverDate,
    string InfName,
    string ProviderName);

public sealed record NvidiaSmiGpu(
    string Name,
    string DriverVersion);

public sealed record DriverUninstallEntry(
    string DisplayName,
    string DisplayVersion,
    string Vendor,
    string RegistryKey);

public sealed class DriverAuditFinding
{
    public string Id { get; set; } = "";
    public DriverFindingKind Kind { get; set; }
    public string Vendor { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string OriginalInfName { get; set; } = "";
    public string? OemInf { get; set; }
    public string Version { get; set; } = "";
    public string MarketingVersion { get; set; } = "";
    public string Date { get; set; } = "";
    public long Bytes { get; set; }
    public string? RepositoryPath { get; set; }
    public bool IsProtected { get; set; }
    public bool IsSuperseded { get; set; }
    public string? SupersededByInf { get; set; }
    public bool IsNewerThanActiveGpu { get; set; }
    public string? Note { get; set; }
}

public sealed class DriverAuditReport
{
    public List<DriverAuditFinding> Findings { get; set; } = new();
    public List<ActiveDriverRecord> ActiveDevices { get; set; } = new();
    public List<NvidiaSmiGpu> NvidiaSmiGpus { get; set; } = new();
    public List<DriverUninstallEntry> UninstallEntries { get; set; } = new();
    public List<string> GpuMismatchWarnings { get; set; } = new();
    public List<string> ScanWarnings { get; set; } = new();
    public bool ActiveQuerySucceeded { get; set; }
    public bool IsAdmin { get; set; }
    public DateTime ScannedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// Read-only audit and safe targeted cleanup for residual/inactive DriverStore packages,
/// orphan FileRepository folders, and unpacked driver installer leftovers.
/// Primarily targets NVIDIA while remaining extensible to AMD, Intel, Realtek, and other vendors.
/// Never touches DXCache / GLCache shader caches and never invokes vendor UninstallString / NVI2.DLL.
/// </summary>
public static class DriverAudit
{
    private const string AdministratorsSid = "*S-1-5-32-544";
    private const long MinInstallerLeftoverBytes = 1L * 1024 * 1024;
    private const long MinInactiveStandaloneBytes = 10L * 1024 * 1024;

    private static readonly string FileRepositoryDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "System32", "DriverStore", "FileRepository");

    private static readonly string WindowsInfDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "INF");

    private static readonly Regex FileRepoInfPrefixRx = new(
        @"^(.+?\.inf)_(?:amd64|x86|arm64|ia64|neutral)_[0-9a-f]+$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DriverVerLineRx = new(
        @"^\s*DriverVer\s*=\s*[^,]+,\s*([0-9]+(?:\.[0-9]+){1,3})",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex ShortVersionRx = new(
        @"\b(\d{3}\.\d{2})\b",
        RegexOptions.Compiled);

    private static readonly Dictionary<string, string> KnownInfLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nv_dispi.inf"] = "NVIDIA Display Driver",
        ["nv_dispig.inf"] = "NVIDIA Display Driver (DCH)",
        ["nvlt.inf"] = "NVIDIA Laptop Display Driver",
        ["nvami.inf"] = "NVIDIA Display Driver (OEM)",
        ["nvhda.inf"] = "NVIDIA HD Audio",
        ["nvvad.inf"] = "NVIDIA Virtual Audio",
        ["nvppc.inf"] = "NVIDIA USB Type-C",
        ["nvpcf.inf"] = "NVIDIA Platform Controllers",
        ["nvraid.inf"] = "NVIDIA RAID Controller",
        ["nvrtxvad.inf"] = "NVIDIA Broadcast / RTX Audio",
        ["nvvhci.inf"] = "NVIDIA Virtual Host Controller"
    };

    private static readonly HashSet<string> NvidiaDisplayInfNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "nv_dispi.inf", "nv_dispig.inf", "nvlt.inf", "nvami.inf", "nvdm.inf", "nvac.inf",
        "nvbl.inf", "nvcv.inf", "nvgb.inf", "nvgw.inf", "nvhm.inf", "nviv.inf", "nvle.inf",
        "nvlo.inf", "nvmi.inf", "nvsz.inf", "nvtf.inf", "nvts.inf"
    };

    private static readonly HashSet<string> ExcludedShaderCacheDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "DXCache", "GLCache", "NV_Cache", "VkCache", "D3DSCache", "ShaderCache", "GrShaderCache"
    };

    private static readonly string[] AllowedInstallerRoots =
    {
        @"C:\NVIDIA\DisplayDriver",
        @"C:\ProgramData\NVIDIA Corporation\Downloader",
        @"C:\ProgramData\NVIDIA Corporation\NVIDIA app\UpdateFramework\ota-artifacts",
        @"C:\AMD"
    };

    public static bool IsCurrentProcessAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Runs a strictly read-only audit of DriverStore, active devices, nvidia-smi, orphans, and installer leftovers.</summary>
    public static DriverAuditReport Scan(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var report = new DriverAuditReport
        {
            IsAdmin = IsCurrentProcessAdmin(),
            ScannedAt = DateTime.Now
        };

        // 1. Query active signed drivers via Win32_PnPSignedDriver.
        var (wmiOk, activeDevices, activeOemInfs) = QueryActiveDrivers();
        report.ActiveQuerySucceeded = wmiOk;
        report.ActiveDevices = activeDevices;
        if (!wmiOk)
        {
            report.ScanWarnings.Add("Не удалось получить список активных драйверов через WMI — удаление пакетов DriverStore заблокировано для безопасности.");
        }

        ct.ThrowIfCancellationRequested();

        // 2. Cross-check NVIDIA active driver via nvidia-smi if available.
        report.NvidiaSmiGpus = QueryNvidiaSmi();

        // 3. Read Uninstall registry entries for GPU drivers to spot version drift.
        report.UninstallEntries = QueryGpuUninstallEntries();

        ct.ThrowIfCancellationRequested();

        // 4. Enumerate staged third-party oem*.inf packages via pnputil (handles EN/RU and OEM866).
        var stagedPackages = Drivers.DriverStorePackagesOrNull();
        if (stagedPackages == null)
        {
            report.ScanWarnings.Add("Не удалось получить список пакетов DriverStore через pnputil.");
            stagedPackages = new List<DriverInfo>();
        }

        // 5. Index FileRepository directories by original INF prefix.
        var repoFoldersByPrefix = IndexFileRepositoryFolders(out var allRepoFolders);

        // 6. Map each staged oem*.inf to its exact FileRepository directory and real byte size.
        var matchedRepoPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packageRepoMap = MapPackagesToRepoFolders(stagedPackages, repoFoldersByPrefix, matchedRepoPaths, ct);

        // 7. Determine superseded duplicates using existing conservative Drivers.AnalyzePackages logic.
        var packageStatuses = Drivers.AnalyzePackages(stagedPackages, activeOemInfs);
        var statusByInf = packageStatuses.ToDictionary(
            s => s.Driver.Inf.Trim().ToLowerInvariant(),
            s => s,
            StringComparer.OrdinalIgnoreCase);

        // 8. Identify active GPU versions per vendor (NVIDIA via nvidia-smi first, fallback to WMI).
        var activeGpuByVendor = BuildActiveGpuVersions(activeDevices, report.NvidiaSmiGpus);

        // 9. Classify staged oem*.inf packages.
        var activeFindings = new List<DriverAuditFinding>();
        var inactiveFindings = new List<DriverAuditFinding>();

        foreach (var pkg in stagedPackages)
        {
            ct.ThrowIfCancellationRequested();
            if (!Drivers.IsOemInf(pkg.Inf)) continue;

            string inf = pkg.Inf.Trim().ToLowerInvariant();
            string vendor = DetectVendor(pkg.Provider, pkg.Device, pkg.Class);
            string origInf = LooksLikeInfFileName(pkg.Device) ? pkg.Device.Trim().ToLowerInvariant() : "";
            string displayName = FormatPackageDisplayName(pkg, origInf, vendor);
            string marketingVer = NormalizeMarketingVersion(vendor, pkg.Version);

            bool isActive = !wmiOk || activeOemInfs.Contains(inf);
            statusByInf.TryGetValue(inf, out var pkgStatus);
            bool isSuperseded = !isActive && (pkgStatus?.IsSuperseded ?? false);

            packageRepoMap.TryGetValue(inf, out var repoInfo);
            long sizeBytes = repoInfo.Bytes;
            string? repoPath = repoInfo.Path;

            bool isGpuPackage = IsGpuDisplayPackage(pkg.Class, origInf, pkg.Device, vendor);
            bool isTrackedVendor = IsKnownFocusVendor(vendor) || IsKnownHelperInf(origInf);

            if (isActive)
            {
                // Always show active GPU and NVIDIA/key vendor packages so the user clearly sees what is protected.
                if (isGpuPackage || string.Equals(vendor, "NVIDIA", StringComparison.OrdinalIgnoreCase))
                {
                    activeFindings.Add(new DriverAuditFinding
                    {
                        Id = $"drv-act-{inf}",
                        Kind = DriverFindingKind.ActiveProtected,
                        Vendor = vendor,
                        DisplayName = displayName,
                        OriginalInfName = origInf,
                        OemInf = inf,
                        Version = pkg.Version,
                        MarketingVersion = marketingVer,
                        Date = pkg.Date,
                        Bytes = sizeBytes,
                        RepositoryPath = repoPath,
                        IsProtected = true,
                        Note = "Используется активным устройством — защищён от удаления."
                    });
                }
                continue;
            }

            // Inactive package.
            bool isNewerThanActiveGpu = false;
            string? mismatchNote = null;

            if (isGpuPackage && activeGpuByVendor.TryGetValue(vendor, out var activeGpu))
            {
                int cmp = CompareVersionLike(pkg.Version, activeGpu.DriverVersion, vendor);
                if (cmp > 0)
                {
                    isNewerThanActiveGpu = true;
                    string activeLabel = FormatShortVersion(vendor, activeGpu.DriverVersion);
                    string altLabel = string.IsNullOrEmpty(marketingVer) ? pkg.Version : marketingVer;
                    mismatchNote = $"Активен {activeLabel}"
                        + (string.IsNullOrEmpty(activeGpu.InfName) ? "" : $" ({activeGpu.InfName})")
                        + $", а {altLabel} ({inf}) установлен в DriverStore, но не используется видеокартой.";
                    report.GpuMismatchWarnings.Add(
                        $"Рассинхрон драйвера {vendor}: активен {activeLabel}"
                        + (string.IsNullOrEmpty(activeGpu.InfName) ? "" : $" ({activeGpu.InfName})")
                        + $", а более новая версия {altLabel} ({inf}) не используется видеокартой. Вы можете удалить неактивный пакет или выполнить чистую переустановку новой версии.");
                }
                else
                {
                    string activeLabel = FormatShortVersion(vendor, activeGpu.DriverVersion);
                    mismatchNote = $"Неактивная версия GPU (сейчас активна {activeLabel}).";
                }

                inactiveFindings.Add(new DriverAuditFinding
                {
                    Id = $"drv-alt-{inf}",
                    Kind = DriverFindingKind.InactiveAltGpuVersion,
                    Vendor = vendor,
                    DisplayName = displayName,
                    OriginalInfName = origInf,
                    OemInf = inf,
                    Version = pkg.Version,
                    MarketingVersion = marketingVer,
                    Date = pkg.Date,
                    Bytes = sizeBytes,
                    RepositoryPath = repoPath,
                    IsProtected = false,
                    IsSuperseded = isSuperseded,
                    SupersededByInf = pkgStatus?.SupersededByInf,
                    IsNewerThanActiveGpu = isNewerThanActiveGpu,
                    Note = mismatchNote
                });
                continue;
            }

            // Show inactive packages that are superseded, belong to focus vendors (NVIDIA audio/service/etc.), or are notably large.
            if (isSuperseded || isTrackedVendor || sizeBytes >= MinInactiveStandaloneBytes)
            {
                inactiveFindings.Add(new DriverAuditFinding
                {
                    Id = $"drv-old-{inf}",
                    Kind = DriverFindingKind.OldInactive,
                    Vendor = vendor,
                    DisplayName = displayName,
                    OriginalInfName = origInf,
                    OemInf = inf,
                    Version = pkg.Version,
                    MarketingVersion = marketingVer,
                    Date = pkg.Date,
                    Bytes = sizeBytes,
                    RepositoryPath = repoPath,
                    IsProtected = false,
                    IsSuperseded = isSuperseded,
                    SupersededByInf = pkgStatus?.SupersededByInf,
                    Note = isSuperseded && !string.IsNullOrEmpty(pkgStatus?.SupersededByInf)
                        ? $"Устаревший дубль (актуальный пакет: {pkgStatus.SupersededByInf})."
                        : "Не привязан ни к одному активному устройству."
                });
            }
        }

        // 10. Detect Uninstall registry vs active GPU version mismatches.
        foreach (var entry in report.UninstallEntries)
        {
            if (!activeGpuByVendor.TryGetValue(entry.Vendor, out var activeGpu))
                continue;

            string activeShort = FormatShortVersion(entry.Vendor, activeGpu.DriverVersion);
            string regShort = ExtractRegistryShortVersion(entry.Vendor, entry.DisplayVersion, entry.DisplayName);
            if (string.IsNullOrEmpty(activeShort) || string.IsNullOrEmpty(regShort))
                continue;

            if (!string.Equals(activeShort, regShort, StringComparison.OrdinalIgnoreCase))
            {
                string msg = $"В «Установленных программах» числится {entry.DisplayName} ({regShort}), но видеокарта работает на {activeShort}"
                    + (string.IsNullOrEmpty(activeGpu.InfName) ? "." : $" ({activeGpu.InfName}).");
                if (!report.GpuMismatchWarnings.Any(w => w.Contains(regShort, StringComparison.OrdinalIgnoreCase) && w.Contains(activeShort, StringComparison.OrdinalIgnoreCase)))
                    report.GpuMismatchWarnings.Add(msg);
            }
        }

        // 11. Detect orphan folders in FileRepository (no .inf file inside, non-empty, not matched to any oem*.inf).
        foreach (var folderPath in allRepoFolders)
        {
            ct.ThrowIfCancellationRequested();
            if (matchedRepoPaths.Contains(folderPath))
                continue;

            if (ContainsAnyInfAtRoot(folderPath))
                continue;

            long sizeBytes = MeasureDirectoryBytes(folderPath, ct);
            if (sizeBytes <= 0)
                continue;

            string folderName = Path.GetFileName(folderPath);
            string origInf = ExtractOriginalInfPrefix(folderName) ?? folderName;
            string vendor = DetectVendorFromPrefix(origInf);

            inactiveFindings.Add(new DriverAuditFinding
            {
                Id = $"drv-orph-{folderName}",
                Kind = DriverFindingKind.OrphanFolder,
                Vendor = vendor,
                DisplayName = FormatOrphanDisplayName(folderName, origInf, vendor),
                OriginalInfName = origInf,
                OemInf = null,
                Version = "",
                MarketingVersion = "",
                Date = "",
                Bytes = sizeBytes,
                RepositoryPath = folderPath,
                IsProtected = false,
                Note = "В папке нет .inf-файла и она не видна в pnputil — остаток от старого обновления."
            });
        }

        // 12. Detect leftover unpacked installers (NVIDIA DisplayDriver, Downloader, OTA artifacts, AMD unpacked installers).
        foreach (var leftover in ScanInstallerLeftovers(ct))
        {
            inactiveFindings.Add(leftover);
        }

        // Sort: warnings/newer alt GPU first, then larger removable items, then protected active packages.
        report.Findings = inactiveFindings
            .OrderBy(f => f.Kind switch
            {
                DriverFindingKind.InactiveAltGpuVersion => f.IsNewerThanActiveGpu ? 0 : 1,
                DriverFindingKind.OrphanFolder => 2,
                DriverFindingKind.OldInactive => 3,
                DriverFindingKind.InstallerLeftover => 4,
                _ => 5
            })
            .ThenByDescending(f => f.Bytes)
            .Concat(activeFindings.OrderBy(f => f.Vendor, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.DisplayName, StringComparer.OrdinalIgnoreCase))
            .ToList();

        return report;
    }

    /// <summary>
    /// Safely removes a single inactive third-party oem*.inf package via `pnputil /delete-driver &lt;oemX.inf&gt; /uninstall`.
    /// Never uses UninstallString or NVI2.DLL, and re-verifies active bindings right before deletion.
    /// </summary>
    public static (bool Ok, string Message) DeleteDriverPackage(string? oemInf)
    {
        if (!IsCurrentProcessAdmin())
            return (false, "Для удаления пакетов драйверов нужны права администратора.");

        if (!Drivers.IsOemInf(oemInf))
            return (false, $"Некорректное имя пакета драйвера: {oemInf}");

        string inf = oemInf!.Trim().ToLowerInvariant();

        // Mandatory re-check right before deletion: never delete an active driver.
        var (wmiOk, _, activeInfs) = QueryActiveDrivers();
        if (!wmiOk)
            return (false, $"Не удалось повторно проверить активные драйверы — удаление {inf} отменено.");

        if (activeInfs.Contains(inf))
            return (false, $"Пакет {inf} сейчас используется активным устройством — удаление заблокировано.");

        Log.Write($"Smart Audit: удаляю неактивный пакет драйвера {inf} (pnputil /delete-driver {inf} /uninstall)");
        var (code, output) = Sh.Run(Sh.Sys32("pnputil.exe"), $"/delete-driver {inf} /uninstall", 180_000);
        if (code == 0 || code == 3010)
        {
            string rebootNote = code == 3010 ? " (может потребоваться перезагрузка)" : "";
            Log.Ok($"Smart Audit: пакет драйвера удалён: {inf} (код {code})");
            return (true, $"Удалён пакет {inf}{rebootNote}.");
        }

        string details = (output ?? "").Trim();
        Log.Warn($"Smart Audit: не удалось удалить {inf} (код {code}): {details}");
        return (false, $"Не удалось удалить пакет {inf} (код {code}). Подробности записаны в журнал.");
    }

    /// <summary>
    /// Safely removes an orphan folder inside DriverStore\FileRepository that contains no .inf file,
    /// using takeown and icacls with the universal Administrators SID (*S-1-5-32-544).
    /// </summary>
    public static (bool Ok, string Message) DeleteOrphanFolder(string? folderPath)
    {
        if (!IsCurrentProcessAdmin())
            return (false, "Для удаления папок-сирот из FileRepository нужны права администратора.");

        if (string.IsNullOrWhiteSpace(folderPath))
            return (false, "Путь к папке-сироте не указан.");

        string full;
        try { full = Path.GetFullPath(folderPath).TrimEnd('\\'); }
        catch { return (false, "Некорректный путь к папке-сироте."); }

        if (!IsDirectChildOf(full, FileRepositoryDir))
            return (false, "Удаление разрешено только для прямых подпапок DriverStore\\FileRepository.");

        if (!Directory.Exists(full))
            return (true, $"Папка уже отсутствует: {Path.GetFileName(full)}.");

        if (!SafeFs.IsLocalNoLinks(full) || !SafeFs.HasNoReparsePoints(full))
            return (false, "Папка содержит символьную ссылку — удаление заблокировано.");

        // Re-check right before deletion: never touch a folder containing an .inf file.
        if (ContainsAnyInfAtRoot(full))
            return (false, $"В папке {Path.GetFileName(full)} обнаружен .inf-файл — удаление заблокировано.");

        string name = Path.GetFileName(full);
        Log.Write($"Smart Audit: удаляю папку-сироту {full}");

        // Grant ownership and full control to Administrators using universal SID (*S-1-5-32-544).
        var (ownCode, ownOut) = Sh.Run(Sh.Sys32("takeown.exe"), $"/F \"{full}\" /A /R /D Y", 60_000);
        if (ownCode != 0)
            Log.Warn($"takeown для {name} вернул код {ownCode}: {ownOut.Trim()}");

        var (aclCode, aclOut) = Sh.Run(Sh.Sys32("icacls.exe"), $"\"{full}\" /grant {AdministratorsSid}:(OI)(CI)F /T /C", 60_000);
        if (aclCode != 0)
            Log.Warn($"icacls для {name} вернул код {aclCode}: {aclOut.Trim()}");

        try
        {
            ClearAttributesRecursive(full);
            Directory.Delete(full, recursive: true);
            Log.Ok($"Smart Audit: папка-сирота удалена: {name}");
            return (true, $"Удалена папка-сирота {name}.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Smart Audit: не удалось удалить папку-сироту {name}: {ex.Message}");
            return (false, $"Не удалось удалить папку-сироту {name}: {ex.Message}");
        }
    }

    /// <summary>Safely deletes an unpacked driver installer leftover inside allowed vendor roots.</summary>
    public static (bool Ok, string Message) DeleteInstallerLeftover(string? path)
    {
        if (!IsCurrentProcessAdmin())
            return (false, "Для удаления остатков установщиков нужны права администратора.");

        if (string.IsNullOrWhiteSpace(path))
            return (false, "Путь к остатку установщика не указан.");

        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return (false, "Некорректный путь к остатку установщика."); }

        if (!IsInsideAllowedInstallerRoot(full))
            return (false, "Путь не относится к разрешённым папкам установщиков драйверов.");

        string leaf = Path.GetFileName(full);
        if (ExcludedShaderCacheDirNames.Contains(leaf))
            return (false, "Кэш шейдеров не удаляется вместе с драйверами.");

        if (!File.Exists(full) && !Directory.Exists(full))
            return (true, $"Остаток уже отсутствует: {leaf}.");

        if (!SafeFs.IsLocalNoLinks(full) || !SafeFs.HasNoReparsePoints(full))
            return (false, "Путь содержит символьную ссылку — удаление заблокировано.");

        try
        {
            if (Directory.Exists(full))
            {
                ClearAttributesRecursive(full);
                Directory.Delete(full, recursive: true);
            }
            else
            {
                File.SetAttributes(full, FileAttributes.Normal);
                File.Delete(full);
            }
            Log.Ok($"Smart Audit: удалён остаток установщика: {full}");
            return (true, $"Удалён остаток установщика {leaf}.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Smart Audit: не удалось удалить остаток установщика {full}: {ex.Message}");
            return (false, $"Не удалось удалить {leaf}: {ex.Message}");
        }
    }

    /// <summary>
    /// Converts Windows WDDM 4-part NVIDIA driver versions (e.g. "32.0.15.8194")
    /// to marketing format ("581.94"). Returns empty string for non-matching versions.
    /// </summary>
    internal static string NormalizeNvidiaMarketingVersion(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
            return "";

        string trimmed = rawVersion.Trim();
        var shortMatch = Regex.Match(trimmed, @"^(\d{3}\.\d{2})$");
        if (shortMatch.Success)
            return shortMatch.Groups[1].Value;

        if (!Drivers.TryParseDriverVersion(trimmed, out var v))
            return "";

        if (v.Major < 20)
            return "";

        int branchDigit = v.Build % 10;
        string revPadded = v.Revision.ToString("D4", CultureInfo.InvariantCulture);
        if (revPadded.Length > 4)
            return "";

        return $"{branchDigit}{revPadded[..2]}.{revPadded[2..]}";
    }

    internal static (bool Ok, List<ActiveDriverRecord> Devices, HashSet<string> ActiveOemInfs) QueryActiveDrivers()
    {
        var devices = new List<ActiveDriverRecord>();
        var oemInfs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool ok = Wmi.TryQuery(
            "SELECT DeviceName, DeviceID, DeviceClass, DriverVersion, DriverDate, InfName, DriverProviderName FROM Win32_PnPSignedDriver WHERE InfName IS NOT NULL",
            row =>
            {
                string inf = Wmi.Str(row, "InfName").Trim();
                if (inf.Length == 0) return;

                if (Drivers.IsOemInf(inf))
                    oemInfs.Add(inf.ToLowerInvariant());

                var dt = Wmi.Date(row, "DriverDate");
                devices.Add(new ActiveDriverRecord(
                    Wmi.Str(row, "DeviceName"),
                    Wmi.Str(row, "DeviceID"),
                    Wmi.Str(row, "DeviceClass"),
                    Wmi.Str(row, "DriverVersion"),
                    dt.HasValue ? dt.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "",
                    inf.ToLowerInvariant(),
                    Wmi.Str(row, "DriverProviderName")));
            });

        return (ok, devices, oemInfs);
    }

    internal static List<NvidiaSmiGpu> QueryNvidiaSmi()
    {
        var gpus = new List<NvidiaSmiGpu>();
        string[] candidates =
        {
            Sh.Sys32("nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")
        };

        string? exe = candidates.FirstOrDefault(File.Exists);
        if (exe == null)
            return gpus;

        try
        {
            var (code, output) = Sh.Run(exe, "--query-gpu=name,driver_version --format=csv,noheader", 10_000);
            if (code != 0 || string.IsNullOrWhiteSpace(output))
                return gpus;

            foreach (var raw in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                int comma = line.LastIndexOf(',');
                if (comma <= 0 || comma >= line.Length - 1) continue;
                string name = line[..comma].Trim();
                string ver = line[(comma + 1)..].Trim();
                if (name.Length > 0 && ver.Length > 0)
                    gpus.Add(new NvidiaSmiGpu(name, ver));
            }
        }
        catch (Exception ex)
        {
            Log.Skip("nvidia-smi: " + ex.Message);
        }

        return gpus;
    }

    internal static List<DriverUninstallEntry> QueryGpuUninstallEntries()
    {
        var result = new List<DriverUninstallEntry>();
        var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };
        const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        foreach (var view in views)
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var root = hklm.OpenSubKey(uninstallPath);
                if (root == null) continue;

                foreach (var subName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = root.OpenSubKey(subName);
                        if (sub == null) continue;

                        string displayName = (sub.GetValue("DisplayName") as string)?.Trim() ?? "";
                        string displayVersion = (sub.GetValue("DisplayVersion") as string)?.Trim() ?? "";
                        if (displayName.Length == 0) continue;

                        string vendor = MatchGpuUninstallVendor(displayName);
                        if (vendor.Length == 0) continue;

                        result.Add(new DriverUninstallEntry(displayName, displayVersion, vendor, subName));
                    }
                    catch { }
                }
            }
            catch { }
        }

        return result;
    }

    private static string MatchGpuUninstallVendor(string displayName)
    {
        if (displayName.Contains("NVIDIA Graphics Driver", StringComparison.OrdinalIgnoreCase)
            || displayName.Contains("Графический драйвер NVIDIA", StringComparison.OrdinalIgnoreCase))
            return "NVIDIA";

        if (displayName.Contains("AMD Software", StringComparison.OrdinalIgnoreCase)
            && !displayName.Contains("Install Manager", StringComparison.OrdinalIgnoreCase))
            return "AMD";

        if (displayName.Contains("Intel Graphics Driver", StringComparison.OrdinalIgnoreCase)
            || displayName.Contains("Intel Arc", StringComparison.OrdinalIgnoreCase))
            return "Intel";

        return "";
    }

    private static Dictionary<string, (string DriverVersion, string InfName)> BuildActiveGpuVersions(
        IReadOnlyList<ActiveDriverRecord> activeDevices,
        IReadOnlyList<NvidiaSmiGpu> nvidiaSmiGpus)
    {
        var map = new Dictionary<string, (string DriverVersion, string InfName)>(StringComparer.OrdinalIgnoreCase);

        foreach (var dev in activeDevices)
        {
            if (!string.Equals(dev.DeviceClass, "DISPLAY", StringComparison.OrdinalIgnoreCase))
                continue;

            string vendor = DetectVendor(dev.ProviderName, dev.DeviceName, dev.DeviceClass);
            if (string.IsNullOrEmpty(vendor)) continue;

            if (!map.ContainsKey(vendor) && !string.IsNullOrWhiteSpace(dev.DriverVersion))
                map[vendor] = (dev.DriverVersion.Trim(), dev.InfName);
        }

        // For NVIDIA, prefer nvidia-smi reported driver_version while preserving WMI InfName.
        if (nvidiaSmiGpus.Count > 0)
        {
            string smiVer = nvidiaSmiGpus[0].DriverVersion;
            string existingInf = map.TryGetValue("NVIDIA", out var existing) ? existing.InfName : "";
            map["NVIDIA"] = (smiVer, existingInf);
        }

        return map;
    }

    private static Dictionary<string, List<string>> IndexFileRepositoryFolders(out List<string> allFolders)
    {
        var index = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        allFolders = new List<string>();

        if (!Directory.Exists(FileRepositoryDir))
            return index;

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(FileRepositoryDir, "*", opts))
            {
                allFolders.Add(dir);
                string name = Path.GetFileName(dir);
                string? prefix = ExtractOriginalInfPrefix(name);
                if (string.IsNullOrEmpty(prefix)) continue;

                if (!index.TryGetValue(prefix, out var list))
                {
                    list = new List<string>();
                    index[prefix] = list;
                }
                list.Add(dir);
            }
        }
        catch (Exception ex)
        {
            Log.Skip("FileRepository index: " + ex.Message);
        }

        return index;
    }

    private static Dictionary<string, (string Path, long Bytes)> MapPackagesToRepoFolders(
        IReadOnlyList<DriverInfo> packages,
        IReadOnlyDictionary<string, List<string>> repoFoldersByPrefix,
        HashSet<string> matchedRepoPaths,
        CancellationToken ct)
    {
        var map = new Dictionary<string, (string Path, long Bytes)>(StringComparer.OrdinalIgnoreCase);

        foreach (var pkg in packages)
        {
            ct.ThrowIfCancellationRequested();
            if (!Drivers.IsOemInf(pkg.Inf)) continue;

            string inf = pkg.Inf.Trim().ToLowerInvariant();
            string origInf = LooksLikeInfFileName(pkg.Device) ? pkg.Device.Trim().ToLowerInvariant() : "";
            if (origInf.Length == 0) continue;

            if (!repoFoldersByPrefix.TryGetValue(origInf, out var candidates) || candidates.Count == 0)
                continue;

            string? chosen = null;
            if (candidates.Count == 1)
            {
                chosen = candidates[0];
            }
            else
            {
                // Disambiguate multiple FileRepository folders sharing the same INF prefix by hash, then DriverVer.
                string oemInfPath = Path.Combine(WindowsInfDir, inf);
                string? oemHash = TryComputeFileHash(oemInfPath);

                foreach (var dir in candidates)
                {
                    string candidateInf = Path.Combine(dir, origInf);
                    if (!File.Exists(candidateInf)) continue;

                    if (oemHash != null)
                    {
                        string? candHash = TryComputeFileHash(candidateInf);
                        if (string.Equals(oemHash, candHash, StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = dir;
                            break;
                        }
                    }

                    if (chosen == null && !string.IsNullOrWhiteSpace(pkg.Version))
                    {
                        string? candVer = TryReadInfDriverVersion(candidateInf);
                        if (!string.IsNullOrWhiteSpace(candVer) &&
                            string.Equals(candVer, pkg.Version.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = dir;
                        }
                    }
                }
            }

            if (chosen != null)
            {
                matchedRepoPaths.Add(chosen);
                long bytes = MeasureDirectoryBytes(chosen, ct);
                map[inf] = (chosen, bytes);
            }
        }

        return map;
    }

    private static List<DriverAuditFinding> ScanInstallerLeftovers(CancellationToken ct)
    {
        var list = new List<DriverAuditFinding>();

        // C:\NVIDIA\DisplayDriver\*
        ScanSubfoldersAsLeftovers(@"C:\NVIDIA\DisplayDriver", "NVIDIA", "Распакованный установщик NVIDIA", list, ct);

        // C:\ProgramData\NVIDIA Corporation\Downloader\*
        ScanSubfoldersAsLeftovers(@"C:\ProgramData\NVIDIA Corporation\Downloader", "NVIDIA", "Кэш установщика NVIDIA", list, ct);

        // C:\ProgramData\NVIDIA Corporation\NVIDIA app\UpdateFramework\ota-artifacts\*
        ScanSubfoldersAsLeftovers(
            @"C:\ProgramData\NVIDIA Corporation\NVIDIA app\UpdateFramework\ota-artifacts",
            "NVIDIA",
            "Артефакт обновления NVIDIA App",
            list,
            ct);

        // Extensible: unpacked AMD Adrenalin installer folders inside C:\AMD (only if Setup.exe + Packages\Drivers exist).
        const string amdRoot = @"C:\AMD";
        if (Directory.Exists(amdRoot) && SafeFs.IsLocalNoLinks(amdRoot))
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(amdRoot, "*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    string leaf = Path.GetFileName(dir);
                    if (ExcludedShaderCacheDirNames.Contains(leaf)) continue;

                    bool hasInstallerMarkers = File.Exists(Path.Combine(dir, "Setup.exe"))
                        && Directory.Exists(Path.Combine(dir, "Packages", "Drivers"));
                    if (!hasInstallerMarkers) continue;

                    long bytes = MeasureDirectoryBytes(dir, ct);
                    if (bytes < MinInstallerLeftoverBytes) continue;

                    list.Add(new DriverAuditFinding
                    {
                        Id = $"drv-inst-amd-{leaf}",
                        Kind = DriverFindingKind.InstallerLeftover,
                        Vendor = "AMD",
                        DisplayName = $"Распакованный установщик AMD: {leaf}",
                        Bytes = bytes,
                        RepositoryPath = dir,
                        IsProtected = false,
                        Note = "Временные файлы распакованного установщика драйвера AMD."
                    });
                }
            }
            catch { }
        }

        return list;
    }

    private static void ScanSubfoldersAsLeftovers(
        string rootDir,
        string vendor,
        string labelPrefix,
        List<DriverAuditFinding> output,
        CancellationToken ct)
    {
        if (!Directory.Exists(rootDir) || !SafeFs.IsLocalNoLinks(rootDir))
            return;

        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(rootDir, "*", opts))
            {
                ct.ThrowIfCancellationRequested();
                string leaf = Path.GetFileName(dir);
                if (ExcludedShaderCacheDirNames.Contains(leaf)) continue;

                long bytes = MeasureDirectoryBytes(dir, ct);
                if (bytes < MinInstallerLeftoverBytes) continue;

                output.Add(new DriverAuditFinding
                {
                    Id = $"drv-inst-{vendor.ToLowerInvariant()}-{Math.Abs(dir.GetHashCode(StringComparison.OrdinalIgnoreCase))}",
                    Kind = DriverFindingKind.InstallerLeftover,
                    Vendor = vendor,
                    DisplayName = $"{labelPrefix}: {leaf}",
                    Bytes = bytes,
                    RepositoryPath = dir,
                    IsProtected = false,
                    Note = "Остаток распакованного установщика — на работу установленного драйвера не влияет."
                });
            }

            foreach (var file in Directory.EnumerateFiles(rootDir, "*", opts))
            {
                ct.ThrowIfCancellationRequested();
                long bytes;
                try { bytes = new FileInfo(file).Length; }
                catch { continue; }
                if (bytes < MinInstallerLeftoverBytes) continue;

                string leaf = Path.GetFileName(file);
                output.Add(new DriverAuditFinding
                {
                    Id = $"drv-instf-{vendor.ToLowerInvariant()}-{Math.Abs(file.GetHashCode(StringComparison.OrdinalIgnoreCase))}",
                    Kind = DriverFindingKind.InstallerLeftover,
                    Vendor = vendor,
                    DisplayName = $"{labelPrefix}: {leaf}",
                    Bytes = bytes,
                    RepositoryPath = file,
                    IsProtected = false,
                    Note = "Временный файл установщика — на работу установленного драйвера не влияет."
                });
            }
        }
        catch { }
    }

    private static string? ExtractOriginalInfPrefix(string folderName)
    {
        var m = FileRepoInfPrefixRx.Match(folderName);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    private static bool LooksLikeInfFileName(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().EndsWith(".inf", StringComparison.OrdinalIgnoreCase);

    private static string DetectVendor(string? provider, string? deviceOrInf, string? cls)
    {
        string nice = Drivers.NiceVendor(provider ?? "");
        if (nice.Length > 0) return nice;

        string hay = $"{provider} {deviceOrInf}".ToLowerInvariant();
        if (hay.Contains("nvidia") || hay.StartsWith("nv")) return "NVIDIA";
        if (hay.Contains("amd") || hay.Contains("advanced micro") || hay.Contains("ati")) return "AMD";
        if (hay.Contains("intel") || hay.Contains("igdlh") || hay.Contains("iigd")) return "Intel";
        if (hay.Contains("realtek") || hay.Contains("rtk")) return "Realtek";
        return provider?.Trim() ?? "";
    }

    private static string DetectVendorFromPrefix(string prefix)
    {
        string p = prefix.ToLowerInvariant();
        if (p.StartsWith("nv")) return "NVIDIA";
        if (p.StartsWith("amd") || p.StartsWith("ati") || p.StartsWith("u0")) return "AMD";
        if (p.StartsWith("iigd") || p.StartsWith("igdlh") || p.StartsWith("intc")) return "Intel";
        if (p.StartsWith("rtk") || p.StartsWith("hdxg") || p.StartsWith("rt64")) return "Realtek";
        return "";
    }

    private static bool IsKnownFocusVendor(string vendor) =>
        vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase)
        || vendor.Equals("AMD", StringComparison.OrdinalIgnoreCase)
        || vendor.Equals("Intel", StringComparison.OrdinalIgnoreCase)
        || vendor.Equals("Realtek", StringComparison.OrdinalIgnoreCase);

    private static bool IsKnownHelperInf(string origInf) =>
        !string.IsNullOrEmpty(origInf) && KnownInfLabels.ContainsKey(origInf);

    private static bool IsGpuDisplayPackage(string? cls, string origInf, string? device, string vendor)
    {
        if (string.Equals(cls, "Display", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(origInf) && NvidiaDisplayInfNames.Contains(origInf))
            return true;

        if (vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase)
            && origInf.StartsWith("nv", StringComparison.OrdinalIgnoreCase)
            && origInf.Contains("disp", StringComparison.OrdinalIgnoreCase))
            return true;

        if (vendor.Equals("AMD", StringComparison.OrdinalIgnoreCase)
            && (origInf.StartsWith("u0", StringComparison.OrdinalIgnoreCase) || origInf.Contains("amdkmdag", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (vendor.Equals("Intel", StringComparison.OrdinalIgnoreCase)
            && (origInf.StartsWith("iigd", StringComparison.OrdinalIgnoreCase) || origInf.StartsWith("igdlh", StringComparison.OrdinalIgnoreCase)))
            return true;

        return false;
    }

    private static string FormatPackageDisplayName(DriverInfo pkg, string origInf, string vendor)
    {
        if (!string.IsNullOrEmpty(origInf) && KnownInfLabels.TryGetValue(origInf, out var known))
            return $"{known} ({origInf})";

        string baseName = !string.IsNullOrWhiteSpace(origInf)
            ? origInf
            : (!string.IsNullOrWhiteSpace(pkg.Device) ? pkg.Device : pkg.Inf);

        return !string.IsNullOrWhiteSpace(vendor) && !baseName.Contains(vendor, StringComparison.OrdinalIgnoreCase)
            ? $"{vendor}: {baseName}"
            : baseName;
    }

    private static string FormatOrphanDisplayName(string folderName, string origInf, string vendor)
    {
        if (KnownInfLabels.TryGetValue(origInf, out var known))
            return $"Папка-сирота: {known}";

        return !string.IsNullOrWhiteSpace(vendor)
            ? $"Папка-сирота ({vendor}): {origInf}"
            : $"Папка-сирота: {folderName}";
    }

    private static string NormalizeMarketingVersion(string vendor, string? rawVersion) =>
        vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase)
            ? NormalizeNvidiaMarketingVersion(rawVersion)
            : "";

    private static string FormatShortVersion(string vendor, string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion)) return "";
        if (vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            string m = NormalizeNvidiaMarketingVersion(rawVersion);
            if (!string.IsNullOrEmpty(m)) return m;
        }
        return rawVersion.Trim();
    }

    private static string ExtractRegistryShortVersion(string vendor, string displayVersion, string displayName)
    {
        if (!string.IsNullOrWhiteSpace(displayVersion))
        {
            string s = FormatShortVersion(vendor, displayVersion);
            if (!string.IsNullOrEmpty(s)) return s;
        }

        var match = ShortVersionRx.Match(displayName);
        return match.Success ? match.Groups[1].Value : "";
    }

    private static int CompareVersionLike(string a, string b, string vendor)
    {
        if (vendor.Equals("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            string na = NormalizeNvidiaMarketingVersion(a);
            string nb = NormalizeNvidiaMarketingVersion(b);
            if (double.TryParse(na, NumberStyles.Float, CultureInfo.InvariantCulture, out double da)
                && double.TryParse(nb, NumberStyles.Float, CultureInfo.InvariantCulture, out double db))
            {
                return da.CompareTo(db);
            }
        }

        if (Drivers.TryParseDriverVersion(a, out var va) && Drivers.TryParseDriverVersion(b, out var vb))
            return va.CompareTo(vb);

        return 0;
    }

    private static bool ContainsAnyInfAtRoot(string dirPath)
    {
        try
        {
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true
            };
            return Directory.EnumerateFiles(dirPath, "*.inf", opts).Any();
        }
        catch
        {
            // Fail safe: if we cannot inspect, assume an .inf exists so we never falsely mark as orphan.
            return true;
        }
    }

    private static long MeasureDirectoryBytes(string rootPath, CancellationToken ct)
    {
        long total = 0;
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        try
        {
            foreach (var fi in new DirectoryInfo(rootPath).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                try { total += fi.Length; }
                catch { }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return total;
    }

    private static string? TryComputeFileHash(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            byte[] hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryReadInfDriverVersion(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path);
            var m = DriverVerLineRx.Match(text);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsDirectChildOf(string candidateFull, string parentDir)
    {
        try
        {
            string normParent = Path.GetFullPath(parentDir).TrimEnd('\\');
            string? candParent = Path.GetDirectoryName(candidateFull)?.TrimEnd('\\');
            return !string.IsNullOrEmpty(candParent)
                && string.Equals(candParent, normParent, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsInsideAllowedInstallerRoot(string candidateFull)
    {
        foreach (var rawRoot in AllowedInstallerRoots)
        {
            try
            {
                string normRoot = Path.GetFullPath(rawRoot).TrimEnd('\\');
                if (candidateFull.StartsWith(normRoot + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
        }
        return false;
    }

    private static void ClearAttributesRecursive(string rootDir)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        try
        {
            foreach (var file in Directory.EnumerateFiles(rootDir, "*", opts))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); }
                catch { }
            }
            foreach (var dir in Directory.EnumerateDirectories(rootDir, "*", opts))
            {
                try { File.SetAttributes(dir, FileAttributes.Directory); }
                catch { }
            }
            File.SetAttributes(rootDir, FileAttributes.Directory);
        }
        catch { }
    }
}
