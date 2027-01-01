// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Globalization;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Merno.Core;

public class WinPending { public string? Title, Size, Id; public bool IsHidden; }

/// <summary>Установленное обновление Windows из журнала обновлений (WUA COM / Win32_QuickFixEngineering).</summary>
public sealed record InstalledWinUpdate(
    string Kb,
    string Title,
    string Description,
    DateTime? InstalledOn,
    string? DirectSupportUrl = null)
{
    /// <summary>Дата установки в русском формате (10.12.2026) или пустая строка, если дата неизвестна.</summary>
    public string DateText => InstalledOn.HasValue
        ? InstalledOn.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
        : "";

    /// <summary>Безопасная и рабочая ссылка на статью или поиск KB на сайте Microsoft, либо null.</summary>
    public string? SupportUrl => WinUpdate.BuildKbSupportUrl(Kb, DirectSupportUrl, Title);
}

/// <summary>Сырая запись журнала обновлений до нормализации, сортировки и дедупликации.</summary>
public sealed record RawWinUpdateHistory(
    string? Kb,
    string? Title,
    string? Description,
    string? InstalledOnRaw,
    DateTime? InstalledOn = null,
    string? SupportUrl = null);

/// <summary>Этап установки обновлений Windows — для подробного хода в интерфейсе.</summary>
public enum WinStage { Searching, Downloading, Installing, Done, Failed }

/// <summary>Один шаг установки: этап, номер обновления, всего обновлений и текущее название.</summary>
public sealed record WinProgress(WinStage Stage, int Index, int Total, string? Title, string? Note = null);

/// <summary>Состояние активации Windows (только просмотр) и обновления Windows (не драйверы).</summary>
public static class WinUpdate
{
    /// <summary>Статус активации. Active: true/false, null — не удалось определить.</summary>
    public static (bool? Active, string Text) Activation()
    {
        var statuses = new List<int>();
        bool ok = Wmi.TryQuery("SELECT LicenseStatus FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL AND ApplicationID='55c92734-d682-4d71-983e-d6ec3f16059f'",
            row => statuses.Add(Wmi.Int(row, "LicenseStatus", -1)));
        if (!ok) return (null, "Не удалось проверить активацию");
        if (statuses.Count == 0) return (false, "Windows не активирована");
        if (statuses.Contains(1)) return (true, "Windows активирована");
        // LicenseStatus: 2, 3 и 6 — срок на активацию ещё идёт, 5 — срок истёк
        return (false, statuses[0] switch
        {
            2 or 3 or 6 => "Windows ещё не активирована",
            5 => "Windows не активирована, пробный срок закончился",
            _ => "Windows не активирована"
        });
    }

    public static void OpenActivationSettings() => Sh.Open("ms-settings:activation");

    /// <summary>Returns human-readable reasons why Windows is waiting for a reboot, or an empty list if none.</summary>
    public static List<string> GetPendingRebootReasons()
    {
        static bool KeyExists(string path)
        {
            try { using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path); return k != null; }
            catch { return false; }
        }

        var reasons = new List<string>(3);
        if (KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
            reasons.Add("Ожидается перезагрузка после установки компонентов Windows (CBS)");
        if (KeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
            reasons.Add("Ожидается перезагрузка для завершения обновлений Windows");
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
            if (k?.GetValue("PendingFileRenameOperations") is string[] ops && HasPendingFileReplacement(ops))
                reasons.Add("Запланирована замена занятых файлов после перезагрузки");
        }
        catch { }
        return reasons;
    }

    /// <summary>Windows ждёт перезагрузку после обновлений или установки программ.</summary>
    public static bool RebootPending() => GetPendingRebootReasons().Count > 0;

    /// <summary>
    /// Checks PendingFileRenameOperations pairs and returns true only when at least one pair specifies
    /// both a non-empty source and a non-empty destination (actual locked-file replacement/rename),
    /// ignoring delayed-delete pairs whose destination is empty.
    /// </summary>
    internal static bool HasPendingFileReplacement(string[]? operations)
    {
        if (operations == null || operations.Length < 2) return false;
        for (int i = 0; i < operations.Length; i += 2)
        {
            if (!string.IsNullOrWhiteSpace(operations[i])
                && i + 1 < operations.Length
                && !string.IsNullOrWhiteSpace(operations[i + 1]))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Поиск ожидающих обновлений Windows и драйверов за один проход Windows Update Agent (вместо двух параллельных сессий PowerShell/WUA).</summary>
    public static (List<WinPending> Software, List<DriverUpdate> Drivers, string? Error) FindAllPending() => FindAllPending(false);

    /// <summary>Поиск ожидающих обновлений Windows и драйверов. При includeHidden=true включает скрытые обновления.</summary>
    public static (List<WinPending> Software, List<DriverUpdate> Drivers, string? Error) FindAllPending(bool includeHidden)
    {
        string query = includeHidden ? "IsInstalled=0" : "IsInstalled=0 and IsHidden=0";
        var (code, o) = Sh.PS(@"try {
  $s = New-Object -ComObject Microsoft.Update.Session
  $r = $s.CreateUpdateSearcher().Search(""" + query + @""")
  @($r.Updates | ForEach-Object {
    $isDrv = ([int]$_.Type -eq 2)
    [pscustomobject]@{
      Kind = $(if ($isDrv) { 'D' } else { 'S' })
      Id = [string]$_.Identity.UpdateID
      Title = [string]$_.Title
      Class = $(if ($isDrv) { [string]$_.DriverClass } else { '' })
      Date = $(if ($isDrv -and $_.DriverVerDate) { ([datetime]$_.DriverVerDate).ToString('dd.MM.yyyy') } else { '' })
      Size = [math]::Round($_.MaxDownloadSize / 1MB, 1)
      Hidden = [bool]$_.IsHidden
      Desc = [string]$_.Description
      Maker = $(if ($isDrv) { [string]$_.DriverManufacturer } else { '' })
      Model = $(if ($isDrv) { [string]$_.DriverModel } else { '' })
      Provider = $(if ($isDrv) { [string]$_.DriverProvider } else { '' })
      Ver = $(if ($isDrv) { [string]$_.DriverVerVersion } else { '' })
    }
  }) | ConvertTo-Json -Compress
} catch { 'ERR:' + $_.Exception.Message }", 300_000);
        return ParseAllPendingOutput(code, o);
    }

    internal static (List<WinPending> Software, List<DriverUpdate> Drivers, string? Error) ParseAllPendingOutput(int code, string? rawOutput)
    {
        string o = (rawOutput ?? "").Trim();
        if (o.StartsWith("ERR:")) return (new(), new(), o[4..].Trim());
        if (o.Length == 0) return (new(), new(), code != 0 ? "Не удалось проверить обновления" : null);
        if (o[0] != '[' && o[0] != '{') return (new(), new(), o == Sh.TimedOut ? "Windows долго не отвечает. Попробуй позже" : o);

        var software = new List<WinPending>();
        var drivers = new List<DriverUpdate>();
        try
        {
            using var doc = JsonDocument.Parse(o);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : new List<JsonElement> { doc.RootElement };
            foreach (var e in items)
            {
                static string Str(JsonElement el, string prop) =>
                    el.TryGetProperty(prop, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";

                string kind = Str(e, "Kind");
                string id = Str(e, "Id");
                string title = Str(e, "Title");
                double mb = 0;
                if (e.TryGetProperty("Size", out var sz))
                {
                    if (sz.ValueKind == JsonValueKind.Number) mb = sz.GetDouble();
                    else double.TryParse(sz.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out mb);
                }
                string sizeText = mb > 0 ? $"{mb:0.#} МБ" : "";
                bool isHidden = e.TryGetProperty("Hidden", out var h) && h.ValueKind == JsonValueKind.True;

                if (string.Equals(kind, "D", StringComparison.OrdinalIgnoreCase))
                {
                    if (!isHidden && !string.IsNullOrEmpty(id))
                    {
                        string cls = Str(e, "Class");
                        drivers.Add(new DriverUpdate
                        {
                            Id = id,
                            Raw = title,
                            Title = Drivers.NiceUpdateTitle(title, cls),
                            Class = cls,
                            Date = Str(e, "Date"),
                            Size = sizeText,
                            Description = Str(e, "Desc"),
                            Manufacturer = Str(e, "Maker"),
                            Model = Str(e, "Model"),
                            Provider = Str(e, "Provider"),
                            Version = Str(e, "Ver")
                        });
                    }
                }
                else if (title.Length > 0)
                {
                    software.Add(new WinPending
                    {
                        Title = Drivers.CleanWinTitle(title),
                        Size = sizeText,
                        Id = id.Length > 0 ? id : null,
                        IsHidden = isHidden
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Обновления Windows: " + ex.Message);
            return (new(), new(), "не удалось получить список");
        }
        return (software, drivers, null);
    }

    /// <summary>Поиск ожидающих обновлений Windows (без драйверов). Может занять несколько минут.</summary>
    public static (List<WinPending> List, string? Error) FindPending()
    {
        var (code, o) = Sh.PS(@"try {
  $s = New-Object -ComObject Microsoft.Update.Session
  $r = $s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Software' and IsHidden=0"")
  @($r.Updates | ForEach-Object { [pscustomobject]@{ Title = $_.Title; Size = [math]::Round($_.MaxDownloadSize / 1MB, 1); Id = [string]$_.Identity.UpdateID } }) | ConvertTo-Json -Compress
} catch { 'ERR:' + $_.Exception.Message }", 300_000);
        var (software, _, err) = ParseAllPendingOutput(code, o);
        return (software, err);
    }

    /// <summary>Скачать и установить все ожидающие обновления Windows (без драйверов).</summary>
    public static (int Installed, bool Reboot, string? Error) InstallAll() => InstallAll(null);

    /// <summary>Метка NOTE из скрипта установки → понятная фраза для строки хода.</summary>
    static string NoteText(string? note) => note?.Trim() switch
    {
        "лицензия" => "Windows не приняла условия лицензии",
        "скачивание" => "обновление не скачалось",
        _ => "обновление не установилось"
    };

    private static readonly Regex StrictKbExactRegex = new(@"^KB(\d{5,9})\z", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StrictKbDigitsRegex = new(@"^(\d{5,9})\z", RegexOptions.Compiled);

    /// <summary>Strictly validates a Windows Update ID as a 36-character D-format GUID (8-4-4-4-12).</summary>
    public static string? NormalizeUpdateId(string? updateId)
    {
        if (string.IsNullOrWhiteSpace(updateId)) return null;
        if (updateId.Any(char.IsControl)) return null;
        string trimmed = updateId.Trim();
        if (trimmed.Length != 36) return null;
        return Guid.TryParseExact(trimmed, "D", out var guid) ? guid.ToString("D") : null;
    }

    /// <summary>Checks whether the update ID is a valid D-format GUID (8-4-4-4-12).</summary>
    public static bool IsValidUpdateId(string? id) => NormalizeUpdateId(id) != null;

    /// <summary>Checks whether the update ID is a valid D-format GUID (8-4-4-4-12).</summary>
    private static bool IsValidGuid(string? id) => IsValidUpdateId(id);

    // Даже «Установить все» на странице обновлений означает показанные пакеты,
    // а не новые результаты следующего поиска WUA.
    internal static List<(string Id, string Title)> SnapshotVisible(IEnumerable<WinPending> pending,
        IEnumerable<string>? selected = null)
    {
        var ids = selected?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return pending.Where(u => !u.IsHidden && IsValidUpdateId(u.Id) && (ids == null || ids.Contains(u.Id!)))
            .Select(u => (Id: u.Id!.Trim(), Title: string.IsNullOrWhiteSpace(u.Title) ? u.Id! : u.Title))
            .DistinctBy(item => item.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Strictly validates a KB identifier ("KB1234567" or "1234567", 5 to 9 digits) and returns digits only, or null.</summary>
    public static string? NormalizeKbDigits(string? kb)
    {
        if (string.IsNullOrWhiteSpace(kb)) return null;
        if (kb.Any(char.IsControl)) return null;
        string trimmed = kb.Trim();
        if (trimmed.Length > 16) return null;
        var m = StrictKbExactRegex.Match(trimmed);
        if (m.Success) return m.Groups[1].Value;
        m = StrictKbDigitsRegex.Match(trimmed);
        if (m.Success) return m.Groups[1].Value;
        return null;
    }

    /// <summary>Strictly validates a KB identifier and returns normalized uppercase "KB&lt;digits&gt;", or null.</summary>
    public static string? NormalizeKbId(string? kb)
    {
        string? digits = NormalizeKbDigits(kb);
        return digits != null ? "KB" + digits : null;
    }

    /// <summary>Builds safe wusa.exe arguments for uninstalling a validated KB without reboot, or null if invalid.</summary>
    public static string? BuildWusaUninstallArgs(string? kb)
    {
        string? digits = NormalizeKbDigits(kb);
        return digits != null ? $"/uninstall /kb:{digits} /quiet /norestart" : null;
    }

    /// <summary>Builds the PowerShell script that toggles IUpdate.IsHidden for a single strictly validated UpdateID.</summary>
    internal static string BuildSetHiddenScript(string? updateId, bool hidden)
    {
        string validId = NormalizeUpdateId(updateId)
            ?? throw new ArgumentException("Invalid Windows Update ID.", nameof(updateId));
        string boolLiteral = hidden ? "$true" : "$false";
        return "$targetId = '" + validId + "'\n" + @"try {
  $s = New-Object -ComObject Microsoft.Update.Session
  $r = $s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Software'"")
  $u = $r.Updates | Where-Object { [string]$_.Identity.UpdateID -ieq $targetId } | Select-Object -First 1
  if (-not $u) { 'ERR:NOT_FOUND'; return }
  $u.IsHidden = " + boolLiteral + @"
  'OK:' + [int]$u.IsHidden
} catch { 'ERR:' + $_.Exception.Message }";
    }

    /// <summary>Parses the output of BuildSetHiddenScript into a user-friendly result.</summary>
    internal static (bool Ok, string? Error) ParseSetHiddenOutput(int code, string? rawOutput, bool hidden)
    {
        string o = (rawOutput ?? "").Trim();
        string expected = hidden ? "OK:1" : "OK:0";
        if (o.Contains(expected, StringComparison.Ordinal))
            return (true, null);
        if (o.Contains("ERR:NOT_FOUND", StringComparison.Ordinal))
            return (false, "Обновление не найдено среди доступных.");
        if (o == Sh.TimedOut)
            return (false, "Windows долго не отвечает. Попробуй позже.");
        if (o.StartsWith("ERR:", StringComparison.Ordinal))
        {
            Log.Warn("Скрытие обновления Windows: " + o[4..].Trim());
            return (false, hidden ? "Не удалось скрыть обновление." : "Не удалось вернуть обновление в список.");
        }
        Log.Warn($"Скрытие обновления Windows (код {code}): {o}");
        return (false, hidden ? "Не удалось скрыть обновление." : "Не удалось вернуть обновление в список.");
    }

    /// <summary>Hides or unhides a specific Windows update via WUA COM IUpdate.IsHidden without disabling the Windows Update service.</summary>
    public static (bool Ok, string? Error) SetUpdateHidden(string? updateId, bool hidden)
    {
        string? validId = NormalizeUpdateId(updateId);
        if (validId == null)
            return (false, "Некорректный идентификатор обновления.");

        using var operation = SystemOperation.TryEnter();
        if (operation == null)
            return (false, "Очистка или другая установка ещё выполняется. Повтори позже.");

        Log.Write((hidden ? "Скрываю" : "Возвращаю") + " обновление Windows " + validId + "…");
        var (code, output) = Sh.PS(BuildSetHiddenScript(validId, hidden), 180_000);
        var res = ParseSetHiddenOutput(code, output, hidden);
        if (res.Ok)
            Log.Ok((hidden ? "Обновление скрыто: " : "Обновление возвращено: ") + validId);
        return res;
    }

    /// <summary>Interprets wusa.exe exit code after KB uninstallation.</summary>
    internal static (bool Ok, bool Reboot, string? Error) ParseWusaExitCode(int code, string? rawOutput = null)
    {
        switch (code)
        {
            case 0:
                return (true, false, null);
            case 3010: // ERROR_SUCCESS_REBOOT_REQUIRED
            case 1641: // ERROR_SUCCESS_REBOOT_INITIATED
                return (true, true, null);
            case 2359303: // 0x00240007 WU_E_NOT_APPLICABLE / not installed
            case -2145124329: // 0x80240017 WU_E_NOT_APPLICABLE
                return (false, false, "Это обновление не установлено или не может быть удалено через wusa.");
            case 1602: // ERROR_INSTALL_USEREXIT
            case 1223: // ERROR_CANCELLED
                return (false, false, "Удаление обновления отменено.");
            case 87: // ERROR_INVALID_PARAMETER
                return (false, false, "Windows не приняла параметры удаления обновления.");
            default:
                string detail = string.IsNullOrWhiteSpace(rawOutput) ? "" : " " + rawOutput.Trim();
                Log.Warn($"Удаление KB (wusa код {code}):{detail}");
                return (false, false, $"Не удалось удалить обновление (код {code}). Некоторые накопительные или системные обновления Windows нельзя удалить.");
        }
    }

    private static readonly System.Text.RegularExpressions.Regex DismPkgNameRx =
        new(@"^[A-Za-z0-9._~\-]{3,200}\z", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>True only for safe DISM package identity names.</summary>
    internal static bool IsValidDismPackageName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && !name.Any(char.IsControl)
        && name == name.Trim()
        && DismPkgNameRx.IsMatch(name);

    /// <summary>Extracts validated DISM Package Identity names matching the given KB from `dism /online /get-packages /english` output.</summary>
    internal static List<string> FindDismPackageNamesForKb(string? dismOutput, string? kb)
    {
        var result = new List<string>();
        string? digits = NormalizeKbDigits(kb);
        if (digits == null || string.IsNullOrWhiteSpace(dismOutput))
            return result;

        var kbMatch = new System.Text.RegularExpressions.Regex(
            $@"(?i)(?<![0-9])(?:KB){digits}(?![0-9])");

        foreach (string rawLine in dismOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].Trim();
            if (!key.Equals("Package Identity", StringComparison.OrdinalIgnoreCase))
                continue;
            string pkg = line[(colon + 1)..].Trim();
            if (!IsValidDismPackageName(pkg))
                continue;
            if (kbMatch.IsMatch(pkg) && !result.Contains(pkg, StringComparer.OrdinalIgnoreCase))
                result.Add(pkg);
        }
        return result;
    }

    /// <summary>Builds safe dism.exe arguments for removing a validated package identity without reboot.</summary>
    internal static string? BuildDismRemovePackageArgs(string? packageName) =>
        IsValidDismPackageName(packageName)
            ? $"/online /remove-package /packagename:{packageName} /norestart"
            : null;

    /// <summary>Interprets dism.exe exit code after package removal.</summary>
    internal static (bool Ok, bool Reboot, string? Error) ParseDismRemoveExitCode(int code, string? rawOutput = null)
    {
        switch (code)
        {
            case 0:
                return (true, false, null);
            case 3010: // ERROR_SUCCESS_REBOOT_REQUIRED
            case 1641: // ERROR_SUCCESS_REBOOT_INITIATED
                return (true, true, null);
            case -2146498523: // 0x800F0825 CBS_E_CANNOT_UNINSTALL
            case -2146498511: // 0x800F0831 CBS_E_STORE_CORRUPTION / permanent
            case 87:
                Log.Warn($"Удаление KB (DISM код {code}): {(rawOutput ?? "").Trim()}");
                return (false, false, "Microsoft не разрешает удаление этого обновления (вероятно, это комбинированное SSU+LCU обновление).");
            default:
                string detail = string.IsNullOrWhiteSpace(rawOutput) ? "" : " " + rawOutput.Trim();
                Log.Warn($"Удаление KB (DISM код {code}):{detail}");
                return (false, false, $"Не удалось удалить обновление через DISM (код {code}). Некоторые накопительные или системные обновления Windows нельзя удалить.");
        }
    }

    /// <summary>Uninstalls an installed Windows update by strictly validated KB ID: tries DISM first, then falls back to wusa.exe.</summary>
    public static (bool Ok, bool Reboot, string? Error) UninstallKb(string? kb)
    {
        string? normalizedKb = NormalizeKbId(kb);
        string? digits = NormalizeKbDigits(kb);
        if (normalizedKb == null || digits == null)
            return (false, false, "Некорректный идентификатор KB.");

        using var operation = SystemOperation.TryEnter();
        if (operation == null)
            return (false, false, "Очистка или другая установка ещё выполняется. Повтори позже.");

        Log.Write($"Удаляю обновление Windows {normalizedKb}…");

        string dismExe = Sh.Sys32("dism.exe");
        var (listCode, listOut) = Sh.Run(dismExe, "/online /get-packages /english", 180_000);
        if (listCode == 0 && !string.IsNullOrWhiteSpace(listOut))
        {
            var packages = FindDismPackageNamesForKb(listOut, normalizedKb);
            if (packages.Count > 0)
            {
                bool anyReboot = false;
                foreach (string pkg in packages)
                {
                    string? dismArgs = BuildDismRemovePackageArgs(pkg);
                    if (dismArgs == null) continue;
                    Log.Write($"DISM: удаляю пакет {pkg}…");
                    var (dCode, dOut) = Sh.Run(dismExe, dismArgs, 900_000);
                    if (dCode == -1 && dOut == Sh.TimedOut)
                        return (false, false, "Windows долго не отвечает при удалении обновления. Попробуй позже.");
                    var dRes = ParseDismRemoveExitCode(dCode, dOut);
                    if (!dRes.Ok)
                        return dRes;
                    if (dRes.Reboot) anyReboot = true;
                }
                Log.Ok($"Удалено обновление Windows {normalizedKb} через DISM" + (anyReboot ? ", требуется перезагрузка" : ""));
                return (true, anyReboot, null);
            }
            Log.Skip($"DISM не нашёл пакет по имени для {normalizedKb}, пробую wusa.exe…");
        }

        string fallbackArgs = $"/uninstall /kb:{digits} /norestart";
        var (code, output) = Sh.Run(Sh.Sys32("wusa.exe"), fallbackArgs, 900_000);
        if (code == -1 && output == Sh.TimedOut)
            return (false, false, "Windows долго не отвечает при удалении обновления. Попробуй позже.");
        var res = ParseWusaExitCode(code, output);
        if (res.Ok)
            Log.Ok($"Удалено обновление Windows {normalizedKb}" + (res.Reboot ? ", требуется перезагрузка" : ""));
        else if (code == 87)
            return (false, false, "Windows не приняла параметры удаления. Комбинированные накопительные обновления (SSU+LCU) в Windows 10/11 часто нельзя удалить.");
        return res;
    }

    /// <summary>
    /// Validates update selection: null means install all pending updates; non-null means install only those GUIDs.
    /// An explicit empty/invalid collection returns an error instead of falling back to installing everything.
    /// </summary>
    internal static (bool HasSelection, List<string> ValidIds, string? Error) ValidateUpdateSelection(ICollection<string>? only)
    {
        if (only == null) return (false, new List<string>(), null);
        var valid = only
            .Where(IsValidGuid)
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (valid.Count == 0)
            return (true, valid, "Не выбрано ни одного корректного обновления Windows");
        return (true, valid, null);
    }

    /// <summary>Parses streaming PowerShell output from Windows Update installation.</summary>
    private static bool TryInstallState(string line, out int installed, out bool reboot)
    {
        var parts = line.Split(':');
        installed = 0;
        reboot = parts.Length == 3 && parts[2] == "1";
        return parts.Length == 3 && parts[2] is "0" or "1" &&
            int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out installed);
    }

    internal static (int Installed, bool Reboot, string? Error) ParseInstallOutput(string? output,
        bool hasSelection, int requestedCount = 0, int psCode = 0, string? lastState = null)
    {
        var lines = (output ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        int? parsedTotal = null;
        int n = 0, notes = 0, skipped = 0;
        bool reboot = false, invalid = false, finished = false;
        foreach (var l in lines)
        {
            if (l.StartsWith("TOTAL:", StringComparison.Ordinal))
            {
                if (parsedTotal.HasValue || !int.TryParse(l.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out var t))
                    invalid = true;
                else parsedTotal = t;
            }
            else if (l.StartsWith("NOTE:", StringComparison.Ordinal)) notes++;
            else if (l.StartsWith("SKIPPED:", StringComparison.Ordinal)) skipped++;
            else if (l.StartsWith("ERR:", StringComparison.Ordinal)) invalid = true;
            else if (l.StartsWith("STATE:", StringComparison.Ordinal) || l.StartsWith("RES:", StringComparison.Ordinal))
            {
                if (finished || !TryInstallState(l, out var count, out var restart) ||
                    parsedTotal == null || count > parsedTotal.Value || count < n || (reboot && !restart))
                {
                    invalid = true;
                    continue;
                }
                n = count;
                reboot = restart;
                finished = l.StartsWith("RES:", StringComparison.Ordinal);
            }
        }
        if (invalid || !finished || psCode != 0 || (hasSelection && requestedCount > 0 && parsedTotal > requestedCount))
        {
            // При тайм-ауте буфер процесса может ещё заполняться. Используем последнюю
            // полностью прочитанную контрольную строку, без текста ошибки или названия.
            if (lastState?.StartsWith("STATE:", StringComparison.Ordinal) == true &&
                TryInstallState(lastState, out int known, out bool restart) && known >= n)
            {
                n = known;
                reboot |= restart;
            }
            Log.Warn($"Обновления Windows: неподтверждённый итог, код процесса {psCode}, установлено {n}.");
            return (n, reboot, output == Sh.TimedOut
                ? "Время ожидания истекло. Текущее обновление может ещё устанавливаться. Проверь Центр обновления Windows."
                : "Не удалось подтвердить результат установки. Проверь историю обновлений Windows.");
        }

        if (parsedTotal == 0)
        {
            if (!hasSelection && notes == 0 && skipped == 0 && !reboot)
            {
                Log.Ok("Новых обновлений Windows нет");
                return (0, false, null);
            }
            Log.Warn("Обновления Windows: выбранные обновления не найдены среди ожидающих");
            return (0, reboot, "Выбранные обновления не найдены среди ожидающих");
        }

        int expected = Math.Max(parsedTotal.GetValueOrDefault(), hasSelection ? requestedCount : 0);
        if (notes > 0 || skipped > 0 || n < expected || n == 0)
        {
            Log.Warn($"Обновления Windows: установлено {n} из {expected}, замечаний: {notes}, не найдено: {skipped}.");
            if (n == 0)
                return (0, reboot, "Не удалось установить обновления Windows. Попробуй позже");
            return (n, reboot, skipped > 0
                ? $"Установлено обновлений: {n} из {expected} (не найдены среди ожидающих: {skipped})"
                : $"Установлено обновлений: {n} из {expected}, остальные не установились");
        }

        Log.Ok($"Установлено обновлений Windows: {n}" + (reboot ? ", нужна перезагрузка" : ""));
        return (n, reboot, null);
    }

    /// <summary>
    /// Скачать и установить все ожидающие обновления Windows по одному.
    /// report получает поиск, скачивание и установку каждого обновления — интерфейс показывает это как есть.
    /// </summary>
    public static (int Installed, bool Reboot, string? Error) InstallAll(Action<WinProgress>? report, ICollection<string>? only = null, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var (hasSelection, ids, selectionError) = ValidateUpdateSelection(only);
        if (selectionError != null)
        {
            Log.Warn("Обновления Windows: " + selectionError);
            return (0, false, selectionError);
        }

        using var operation = SystemOperation.TryEnter();
        if (operation == null) return (0, false, "Очистка или другая установка ещё выполняется. Повтори позже.");
        Log.Write("Устанавливаю обновления Windows…");
        report?.Invoke(new WinProgress(WinStage.Searching, 0, 0, null));
        var progress = new InstallProgress(report);
        // какие обновления ставить: только отмеченные (пусто при only == null — все). В скрипт попадают только проверенные GUID
        string onlyPs = "$only = @(" + string.Join(",", ids.Select(x => "'" + x + "'")) + ")\n";
        using var signal = new UpdateStop(stop);
        var (psCode, o) = Sh.PSInstall(signal, onlyPs + @"$ErrorActionPreference = 'Stop'
try {
  if ($mernoStop -and $mernoStop.WaitOne(0)) { 'STOP:0:0'; return }
  $s = New-Object -ComObject Microsoft.Update.Session
  'STAGE:search'
  $r = $s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Software' and IsHidden=0"")
  if ($r.ResultCode -ne 2) { 'ERR:Search'; return }
  $list = @($r.Updates | Where-Object { $only.Count -eq 0 -or $only -contains [string]$_.Identity.UpdateID })
  if ($only.Count -gt 0) {
    $foundIds = @($list | ForEach-Object { [string]$_.Identity.UpdateID })
    foreach ($req in $only) {
      if ($foundIds -notcontains $req) { 'SKIPPED:' + $req }
    }
  }
  function New-MernoUpdateCollection { return ,(New-Object -ComObject Microsoft.Update.UpdateColl) }
" + InstallLoop + @"} catch { 'ERR:WUA' }", 7_200_000, progress.Accept);
        UpdateStop.CheckResult(o, stop);
        return ParseInstallOutput(o, hasSelection, ids.Count, psCode, progress.LastState);
    }

    // Обработка пакетов отделена от создания сеанса WUA, чтобы проверять её
    // на синтетических объектах без поиска и установки реальных обновлений.
    internal const string InstallLoop = @"
  $total = $list.Count
  'TOTAL:' + $total
  if ($total -eq 0) { 'RES:0:0'; return }
  $ok = 0; $reboot = $false; $k = 0
  foreach ($u in $list) {
    if ($mernoStop -and $mernoStop.WaitOne(0)) { 'STOP:' + $ok + ':' + [int]$reboot; return }
    $k++
    'ITEM:' + $k + '|' + ($u.Title -replace '[\r\n]+', ' ')
    $c = New-MernoUpdateCollection
    $skip = $false
    if ($mernoStop -and $mernoStop.WaitOne(0)) { 'STOP:' + $ok + ':' + [int]$reboot; return }
    try { if (-not $u.EulaAccepted) { $u.AcceptEula() }; [void]$c.Add($u) } catch { $skip = $true; 'NOTE:' + $k + '|лицензия' }
    if (-not $skip) {
      if ($mernoStop -and $mernoStop.WaitOne(0)) { 'STOP:' + $ok + ':' + [int]$reboot; return }
      'STAGE:download|' + $k + '|' + $total
      try { $d = $s.CreateUpdateDownloader(); $d.Updates = $c; $dr = $d.Download() } catch { $skip = $true; 'NOTE:' + $k + '|скачивание' }
      if (-not $skip -and ($dr.ResultCode -notin 2,3 -or -not $u.IsDownloaded -or $dr.GetUpdateResult(0).ResultCode -ne 2)) { $skip = $true; 'NOTE:' + $k + '|скачивание' }
    }
    if (-not $skip) {
      if ($mernoStop -and $mernoStop.WaitOne(0)) { 'STOP:' + $ok + ':' + [int]$reboot; return }
      'STAGE:install|' + $k + '|' + $total
      try { $i = $s.CreateUpdateInstaller(); $i.Updates = $c; $ir = $i.Install() } catch { $skip = $true; 'NOTE:' + $k + '|установка' }
      if (-not $skip) {
        if ($ir.RebootRequired) { $reboot = $true; 'STATE:' + $ok + ':1' }
        if ($ir.ResultCode -eq 2 -and $ir.GetUpdateResult(0).ResultCode -eq 2) {
          $ok++
          'STATE:' + $ok + ':' + [int]$reboot
          'DONE:' + $k + '|' + $total
        } else { 'NOTE:' + $k + '|не установилось' }
      }
    }
  }
  'RES:' + $ok + ':' + [int]$reboot
";

    internal sealed class InstallProgress(Action<WinProgress>? report)
    {
        private int total, current;
        private volatile string? _lastState;
        internal string? LastState => _lastState;

        internal void Accept(string line)
        {
            if (line.StartsWith("STATE:", StringComparison.Ordinal))
            {
                if (TryInstallState(line, out int count, out _) && count <= total) _lastState = line;
                return;
            }
            if (line.StartsWith("TOTAL:") && int.TryParse(line[6..], out var t)) { total = t; return; }
            if (line.StartsWith("ITEM:"))
            {
                var v = line[5..].Split('|');
                if (v.Length > 1) { int.TryParse(v[0], out current); report?.Invoke(new WinProgress(WinStage.Searching, current, total, Drivers.CleanWinTitle(v[1]))); }
                return;
            }
            if (line.StartsWith("STAGE:"))
            {
                var v = line[6..].Split('|');
                var stage = v[0] == "download" ? WinStage.Downloading : v[0] == "install" ? WinStage.Installing : WinStage.Searching;
                int idx = v.Length > 1 && int.TryParse(v[1], out var i) ? i : current;
                report?.Invoke(new WinProgress(stage, idx, total, null));
                return;
            }
            if (line.StartsWith("NOTE:"))
            {
                var v = line[5..].Split('|');
                if (v.Length > 1) report?.Invoke(new WinProgress(WinStage.Failed, current, total, null, NoteText(v[1])));
                return;
            }
            if (line.StartsWith("DONE:"))
            {
                var v = line[5..].Split('|');
                int idx = v.Length > 0 && int.TryParse(v[0], out var i) ? i : current;
                int all = v.Length > 1 && int.TryParse(v[1], out var a) ? a : total;
                report?.Invoke(new WinProgress(WinStage.Done, idx, all, null));
            }
        }
    }

    private static readonly Regex KbExtractRegex = new(@"\bKB\s*(\d{5,9})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex KbExactRegex = new(@"^KB(\d{5,9})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HexFileTimeRegex = new(@"^[0-9a-fA-F]{16}$", RegexOptions.Compiled);
    private static readonly string[] IsoDateFormats =
    {
        "yyyy-MM-dd",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm:ssZ",
        "yyyy-MM-ddTHH:mm:ss.fffZ",
        "yyyy-MM-dd HH:mm:ss",
        "yyyyMMdd"
    };
    private static readonly string[] UsDateFormats =
    {
        "M/d/yyyy",
        "MM/dd/yyyy",
        "M/d/yyyy h:mm:ss tt",
        "MM/dd/yyyy hh:mm:ss tt",
        "M/d/yyyy H:mm:ss",
        "MM/dd/yyyy HH:mm:ss"
    };
    private static readonly string[] RuDateFormats =
    {
        "dd.MM.yyyy",
        "d.M.yyyy",
        "dd.MM.yyyy H:mm:ss",
        "dd.MM.yyyy HH:mm:ss",
        "d.M.yyyy H:mm:ss"
    };

    /// <summary>Извлекает и нормализует идентификатор KB (например, KB5048667) из поля HotFixID или заголовка.</summary>
    public static string ExtractKb(string? rawKb, string? title = null)
    {
        if (!string.IsNullOrWhiteSpace(rawKb))
        {
            var m = KbExtractRegex.Match(rawKb);
            if (m.Success) return "KB" + m.Groups[1].Value;
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            var m = KbExtractRegex.Match(title);
            if (m.Success) return "KB" + m.Groups[1].Value;
        }
        return "";
    }

    private static readonly Regex BareSupportHelpRegex = new(@"^/(?:[a-z]{2}-[a-z]{2}/)?(?:help|kb)/\d+/?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex BrokenZeroKbPathRegex = new(@"/(?:kb|help)/0+(?:/|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ZeroLinkIdQueryRegex = new(@"(?:^|[?&])linkid=0(?:&|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly HashSet<string> TrustedSupportHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "support.microsoft.com",
        "learn.microsoft.com",
        "catalog.update.microsoft.com",
        "www.catalog.update.microsoft.com",
        "go.microsoft.com",
        "microsoft.com",
        "www.microsoft.com"
    };

    /// <summary>
    /// Проверяет и нормализует URL поддержки: разрешает только доверенные домены Microsoft,
    /// повышает http:// до https:// и отсекает пустые/заглушечные пути вроде /kb/0 или /help/0.
    /// </summary>
    public static string? NormalizeSupportUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        string trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return null;

        if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return null;

        if (!string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort) return null;
        if (!TrustedSupportHosts.Contains(uri.Host)) return null;

        string path = uri.AbsolutePath.TrimEnd('/');
        if (path.Length == 0) return null;
        if (path.Equals("/help", StringComparison.OrdinalIgnoreCase) || path.Equals("/kb", StringComparison.OrdinalIgnoreCase))
            return null;
        if (BrokenZeroKbPathRegex.IsMatch(path)) return null;
        if (!string.IsNullOrEmpty(uri.Query) && ZeroLinkIdQueryRegex.IsMatch(uri.Query)) return null;

        if (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            var builder = new UriBuilder(uri)
            {
                Scheme = Uri.UriSchemeHttps,
                Port = -1
            };
            return builder.Uri.AbsoluteUri;
        }

        return uri.AbsoluteUri;
    }

    private static bool IsBareSupportHelpUrl(string normalizedUrl)
    {
        if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri)) return false;
        return uri.Host.Equals("support.microsoft.com", StringComparison.OrdinalIgnoreCase)
            && BareSupportHelpRegex.IsMatch(uri.AbsolutePath);
    }

    private static bool IsServicingOrDynamicUpdate(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        return title.Contains("servicing stack", StringComparison.OrdinalIgnoreCase)
            || title.Contains("SSU", StringComparison.OrdinalIgnoreCase)
            || title.Contains("dynamic update", StringComparison.OrdinalIgnoreCase)
            || title.Contains("динамическое обновление", StringComparison.OrdinalIgnoreCase)
            || title.Contains("стек обслуживания", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBareHelpProneTo404(string digits, string? title)
    {
        // KB2267602 (Defender Security Intelligence) и KB890830 (MSRT) на support.microsoft.com/help/<digits> отдают 404
        if (digits is "2267602" or "890830") return true;
        if (string.IsNullOrWhiteSpace(title)) return false;

        if (IsServicingOrDynamicUpdate(title)) return true;

        return title.Contains("defender", StringComparison.OrdinalIgnoreCase)
            || title.Contains("security intelligence", StringComparison.OrdinalIgnoreCase)
            || title.Contains("обнаружения угроз", StringComparison.OrdinalIgnoreCase)
            || title.Contains("malicious software", StringComparison.OrdinalIgnoreCase)
            || title.Contains("вредоносных программ", StringComparison.OrdinalIgnoreCase)
            || (title.Contains(".net", StringComparison.OrdinalIgnoreCase) && title.Contains("preview", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Строит безопасный и не ведущий на 404 URL поддержки Microsoft:
    /// сначала проверяет прямую ссылку из WUA COM, а при её отсутствии (или для категорий, где /help/&lt;digits&gt; даёт 404)
    /// ведёт на поиск KB на support.microsoft.com или в каталог Microsoft Update.
    /// </summary>
    public static string? BuildKbSupportUrl(string? kb, string? rawSupportUrl = null, string? title = null)
    {
        if (string.IsNullOrWhiteSpace(kb)) return null;
        var m = KbExactRegex.Match(kb.Trim());
        if (!m.Success) return null;

        string digits = m.Groups[1].Value;
        string? normalized = NormalizeSupportUrl(rawSupportUrl);
        if (normalized != null && !(IsBareSupportHelpUrl(normalized) && IsBareHelpProneTo404(digits, title)))
            return normalized;

        if (IsServicingOrDynamicUpdate(title))
            return "https://www.catalog.update.microsoft.com/Search.aspx?q=KB" + digits;

        return "https://support.microsoft.com/search/results?query=KB" + digits;
    }

    /// <summary>Разбирает дату установки из WMI/US/ISO/русского форматов или 16-символьного hex FILETIME.</summary>
    public static DateTime? ParseInstalledDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();

        // WMI DMTF: 20261210000000.000000+180
        if (s.Length >= 21 && s[14] == '.')
        {
            try
            {
                var dmtf = ManagementDateTimeConverter.ToDateTime(s);
                return IsPlausibleDate(dmtf) ? dmtf : null;
            }
            catch { }
        }

        // Win32_QuickFixEngineering на части сборок Windows отдаёт 64-битный FILETIME в hex
        if (HexFileTimeRegex.IsMatch(s) && long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long ft) && ft > 0)
        {
            try
            {
                var dt = DateTime.FromFileTimeUtc(ft).ToLocalTime();
                return IsPlausibleDate(dt) ? dt : null;
            }
            catch { }
        }

        if (DateTime.TryParseExact(s, IsoDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var iso))
        {
            var local = iso.Kind == DateTimeKind.Utc ? iso.ToLocalTime() : iso;
            return IsPlausibleDate(local) ? local : null;
        }

        if (s.Contains('/') && DateTime.TryParseExact(s, UsDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var us))
            return IsPlausibleDate(us) ? us : null;

        if (s.Contains('.') && DateTime.TryParseExact(s, RuDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var ru))
            return IsPlausibleDate(ru) ? ru : null;

        return null;
    }

    private static bool IsPlausibleDate(DateTime dt) => dt.Year is >= 2000 and <= 2100;

    /// <summary>Переводит категорию обновления в понятную русскую метку.</summary>
    public static string NormalizeCategory(string? description, string? title = null)
    {
        string d = (description ?? "").Trim();
        string t = (title ?? "").Trim();

        if (d.Contains("security", StringComparison.OrdinalIgnoreCase) || d.Contains("безопасност", StringComparison.OrdinalIgnoreCase))
            return "Обновление безопасности";
        if (d.Contains("hotfix", StringComparison.OrdinalIgnoreCase) || d.Contains("исправлен", StringComparison.OrdinalIgnoreCase))
            return "Исправление";

        if (t.Contains("defender", StringComparison.OrdinalIgnoreCase)
            || t.Contains("обнаружения угроз", StringComparison.OrdinalIgnoreCase)
            || t.Contains("security intelligence", StringComparison.OrdinalIgnoreCase)
            || t.Contains("вредоносных программ", StringComparison.OrdinalIgnoreCase)
            || t.Contains("malicious software", StringComparison.OrdinalIgnoreCase)
            || t.Contains("антивредоносн", StringComparison.OrdinalIgnoreCase))
            return "Защита Windows";
        if (t.Contains(".net", StringComparison.OrdinalIgnoreCase))
            return "Обновление .NET";
        if (t.Contains("security", StringComparison.OrdinalIgnoreCase) || t.Contains("безопасност", StringComparison.OrdinalIgnoreCase))
            return "Обновление безопасности";
        if (t.Contains("hotfix", StringComparison.OrdinalIgnoreCase) || t.Contains("исправлен", StringComparison.OrdinalIgnoreCase))
            return "Исправление";

        if (d.Contains("update", StringComparison.OrdinalIgnoreCase) || d.Contains("обновлен", StringComparison.OrdinalIgnoreCase))
            return "Обновление системы";

        return "Обновление системы";
    }

    private static bool IsGenericCategory(string category) =>
        string.Equals(category, "Обновление системы", StringComparison.OrdinalIgnoreCase);

    private static string? PickBestDirectSupportUrl(string? existingUrl, string? candidateUrl, bool preferCandidate)
    {
        if (existingUrl == null) return candidateUrl;
        if (candidateUrl == null) return existingUrl;

        bool existingBare = IsBareSupportHelpUrl(existingUrl);
        bool candidateBare = IsBareSupportHelpUrl(candidateUrl);
        if (existingBare && !candidateBare) return candidateUrl;
        if (!existingBare && candidateBare) return existingUrl;

        return preferCandidate ? candidateUrl : existingUrl;
    }

    /// <summary>
    /// Чистая нормализация сырого журнала обновлений: извлекает KB, переводит категорию, разбирает дату,
    /// объединяет дубликаты по KB (предпочитая более подробный заголовок и самую свежую дату) и сортирует от новых к старым.
    /// </summary>
    public static List<InstalledWinUpdate> ParseHistoryEntries(IEnumerable<RawWinUpdateHistory>? rawEntries, int maxCount = 12)
    {
        if (rawEntries == null || maxCount <= 0) return new();

        var byKb = new Dictionary<string, (InstalledWinUpdate Item, bool SpecificTitle)>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in rawEntries)
        {
            if (raw == null) continue;
            string kb = ExtractKb(raw.Kb, raw.Title);
            if (kb.Length == 0) continue;

            DateTime? installedOn = raw.InstalledOn is { } dt && IsPlausibleDate(dt)
                ? dt
                : ParseInstalledDate(raw.InstalledOnRaw);

            string category = NormalizeCategory(raw.Description, raw.Title);
            string rawTitle = (raw.Title ?? "").Trim();
            string cleanedTitle = rawTitle.Length > 0 ? Drivers.CleanWinTitle(rawTitle) : "";
            bool specificTitle = cleanedTitle.Length > 0 && !KbExactRegex.IsMatch(cleanedTitle);
            if (!specificTitle)
                cleanedTitle = category;

            string? directSupportUrl = NormalizeSupportUrl(raw.SupportUrl);
            var candidate = new InstalledWinUpdate(kb, cleanedTitle, category, installedOn, directSupportUrl);
            if (!byKb.TryGetValue(kb, out var existing))
            {
                byKb[kb] = (candidate, specificTitle);
                continue;
            }

            DateTime? bestDate = (existing.Item.InstalledOn, candidate.InstalledOn) switch
            {
                (null, var b) => b,
                (var a, null) => a,
                (var a, var b) => b > a ? b : a
            };

            bool pickCandidateTitle = (!existing.SpecificTitle && specificTitle)
                || (existing.SpecificTitle == specificTitle
                    && candidate.InstalledOn.HasValue
                    && (!existing.Item.InstalledOn.HasValue || candidate.InstalledOn > existing.Item.InstalledOn));

            string bestTitle = pickCandidateTitle ? candidate.Title : existing.Item.Title;
            bool bestSpecific = existing.SpecificTitle || specificTitle;
            string bestDesc = IsGenericCategory(existing.Item.Description) && !IsGenericCategory(candidate.Description)
                ? candidate.Description
                : existing.Item.Description;
            string? bestDirectUrl = PickBestDirectSupportUrl(existing.Item.DirectSupportUrl, candidate.DirectSupportUrl, pickCandidateTitle);

            byKb[kb] = (new InstalledWinUpdate(kb, bestTitle, bestDesc, bestDate, bestDirectUrl), bestSpecific);
        }

        return byKb.Values
            .Select(v => v.Item)
            .OrderByDescending(x => x.InstalledOn.HasValue)
            .ThenByDescending(x => x.InstalledOn ?? DateTime.MinValue)
            .ThenByDescending(x => x.Kb, StringComparer.OrdinalIgnoreCase)
            .Take(maxCount)
            .ToList();
    }

    /// <summary>
    /// Быстро и без прав администратора читает реальный журнал установленных обновлений Windows:
    /// сначала локальный COM Microsoft.Update.Session (подробные названия), с дополнением/резервом через WMI Win32_QuickFixEngineering.
    /// Без запуска PowerShell и без сетевых обращений; при любой ошибке возвращает пустой список.
    /// </summary>
    public static List<InstalledWinUpdate> InstalledHistory(int maxCount = 12)
    {
        if (maxCount <= 0) return new();
        try
        {
            var raw = new List<RawWinUpdateHistory>();
            ReadComHistory(raw, maxCount);

            // Если WUA COM недоступен или вернул меньше maxCount уникальных KB, дополняем через прямой WMI Win32_QuickFixEngineering
            int distinctFromCom = raw
                .Select(r => ExtractKb(r.Kb, r.Title))
                .Where(k => k.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();

            if (distinctFromCom < maxCount)
                ReadWmiHistory(raw);

            return ParseHistoryEntries(raw, maxCount);
        }
        catch (Exception ex)
        {
            Log.Skip("Журнал обновлений Windows: " + ex.Message);
            return new();
        }
    }

    private static void ReadComHistory(List<RawWinUpdateHistory> target, int maxCount)
    {
        object? session = null;
        object? searcher = null;
        object? history = null;
        try
        {
            var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (sessionType == null) return;
            session = Activator.CreateInstance(sessionType);
            if (session == null) return;

            searcher = sessionType.InvokeMember("CreateUpdateSearcher", BindingFlags.InvokeMethod, null, session, null);
            if (searcher == null) return;

            var searcherType = searcher.GetType();
            int total = Convert.ToInt32(searcherType.InvokeMember("GetTotalHistoryCount", BindingFlags.InvokeMethod, null, searcher, null), CultureInfo.InvariantCulture);
            if (total <= 0) return;

            int fetch = Math.Min(total, Math.Clamp(maxCount * 15, 120, 250));
            history = searcherType.InvokeMember("QueryHistory", BindingFlags.InvokeMethod, null, searcher, new object[] { 0, fetch });
            if (history == null) return;

            var historyType = history.GetType();
            int count = Convert.ToInt32(historyType.InvokeMember("Count", BindingFlags.GetProperty, null, history, null), CultureInfo.InvariantCulture);
            for (int i = 0; i < count; i++)
            {
                object? entry = null;
                try
                {
                    entry = historyType.InvokeMember("Item", BindingFlags.GetProperty, null, history, new object[] { i });
                    if (entry == null) continue;
                    var entryType = entry.GetType();

                    int operation = Convert.ToInt32(entryType.InvokeMember("Operation", BindingFlags.GetProperty, null, entry, null), CultureInfo.InvariantCulture);
                    int resultCode = Convert.ToInt32(entryType.InvokeMember("ResultCode", BindingFlags.GetProperty, null, entry, null), CultureInfo.InvariantCulture);
                    // Operation 1 = Installation; ResultCode 2 = Succeeded, 3 = SucceededWithErrors
                    if (operation != 1 || resultCode is not (2 or 3)) continue;

                    string title = entryType.InvokeMember("Title", BindingFlags.GetProperty, null, entry, null)?.ToString()?.Trim() ?? "";
                    if (title.Length == 0) continue;

                    DateTime? installedOn = null;
                    if (entryType.InvokeMember("Date", BindingFlags.GetProperty, null, entry, null) is DateTime utcDate && IsPlausibleDate(utcDate))
                        installedOn = DateTime.SpecifyKind(utcDate, DateTimeKind.Utc).ToLocalTime();

                    string? supportUrl = null;
                    try
                    {
                        supportUrl = entryType.InvokeMember("SupportUrl", BindingFlags.GetProperty, null, entry, null)?.ToString()?.Trim();
                    }
                    catch { }

                    target.Add(new RawWinUpdateHistory(null, title, null, null, installedOn, supportUrl));
                }
                catch { }
                finally
                {
                    if (entry != null && Marshal.IsComObject(entry)) Marshal.ReleaseComObject(entry);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Skip("WUA COM история обновлений: " + ex.Message);
        }
        finally
        {
            if (history != null && Marshal.IsComObject(history)) Marshal.ReleaseComObject(history);
            if (searcher != null && Marshal.IsComObject(searcher)) Marshal.ReleaseComObject(searcher);
            if (session != null && Marshal.IsComObject(session)) Marshal.ReleaseComObject(session);
        }
    }

    private static void ReadWmiHistory(List<RawWinUpdateHistory> target)
    {
        Wmi.TryQuery("SELECT HotFixID, Description, InstalledOn FROM Win32_QuickFixEngineering", row =>
        {
            string kb = Wmi.Str(row, "HotFixID");
            string desc = Wmi.Str(row, "Description");
            string installedOnRaw = Wmi.Str(row, "InstalledOn");
            if (kb.Length > 0)
                target.Add(new RawWinUpdateHistory(kb, null, desc, installedOnRaw));
        });
    }
}
