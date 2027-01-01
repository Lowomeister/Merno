// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Merno.Core;

public class DeviceProblem { public string Name = "", Class = "", Problem = "", HwId = "", Maker = ""; public int Code; }
public class DriverInfo { public string Device = "", DeviceId = "", Class = "", Version = "", Date = "", Provider = "", Inf = ""; }
public class DriverUpdate
{
    public string Id = "", Title = "", Class = "", Date = "", Size = "", Raw = "";
    public string Description = "", Manufacturer = "", Model = "", Provider = "", Version = "";
}
public sealed record DriverPackageStatus(DriverInfo Driver, bool IsActive, bool IsSuperseded, string? SupersededByInf);

/// <summary>Драйверы: проблемные устройства, установленные драйверы и обновления через Центр обновления Windows.</summary>
public static class Drivers
{
    static List<JsonElement> Json(string output)
    {
        var res = new List<JsonElement>();
        var s = output?.Trim();
        if (string.IsNullOrEmpty(s) || (s[0] != '[' && s[0] != '{')) return res;
        try
        {
            using var doc = JsonDocument.Parse(s);
            if (doc.RootElement.ValueKind == JsonValueKind.Array) foreach (var e in doc.RootElement.EnumerateArray()) res.Add(e.Clone());
            else res.Add(doc.RootElement.Clone());
        }
        catch (Exception ex) { Log.Warn("Драйверы: не удалось получить список: "
 + ex.Message); }
        return res;
    }
    static string Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";

    // ---------- человеческие названия вместо кодов оборудования ----------
    static readonly System.Text.RegularExpressions.Regex TechRx = new(
        @"\\|VEN_|DEV_|VID_|PID_|^(ACPI|PCI|USB|HID|HDAUDIO|ROOT|SWD|BTH|BTHENUM|DISPLAY|SCSI|STORAGE|INTELAUDIO)\b|\{[0-9A-Fa-f-]{8,}\}",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex GenericRx = new(
        @"^(PCI[ -]?(Device|устройство)|Unknown( device)?|Неизвестное устройство|Базовое системное устройство|Base System Device|USB Device|Устройство USB|Запоминающее устройство|PCI Simple Communications Controller|PCI Memory Controller|SM Bus Controller|Other PCI Bridge Device)\.?$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Название похоже на код оборудования, а не на имя.</summary>
    public static bool IsTechName(string s) => string.IsNullOrWhiteSpace(s) || TechRx.IsMatch(s.Trim()) || GenericRx.IsMatch(s.Trim());

    static string ClassLabel(string cls, string id)
    {
        string c = (cls ?? "").Trim().ToLowerInvariant();
        string i = (id ?? "").TrimStart().ToUpperInvariant();
        if (c.Length == 0)
            c = i.StartsWith("HDAUDIO") || i.StartsWith("INTELAUDIO") ? "media" : i.StartsWith("USB") ? "usb" : i.StartsWith("ACPI") ? "system"
              : i.StartsWith("BTH") ? "bluetooth" : i.StartsWith("HID") ? "hidclass" : "";
        return c switch
        {
            "media" or "audioendpoint" => "Звуковое устройство",
            "net" => "Сетевой адаптер",
            "display" => "Видеокарта",
            "usb" => "Устройство USB",
            "system" or "firmware" or "softwarecomponent" or "extension" or "processor" => "Системное устройство",
            "bluetooth" => "Устройство Bluetooth",
            "hidclass" or "keyboard" or "mouse" => "Устройство ввода",
            "camera" or "image" => "Камера",
            "monitor" => "Монитор",
            "printer" or "printqueue" => "Принтер",
            "diskdrive" or "scsiadapter" or "hdc" => "Диск",
            _ => "Неизвестное устройство"
        };
    }

    static readonly string[] VendorJunk = { "(R)", "(TM)", "®", "™", "Corporation", "Corp.", "Corp", "Semiconductor", "Co., Ltd.", "Co.,Ltd.", "Co.,Ltd", "Co. Ltd.", "Co., Ltd",
        "Inc.", "Inc", "Incorporated", "Technologies", "Technology", "Limited", "Ltd.", "Ltd", "GmbH", "International", "Electronics", "Microelectronics" };

    /// <summary>«Realtek Semiconductor Corp.» → «Realtek». Пусто — производитель неизвестен или это сама Windows.</summary>
    public static string NiceVendor(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return "";
        string s = v.Trim();
        if (s.StartsWith("(") || s.Contains("Standard", StringComparison.OrdinalIgnoreCase) || s.Contains("Стандарт", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) || s.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) || TechRx.IsMatch(s)) return "";
        foreach (var j in VendorJunk) s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<![\w])" + System.Text.RegularExpressions.Regex.Escape(j) + @"(?![\w])", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s.Replace(",", " "), @"\s+", " ").Trim(' ', '.', '-', ',');
        if (s.Length == 0) return "";
        string l = s.ToLowerInvariant();
        if (l.StartsWith("advanced micro devices") || l == "amd") return "AMD";
        if (l == "intel") return "Intel";
        if (l == "nvidia") return "NVIDIA";
        if (l.StartsWith("realtek")) return "Realtek";
        if (l.StartsWith("qualcomm")) return "Qualcomm";
        if (l.StartsWith("mediatek")) return "MediaTek";
        if (l.StartsWith("asustek")) return "ASUS";
        return s;
    }

    /// <summary>Понятное название устройства: своё имя, если оно нормальное, иначе по классу и производителю.</summary>
    public static string NiceDeviceName(string name, string cls, string vendor, string deviceId)
    {
        if (!IsTechName(name)) return name.Trim();
        string label = ClassLabel(cls, string.IsNullOrWhiteSpace(deviceId) ? name : deviceId);
        string v = NiceVendor(vendor);
        return v.Length > 0 ? $"{label} ({v})" : label;
    }

    static string? UpdateKind(string? cls) => (cls ?? "").Trim().ToLowerInvariant() switch
    {
        "media" or "audioendpoint" => "драйвер звука",
        "net" => "драйвер сети",
        "display" => "драйвер видеокарты",
        "bluetooth" => "драйвер Bluetooth",
        "usb" => "драйвер USB",
        "firmware" => "обновление прошивки",
        "camera" or "image" => "драйвер камеры",
        "hidclass" or "keyboard" or "mouse" => "драйвер устройства ввода",
        "monitor" => "драйвер монитора",
        "printer" or "printqueue" => "драйвер принтера",
        "scsiadapter" or "hdc" or "diskdrive" => "драйвер диска",
        "system" or "extension" or "softwarecomponent" or "processor" or "" => "системный драйвер",
        _ => null
    };

    /// <summary>«Realtek Semiconductor Corp. - Extension - 10.0.22621.1» → «Realtek — системный драйвер».</summary>
    public static string NiceUpdateTitle(string title, string cls)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Драйвер";
        var parts = title.Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        // версия в конце: «10.0.22621.1», «v1.2.3»
        if (parts.Count > 1 && System.Text.RegularExpressions.Regex.IsMatch(parts[^1], @"^v?\d+(\.\d+){1,}\S*$")) parts.RemoveAt(parts.Count - 1);
        string vendor = parts.Count > 0 ? NiceVendor(parts[0]) : "";
        string? kind = UpdateKind(cls);
        string? mid = parts.Count > 1 ? parts[1] : null;
        // середина — не класс, а название изделия («Intel(R) Wi-Fi 6 AX201») — тогда оставляем его
        if (mid != null && UpdateKind(mid) == null && !TechRx.IsMatch(mid) && !System.Text.RegularExpressions.Regex.IsMatch(mid, @"^(HIDClass|SCSIAdapter|Ports|Sensor|Printer|PrintQueue|Net|Media|Display|Bluetooth|Camera|Image|Monitor|System|Extension|Firmware|USB|Processor|SoftwareComponent|HDC|DiskDrive|Keyboard|Mouse|Biometric|WPD|Volume|MEDIA|AudioEndpoint)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return vendor.Length > 0 && !mid.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? $"{vendor}: {mid}" : mid;
        if ((kind == null || string.IsNullOrWhiteSpace(cls)) && mid != null) kind = UpdateKind(mid) ?? kind;
        kind ??= "драйвер";
        if (vendor.Length == 0) return char.ToUpperInvariant(kind[0]) + kind[1..];
        return $"{vendor}: {kind}";
    }

    /// <summary>Краткое описание обновления драйвера на русском: за что отвечает устройство и на что влияет обновление.</summary>
    public static (string What, string Impact) DescribeDriverUpdate(DriverUpdate u)
    {
        if (u == null)
            return ("Драйвер устройства: связывает оборудование с Windows и обеспечивает его корректную работу.",
                    "Исправления ошибок, стабильности и совместимости с текущей версией Windows.");

        string cls = (u.Class ?? "").Trim().ToLowerInvariant();
        string hay = $"{u.Title} {u.Model} {u.Raw}".ToLowerInvariant();
        string maker = NiceVendor(u.Manufacturer);
        if (maker.Length == 0) maker = NiceVendor(u.Provider);
        string Label(string baseName) => maker.Length > 0 ? $"{baseName} ({maker})" : baseName;

        bool Has(params string[] tokens) => tokens.Any(t => hay.Contains(t, StringComparison.Ordinal));
        bool HasWord(string pattern) => Regex.IsMatch(hay, pattern, RegexOptions.IgnoreCase);

        (string What, string Impact) result;
        if (cls == "display" || (cls is "" or "extension" or "softwarecomponent" && Has("geforce", "radeon", "graphics", "display", "video", "rtx", "gtx", "arc a", "uhd", "iris xe", "видеокарт")))
            result = ($"{Label("Видеокарта")}: отвечает за вывод изображения, графику в играх и аппаратное ускорение видео.",
                      "Исправления стабильности, производительности и совместимости; при установке экран может ненадолго моргнуть.");
        else if (cls is "media" or "audioendpoint" || (cls is "" or "extension" or "softwarecomponent" && Has("audio", "sound", "nahimic", "dolby", "microphone", "звук")))
            result = ($"{Label("Аудиоустройство")}: отвечает за вывод звука в динамиках/наушниках и работу микрофона.",
                      "Исправления качества и стабильности звука; во время установки звук может ненадолго пропасть.");
        else if (cls == "net" || (cls is "" or "extension" or "softwarecomponent" && Has("wi-fi", "wifi", "ethernet", "wireless", "network", "802.11", "gigabit", "lan", "killer", "сеть")))
            result = ($"{Label("Сетевой адаптер")}: отвечает за подключение к интернету и локальной сети (Wi-Fi или кабель).",
                      "Улучшение стабильности и скорости соединения; во время установки интернет может ненадолго пропасть.");
        else if (cls == "bluetooth" || (cls is "" or "extension" or "softwarecomponent" && Has("bluetooth")))
            result = ($"{Label("Адаптер Bluetooth")}: отвечает за беспроводное подключение наушников, колонок, геймпадов и другой периферии.",
                      "Исправления стабильности сопряжения и работы подключённых Bluetooth-устройств.");
        else if (cls is "scsiadapter" or "hdc" or "diskdrive" || (cls is "" or "extension" or "softwarecomponent" or "system" && Has("nvme", "sata", "ahci", "raid", "storage", "ssd", "scsi", "rst")))
            result = ($"{Label("Контроллер накопителей")}: отвечает за работу дисков SSD/HDD и обмен данными с системой.",
                      "Исправления надёжности, производительности и совместимости накопителей; может потребоваться перезагрузка.");
        else if (cls == "usb" || (cls is "" or "extension" or "softwarecomponent" or "system" && (HasWord(@"\busb\b") || Has("xhci", "thunderbolt", "type-c"))))
            result = ($"{Label("Контроллер USB")}: отвечает за работу портов USB и подключение внешних устройств.",
                      "Исправления совместимости и стабильности питания и передачи данных по USB.");
        else if (cls is "camera" or "image" || Has("camera", "webcam", "scanner", "камера"))
            result = ($"{Label("Камера или сканер")}: отвечает за видеозахват, звонки или сканирование.",
                      "Исправления качества изображения и стабильности работы устройства.");
        else if (cls == "monitor" || Has("monitor", "монитор"))
            result = ($"{Label("Монитор")}: задаёт поддерживаемые разрешения, частоту обновления и цветовой профиль экрана.",
                      "Уточнение режимов отображения и улучшение совместимости с системой.");
        else if (cls == "biometric" || Has("biometric", "fingerprint", "windows hello", "отпечат"))
            result = ($"{Label("Биометрический датчик")}: отвечает за вход по отпечатку пальца или лицу (Windows Hello).",
                      "Исправления надёжности распознавания и безопасности входа.");
        else if (cls is "printer" or "printqueue" || Has("printer", "printqueue", "принтер"))
            result = ($"{Label("Принтер")}: отвечает за отправку и корректное форматирование документов для печати.",
                      "Исправления совместимости и стабильности очереди печати.");
        else if (cls == "firmware" || Has("firmware", "bios", "uefi", "прошивк"))
            result = ($"{Label("Прошивка устройства (BIOS/UEFI)")}: низкоуровневое ПО, управляющее оборудованием до запуска Windows.",
                      "Важные исправления безопасности, питания и стабильности; не выключайте компьютер во время обновления.");
        else if (cls is "hidclass" or "keyboard" or "mouse" || Has("keyboard", "mouse", "touchpad", "trackpad", "клавиатур", "мыш", "тачпад") || HasWord(@"\bhid\b"))
            result = ($"{Label("Устройство ввода")}: отвечает за работу клавиатуры, мыши, тачпада или игрового контроллера.",
                      "Исправления отклика, жестов и совместимости устройства.");
        else if (cls is "system" or "processor" or "extension" or "softwarecomponent" || Has("chipset", "чипсет", "acpi", "smbus", "management engine", "serial io", "i2c", "spi", "gpio", "dptf", "dynamic tuning", "processor", "процессор"))
            result = ($"{Label("Системный компонент / чипсет")}: обеспечивает согласованную работу материнской платы, процессора, питания и шин.",
                      "Исправления стабильности системы, управления питанием и совместимости компонентов.");
        else
            result = ($"{Label("Драйвер устройства")}: связывает оборудование с Windows и обеспечивает его корректную работу.",
                      "Исправления ошибок, стабильности и совместимости с текущей версией Windows.");

        string desc = Regex.Replace(u.Description ?? "", @"\s+", " ").Trim();
        if (desc.Length > 0
            && !string.Equals(desc, (u.Raw ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(desc, (u.Title ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
            && !desc.Contains("driver update released in", StringComparison.OrdinalIgnoreCase)
            && !desc.StartsWith("Install this update to resolve issues", StringComparison.OrdinalIgnoreCase))
        {
            if (desc.Length > 140) desc = desc[..137].TrimEnd() + "…";
            result = (result.What, $"{result.Impact} ({desc})");
        }

        return result;
    }

    /// <summary>Название обновления Windows без кодов KB и «для систем x64».</summary>
    public static string CleanWinTitle(string t)
    {
        if (string.IsNullOrWhiteSpace(t)) return t;
        var rx = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        string s = System.Text.RegularExpressions.Regex.Replace(t, @"\s*[-–]?\s*\(?\bKB\s?\d{6,8}\b\)?", "", rx);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+(for|для)\s+(систем\s+на\s+базе\s+процессоров\s+)?(x64|x86|ARM64)(-based Systems)?", "", rx);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*\((Version|Версия)\s[\d.]+\)", "", rx);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\(\s*\)", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"(\s*[—–-]\s*){2,}", ", ");   // «— —» после вырезанного KB
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '–', '—', ',');
        return s.Length > 0 ? s : t;
    }

    // Коды ошибок Диспетчера устройств, понятные человеку
    static string ProblemText(int code) => code switch
    {
        28 => "Драйвер не установлен",
        1 or 18 => "Драйвер работает неправильно, переустановите его",
        10 => "Устройство не запускается",
        22 => "Устройство отключено",
        31 or 39 => "Драйвер повреждён или не установлен",
        43 => "Устройство сломалось или работает с ошибкой",
        45 => "Устройство сейчас не подключено",
        52 => "Windows не может проверить цифровую подпись драйвера",
        _ => "Устройство работает с ошибкой"
    };

    /// <summary>Проблемные устройства и подключённая игровая периферия за один проход Win32_PnPEntity (вместо двух отдельных запросов WMI).</summary>
    public static (List<DeviceProblem> Problems, List<GearApp> Gear) ProblemsAndGear()
    {
        var problems = new List<DeviceProblem>();
        var gearLines = new List<string>();
        bool wmiOk = Wmi.TryQuery("SELECT Name, DeviceID, Manufacturer, PNPClass, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 45", row =>
        {
            int code = Wmi.Int(row, "ConfigManagerErrorCode", 0);
            if (code == 45) return;
            string deviceId = Wmi.Str(row, "DeviceID");
            string pnpClass = Wmi.Str(row, "PNPClass");
            string name = Wmi.Str(row, "Name");

            if (code != 0 && code != 22)
            {
                var (hw, maker) = HwId(deviceId);
                problems.Add(new DeviceProblem
                {
                    Name = NiceDeviceName(name, pnpClass, Wmi.Str(row, "Manufacturer"), deviceId),
                    Class = pnpClass,
                    Code = code,
                    Problem = ProblemText(code),
                    HwId = hw,
                    Maker = maker
                });
            }

            if (deviceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)
                || deviceId.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("Mouse", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("Keyboard", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("HIDClass", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("AudioEndpoint", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("MEDIA", StringComparison.OrdinalIgnoreCase))
            {
                gearLines.Add(deviceId + "|" + name);
            }
        });

        if (!wmiOk)
        {
            var (psCode, o) = Sh.PS("Get-PnpDevice -PresentOnly -ErrorAction Stop | Where-Object { $_.InstanceId -match '^(USB|HID)\\\\' -or $_.Class -in 'Mouse','Keyboard','HIDClass','AudioEndpoint','MEDIA' } | ForEach-Object { $_.InstanceId + '|' + $_.FriendlyName }", 60_000);
            if (psCode != 0) Log.Skip("Периферия (PowerShell): " + (string.IsNullOrWhiteSpace(o) ? $"код {psCode}" : o));
            else gearLines.AddRange(o.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        }

        return (problems, ParseGearLines(gearLines));
    }
    /// <summary>Устройства с жёлтым значком в Диспетчере устройств.</summary>
    public static List<DeviceProblem> Problems()
    {
        var list = new List<DeviceProblem>();
        Wmi.TryQuery("SELECT Name, DeviceID, Manufacturer, PNPClass, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0 AND ConfigManagerErrorCode <> 45 AND ConfigManagerErrorCode <> 22", row =>
        {
            int code = Wmi.Int(row, "ConfigManagerErrorCode");
            if (code is 0 or 22 or 45) return;
            string deviceId = Wmi.Str(row, "DeviceID");
            string pnpClass = Wmi.Str(row, "PNPClass");
            var (hw, maker) = HwId(deviceId);
            list.Add(new DeviceProblem
            {
                Name = NiceDeviceName(Wmi.Str(row, "Name"), pnpClass, Wmi.Str(row, "Manufacturer"), deviceId),
                Class = pnpClass,
                Code = code,
                Problem = ProblemText(code),
                HwId = hw,
                Maker = maker
            });
        });
        return list;
    }

    // Самые частые производители по коду PCI/USB. Остальное человек найдёт поиском по коду устройства.
    static readonly Dictionary<string, string> Makers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["8086"] = "Intel", ["8087"] = "Intel", ["10DE"] = "NVIDIA", ["1002"] = "AMD", ["1022"] = "AMD",
        ["10EC"] = "Realtek", ["0BDA"] = "Realtek", ["14E4"] = "Broadcom", ["0A5C"] = "Broadcom",
        ["168C"] = "Qualcomm Atheros", ["17CB"] = "Qualcomm", ["0CF3"] = "Qualcomm Atheros", ["14C3"] = "MediaTek", ["0E8D"] = "MediaTek",
        ["1B21"] = "ASMedia", ["1106"] = "VIA", ["197B"] = "JMicron", ["1217"] = "O2Micro", ["1180"] = "Ricoh",
        ["1969"] = "Qualcomm Atheros (Killer)", ["1912"] = "Renesas", ["144D"] = "Samsung", ["15B7"] = "SanDisk / WD", ["1C5C"] = "SK hynix",
        ["046D"] = "Logitech", ["1532"] = "Razer", ["1038"] = "SteelSeries", ["0951"] = "HyperX", ["1B1C"] = "Corsair", ["04F3"] = "Elan", ["06CB"] = "Synaptics",
        ["80EE"] = "VirtualBox", ["15AD"] = "VMware", ["1AF4"] = "Red Hat VirtIO", ["1414"] = "Microsoft Hyper-V",
    };

    /// <summary>Код устройства для поиска драйвера («PCI\VEN_8086&amp;DEV_A370» → «VEN_8086&amp;DEV_A370») и производитель по нему.</summary>
    internal static (string Id, string Maker) HwId(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return ("", "");
        var m = System.Text.RegularExpressions.Regex.Match(deviceId, @"(?:VEN|VID)_([0-9A-F]{4})&(?:DEV|PID)_([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success) return (m.Value.ToUpperInvariant(), Makers.TryGetValue(m.Groups[1].Value, out var mk) ? mk : "");
        // ACPI\INT33A1, HID\ELAN0001 — код без производителя в таблице, но поиск по нему тоже работает
        var a = System.Text.RegularExpressions.Regex.Match(deviceId, @"^(?:ACPI|HID)\\([A-Z0-9]{4,8})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return a.Success ? (a.Groups[1].Value.ToUpperInvariant(), "") : ("", "");
    }

    /// <summary>Поиск драйвера по коду устройства (без Яндекса).</summary>
    public static string HwSearchUrl(string hwId) => "https://www.google.com/search?q=" + Uri.EscapeDataString(hwId + " driver");

    /// <summary>Драйверы главных устройств: видеокарта, сеть, звук, Bluetooth.</summary>
    public static List<DriverInfo> Installed() => InstalledOrNull() ?? new();

    /// <summary>Ответ ConvertTo-Json годится: пусто при коде 0 (ничего не нашлось) или JSON.</summary>
    internal static bool ListAnswerOk(int code, string output)
    {
        string t = (output ?? "").Trim();
        if (t.Length == 0) return code == 0;
        return t[0] == '[' || t[0] == '{';
    }

    /// <summary>null — список получить не удалось (WMI недоступен). Пустой список — драйверов
    /// не от Microsoft нет: это не ошибка.</summary>
    public static List<DriverInfo>? InstalledOrNull()
    {
        string Cls(string c) => c switch { "DISPLAY" => "Видеокарта", "NET" => "Сеть", "MEDIA" => "Звук", "BLUETOOTH" => "Bluetooth", _ => c };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<DriverInfo>();
        bool ok = Wmi.TryQuery("SELECT DeviceName, DeviceID, DeviceClass, DriverVersion, DriverDate, DriverProviderName, InfName FROM Win32_PnPSignedDriver WHERE DeviceClass = 'DISPLAY' OR DeviceClass = 'NET' OR DeviceClass = 'MEDIA' OR DeviceClass = 'BLUETOOTH'", row =>
        {
            string name = Wmi.Str(row, "DeviceName");
            string provider = Wmi.Str(row, "DriverProviderName");
            if (string.IsNullOrEmpty(name) || string.Equals(provider, "Microsoft", StringComparison.OrdinalIgnoreCase)) return;
            string devClass = Wmi.Str(row, "DeviceClass");
            string deviceId = Wmi.Str(row, "DeviceID");
            if (!seen.Add($"{devClass}|{name}|{deviceId}")) return;
            var dt = Wmi.Date(row, "DriverDate");
            list.Add(new DriverInfo
            {
                Device = name,
                DeviceId = deviceId,
                Class = Cls(devClass),
                Version = Wmi.Str(row, "DriverVersion"),
                Date = dt.HasValue ? dt.Value.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture) : "",
                Provider = provider,
                Inf = Wmi.Str(row, "InfName")
            });
        });
        if (!ok) return null;
        AppendMissingDisplayAdapters(list);
        return list.OrderBy(d => d.Class, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Device, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static readonly Regex VirtualDisplayRx = new(
        "Remote|Virtual|Parsec|Meta|Mirage|DisplayLink|Indirect",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex UnboundDisplayNameRx = new(
        @"Basic Display|Базовый видеоадаптер|Video Controller|Видеоконтроллер|VGA|Display Adapter",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>True when a PnP entry represents a physical PCI display controller (even without a vendor driver).</summary>
    internal static bool IsPhysicalDisplayDevice(string? deviceId, string? pnpClass, string? name)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        if (!deviceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(name) && VirtualDisplayRx.IsMatch(name)) return false;
        if (string.Equals(pnpClass, "Display", StringComparison.OrdinalIgnoreCase)) return true;
        return !string.IsNullOrEmpty(name) && UnboundDisplayNameRx.IsMatch(name);
    }

    /// <summary>True when the GPU is currently running on Microsoft's fallback basic display driver.</summary>
    internal static bool IsBasicDisplayAdapter(string? name, string? service = null) =>
        (!string.IsNullOrEmpty(service) && string.Equals(service, "BasicDisplay", StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrEmpty(name) && Regex.IsMatch(name, "Basic Display|Базовый видеоадаптер", RegexOptions.IgnoreCase));

    /// <summary>Human-readable fallback GPU name when Windows has no vendor driver (after DDU or before driver install).</summary>
    internal static string FormatFallbackGpuName(string? name, string? deviceId, bool isBasicDisplay)
    {
        string suffix = isBasicDisplay ? "базовый драйвер" : "без драйвера";
        var (_, maker) = HwId(deviceId ?? "");
        if (!string.IsNullOrEmpty(maker)) return $"{maker} ({suffix})";
        if (!string.IsNullOrWhiteSpace(name) && !IsTechName(name)) return $"{name.Trim()} ({suffix})";
        return $"Видеокарта ({suffix})";
    }

    /// <summary>Appends PCI display adapters missing from Win32_PnPSignedDriver (no driver after DDU, or Microsoft Basic Display Adapter).</summary>
    internal static void AppendMissingDisplayAdapters(List<DriverInfo> list)
    {
        var existingIds = new HashSet<string>(
            list.Where(d => d.Class == "Видеокарта" && !string.IsNullOrWhiteSpace(d.DeviceId)).Select(d => d.DeviceId),
            StringComparer.OrdinalIgnoreCase);

        Wmi.TryQuery("SELECT Name, DeviceID, PNPClass, Service, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE DeviceID LIKE 'PCI\\\\%'", row =>
        {
            string deviceId = Wmi.Str(row, "DeviceID");
            if (string.IsNullOrWhiteSpace(deviceId) || existingIds.Contains(deviceId)) return;
            string pnpClass = Wmi.Str(row, "PNPClass");
            string name = Wmi.Str(row, "Name");
            if (!IsPhysicalDisplayDevice(deviceId, pnpClass, name)) return;

            string service = Wmi.Str(row, "Service");
            bool isBasic = IsBasicDisplayAdapter(name, service);
            var (_, maker) = HwId(deviceId);
            existingIds.Add(deviceId);
            list.Add(new DriverInfo
            {
                Device = FormatFallbackGpuName(name, deviceId, isBasic),
                DeviceId = deviceId,
                Class = "Видеокарта",
                Version = "",
                Date = "",
                Provider = maker,
                Inf = ""
            });
        });
    }

    /// <summary>Материнская плата (или модель ноутбука) и ссылка на поиск драйверов на сайте производителя.</summary>
    public static (string? Title, string? Url) Board(bool laptop)
    {
        string bMaker = "", bModel = "", pMaker = "", pModel = "";
        Wmi.TryQuery("SELECT Manufacturer, Product FROM Win32_BaseBoard", row =>
        {
            if (bMaker.Length == 0 && bModel.Length == 0) { bMaker = Wmi.Str(row, "Manufacturer"); bModel = Wmi.Str(row, "Product"); }
        });
        Wmi.TryQuery("SELECT Vendor, Name FROM Win32_ComputerSystemProduct", row =>
        {
            if (pMaker.Length == 0 && pModel.Length == 0) { pMaker = Wmi.Str(row, "Vendor"); pModel = Wmi.Str(row, "Name"); }
        });
        // у ноутбуков драйверы ищут по модели ноутбука, у ПК — по плате
        string maker = laptop ? pMaker : bMaker, model = laptop ? pModel : bModel;
        bool junk(string s) => string.IsNullOrWhiteSpace(s) || s.Contains("O.E.M", StringComparison.OrdinalIgnoreCase) || s.Contains("To be filled", StringComparison.OrdinalIgnoreCase)
                               || s.Equals("Default string", StringComparison.OrdinalIgnoreCase) || s.Equals("System Product Name", StringComparison.OrdinalIgnoreCase);
        if (junk(model)) { maker = bMaker; model = bModel; }
        if (junk(model)) return (null, null);
        string m = maker.ToLowerInvariant();        string? site = m.Contains("asus") ? "asus.com" : m.Contains("micro-star") || m.Contains("msi") ? "msi.com" : m.Contains("gigabyte") ? "gigabyte.com"
                    : m.Contains("asrock") ? "asrock.com" : m.Contains("lenovo") ? "lenovo.com" : m.StartsWith("hp") || m.Contains("hewlett") ? "hp.com"
                    : m.Contains("dell") ? "dell.com" : m.Contains("acer") ? "acer.com" : m.Contains("huawei") ? "consumer.huawei.com" : null;
        string nice = (maker.Replace("Micro-Star International Co., Ltd.", "MSI").Replace("ASUSTeK COMPUTER INC.", "ASUS").Replace("Gigabyte Technology Co., Ltd.", "Gigabyte")
                      + " " + model).Trim();
        string q = Uri.EscapeDataString($"{nice} drivers download" + (site != null ? $" site:{site}" : ""));
        return (nice, "https://www.google.com/search?q=" + q);
    }

    /// <summary>Wheel — руль, педали, КПП: показываются отдельной карточкой.</summary>
    public sealed record GearApp(string Brand, string App, string Url, bool Wheel = false);

    static string Find(string q) => "https://www.google.com/search?q=" + Uri.EscapeDataString(q);

    // рули: у Logitech тот же VID, что у мышей, — руль узнаём по коду модели (PID)
    static readonly string[] LogiWheelPids = { "C24F", "C260", "C261", "C262", "C266", "C267", "C268", "C26D", "C26E", "C272", "C294", "C298", "C299", "C29A", "C29B", "C29C" };
    static readonly GearApp LogiWheel = new("Logitech", "Logitech G HUB (руль)", "https://www.logitechg.com/innovation/g-hub.html", true);
    static readonly (string Vid, GearApp App)[] WheelByVid =
    {
        ("346E", new("MOZA Racing", "MOZA Pit House", Find("MOZA Pit House download site:mozaracing.com"), true)),
        ("0EB7", new("Fanatec", "Драйвер Fanatec", Find("Fanatec wheel driver download site:fanatec.com"), true)),
        ("044F", new("Thrustmaster", "Драйвер Thrustmaster", "https://support.thrustmaster.com/", true)),
        ("2433", new("Asetek SimSports", "Asetek RaceHub", Find("Asetek RaceHub download"), true)),
    };
    // у этих брендов чипы общие (STMicro и т. п.) — узнаём по названию устройства
    static readonly (string Name, GearApp App)[] WheelByName =
    {
        ("Simagic", new("Simagic", "SimPro Manager", Find("Simagic SimPro Manager download"), true)),
        ("Simucube", new("Simucube", "Simucube Tuner", Find("Simucube Tuner download site:simucube.com"), true)),
        ("Cammus", new("Cammus", "Программа Cammus", Find("Cammus wheel software download"), true)),
        ("PXN", new("PXN", "Программа PXN", Find("PXN wheel driver download"), true)),
        ("Ardor Silverstone", new("Ardor Gaming", "Программа руля Ardor", Find("Ardor Gaming Silverstone driver download"), true)),
        ("Heusinkveld", new("Heusinkveld", "SmartControl", Find("Heusinkveld SmartControl download"), true)),
        ("Moza", new("MOZA Racing", "MOZA Pit House", Find("MOZA Pit House download site:mozaracing.com"), true)),
    };

    // код производителя USB (VID) → фирменная программа. HP (03F0) не берём: под ним и принтеры
    static readonly (string Vid, GearApp App)[] GearByVid =
    {
        ("046D", new("Logitech", "Logitech G HUB", "https://www.logitechg.com/innovation/g-hub.html")),
        ("1532", new("Razer", "Razer Synapse", "https://www.razer.com/synapse-4")),
        ("1038", new("SteelSeries", "SteelSeries GG", "https://steelseries.com/gg")),
        ("1B1C", new("Corsair", "Corsair iCUE", "https://www.corsair.com/icue")),
        ("0951", new("HyperX", "HyperX NGENUITY", "https://hyperx.com/pages/ngenuity")),
        ("0B05", new("ASUS ROG", "Armoury Crate", "https://www.asus.com/supportonly/armoury%20crate/helpdesk_download/")),
        ("31E3", new("Wooting", "Wootility", "https://wooting.io/wootility")),
        ("09DA", new("Bloody (A4Tech)", "Bloody", "https://www.bloody.com/en/download.php")),
        ("1E7D", new("ROCCAT", "ROCCAT Swarm", "https://support.roccat.com/")),
    };
    // недорогие бренды часто на чужих чипах — узнаём по названию устройства
    static readonly (string Name, GearApp App)[] GearByName =
    {
        ("Dark Project", new("Dark Project", "Программа Dark Project", "https://darkproject.eu/drivers")),
        ("AULA", new("AULA", "Программа AULA", "https://www.google.com/search?q=" + Uri.EscapeDataString("AULA keyboard software download"))),
        ("Ardor", new("Ardor Gaming", "Программа Ardor Gaming", "https://www.google.com/search?q=" + Uri.EscapeDataString("Ardor Gaming software download"))),
        ("Glorious", new("Glorious", "Glorious CORE", "https://www.gloriousgaming.com/pages/glorious-core")),
        ("Redragon", new("Redragon", "Программа Redragon", "https://www.redragonzone.com/")),
        ("Zowie", new("ZOWIE", "ZOWIE (настройка на самой мышке)", "https://zowie.benq.com/")),
    };

    /// <summary>Фирменные программы для подключённых мышей, клавиатур, наушников и рулей.</summary>
    public static List<GearApp> Gear()
    {
        var lines = new List<string>();
        bool wmiOk = Wmi.TryQuery("SELECT DeviceID, Name, PNPClass, ConfigManagerErrorCode FROM Win32_PnPEntity", row =>
        {
            int code = Wmi.Int(row, "ConfigManagerErrorCode", 0);
            if (code == 45) return; // устройство сейчас не подключено
            string id = Wmi.Str(row, "DeviceID");
            string cls = Wmi.Str(row, "PNPClass");
            if (!(id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)
                  || id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)
                  || cls.Equals("Mouse", StringComparison.OrdinalIgnoreCase)
                  || cls.Equals("Keyboard", StringComparison.OrdinalIgnoreCase)
                  || cls.Equals("HIDClass", StringComparison.OrdinalIgnoreCase)
                  || cls.Equals("AudioEndpoint", StringComparison.OrdinalIgnoreCase)
                  || cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase)))
                return;
            lines.Add(id + "|" + Wmi.Str(row, "Name"));
        });

        if (!wmiOk)
        {
            var (psCode, o) = Sh.PS("Get-PnpDevice -PresentOnly -ErrorAction Stop | Where-Object { $_.InstanceId -match '^(USB|HID)\\\\' -or $_.Class -in 'Mouse','Keyboard','HIDClass','AudioEndpoint','MEDIA' } | ForEach-Object { $_.InstanceId + '|' + $_.FriendlyName }", 60_000);
            if (psCode != 0) Log.Skip("Периферия (PowerShell): " + (string.IsNullOrWhiteSpace(o) ? $"код {psCode}" : o));
            else lines.AddRange(o.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        }

        return ParseGearLines(lines);
    }

    static List<GearApp> ParseGearLines(List<string> lines)
    {
        var res = new List<GearApp>();
        foreach (var line in lines)
        {
            var m = System.Text.RegularExpressions.Regex.Match(line, @"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success)
            {
                string vid = m.Groups[1].Value.ToUpperInvariant(), pid = m.Groups[2].Value.ToUpperInvariant();
                if (vid == "046D" && LogiWheelPids.Contains(pid)) res.Add(LogiWheel);
                foreach (var (v, app) in GearByVid.Concat(WheelByVid))
                    if (vid == v) res.Add(app);
            }
            foreach (var (name, app) in GearByName.Concat(WheelByName))
                if (line.Contains(name, StringComparison.OrdinalIgnoreCase)) res.Add(app);
        }
        return res.DistinctBy(a => a.App).ToList();
    }

    private static readonly Regex OemInfRx = new(@"^oem\d+\.inf\z", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>True only for valid third-party DriverStore INF names like oem12.inf.</summary>
    public static bool IsOemInf(string? inf) =>
        !string.IsNullOrWhiteSpace(inf)
        && !inf.Any(char.IsControl)
        && OemInfRx.IsMatch(inf.Trim());

    /// <summary>Parses a 1..4 component numeric driver version (optional leading 'v') into a normalized 4-part Version.</summary>
    internal static bool TryParseDriverVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..].Trim();
        var parts = s.Split('.');
        if (parts.Length is < 1 or > 4) return false;
        int[] nums = new int[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !parts[i].All(char.IsAsciiDigit)) return false;
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i]) || nums[i] < 0)
                return false;
        }
        version = new Version(nums[0], nums[1], nums[2], nums[3]);
        return true;
    }

    /// <summary>Parses a driver date formatted as dd.MM.yyyy, yyyy-MM-dd, or MM/dd/yyyy.</summary>
    internal static bool TryParseDriverDate(string? raw, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        return DateTime.TryParseExact(
            raw.Trim(),
            new[] { "dd.MM.yyyy", "yyyy-MM-dd", "MM/dd/yyyy", "M/d/yyyy" },
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    /// <summary>
    /// Compares freshness conservatively: positive if a is newer than b, negative if older, 0 if equal or indeterminate.
    /// </summary>
    internal static int CompareDriverFreshness(DriverInfo a, DriverInfo b)
    {
        bool hasVa = TryParseDriverVersion(a.Version, out var va);
        bool hasVb = TryParseDriverVersion(b.Version, out var vb);
        if (hasVa && hasVb)
        {
            int cmp = va.CompareTo(vb);
            if (cmp != 0) return cmp;
        }
        bool hasDa = TryParseDriverDate(a.Date, out var da);
        bool hasDb = TryParseDriverDate(b.Date, out var db);
        if (hasDa && hasDb)
        {
            int cmp = da.CompareTo(db);
            if (cmp != 0) return cmp;
        }
        return 0;
    }

    private static string NormalizeGroupPart(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? "" : Regex.Replace(raw.Trim(), @"\s+", " ").ToLowerInvariant();

    /// <summary>
    /// Builds a conservative grouping key from provider, class, and device name.
    /// Returns null when any required field is missing so unrelated packages are never grouped together.
    /// </summary>
    internal static string? DriverGroupKey(DriverInfo d)
    {
        if (d == null || !IsOemInf(d.Inf)) return null;
        string provider = NormalizeGroupPart(d.Provider);
        string cls = NormalizeGroupPart(d.Class);
        string device = NormalizeGroupPart(d.Device);
        if (provider.Length == 0 || cls.Length == 0 || device.Length == 0) return null;
        if (string.Equals(device, NormalizeGroupPart(d.Inf), StringComparison.Ordinal)) return null;
        return $"{provider}|{cls}|{device}";
    }

    /// <summary>
    /// Analyzes third-party oemNN.inf packages to detect superseded duplicates while strictly protecting active drivers.
    /// </summary>
    public static List<DriverPackageStatus> AnalyzePackages(IEnumerable<DriverInfo>? packages, ISet<string>? activeInfs = null)
    {
        var list = (packages ?? Array.Empty<DriverInfo>())
            .Where(d => d != null && IsOemInf(d.Inf))
            .ToList();
        if (list.Count == 0) return new();

        var activeSet = activeInfs != null
            ? new HashSet<string>(activeInfs.Where(IsOemInf).Select(i => i.Trim()), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Deduplicate by INF name while keeping the richest record for comparison.
        var byInf = new Dictionary<string, DriverInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in list)
        {
            string inf = d.Inf.Trim();
            if (!byInf.TryGetValue(inf, out var existing))
            {
                byInf[inf] = d;
                continue;
            }
            if (CompareDriverFreshness(d, existing) > 0)
                byInf[inf] = d;
        }

        // Group unique packages by conservative (provider, class, device) key.
        var supersededBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in byInf.Values
                     .Select(d => (Driver: d, Key: DriverGroupKey(d)))
                     .Where(x => x.Key != null)
                     .GroupBy(x => x.Key!, StringComparer.Ordinal))
        {
            var members = group.Select(x => x.Driver).ToList();
            if (members.Count < 2) continue;

            // Find a strictly newest candidate: it must beat or tie every other member,
            // and never lose to any member.
            DriverInfo? newest = null;
            foreach (var cand in members)
            {
                bool losesToAny = members.Any(other => !ReferenceEquals(other, cand) && CompareDriverFreshness(other, cand) > 0);
                if (losesToAny) continue;
                bool beatsAtLeastOne = members.Any(other => !ReferenceEquals(other, cand) && CompareDriverFreshness(cand, other) > 0);
                if (!beatsAtLeastOne) continue;

                // Prefer an active package when there is a tie at the top.
                if (newest == null || (activeSet.Contains(cand.Inf.Trim()) && !activeSet.Contains(newest.Inf.Trim())))
                    newest = cand;
            }
            if (newest == null) continue;

            string newestInf = newest.Inf.Trim();
            foreach (var m in members)
            {
                string mInf = m.Inf.Trim();
                if (string.Equals(mInf, newestInf, StringComparison.OrdinalIgnoreCase)) continue;
                // Strictly protect active/in-use drivers from being flagged as superseded.
                if (activeSet.Contains(mInf)) continue;
                if (CompareDriverFreshness(newest, m) > 0)
                    supersededBy[mInf] = newestInf;
            }
        }

        var seenOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<DriverPackageStatus>(list.Count);
        foreach (var d in list)
        {
            string inf = d.Inf.Trim();
            if (!seenOut.Add(inf)) continue;
            bool isActive = activeSet.Contains(inf);
            string? byInfName = null;
            bool isSuperseded = !isActive && supersededBy.TryGetValue(inf, out byInfName);
            result.Add(new DriverPackageStatus(byInf[inf], isActive, isSuperseded, isSuperseded ? byInfName : null));
        }
        return result;
    }

    /// <summary>Returns only inactive, superseded oemNN.inf packages safe to pre-select for cleanup.</summary>
    public static List<DriverPackageStatus> SelectSuperseded(IEnumerable<DriverPackageStatus>? statuses) =>
        (statuses ?? Array.Empty<DriverPackageStatus>())
            .Where(s => s != null && s.IsSuperseded && !s.IsActive && IsOemInf(s.Driver?.Inf))
            .ToList();

    /// <summary>Default timestamped backup folder inside Merno data directory.</summary>
    public static string DefaultDriverBackupDir() =>
        Path.Combine(Log.DataDir, "driver-backups", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture));

    /// <summary>
    /// Validates a driver export target folder: must be a local absolute path without traversal,
    /// quotes/control characters, critical system roots, or symlinks/reparse points.
    /// </summary>
    public static (bool Valid, string? FullPath, string? Error) ValidateBackupFolder(string? folder, Func<string, bool>? noReparseCheck = null)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return (false, null, "Не указана папка для резервной копии.");
        if (folder.Any(char.IsControl) || folder.IndexOf('"') >= 0 || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return (false, null, "Путь к папке содержит недопустимые символы.");
        // Reject trailing spaces/dots on raw segments BEFORE trimming.
        foreach (var seg in folder.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".." || seg.EndsWith('.') || seg.EndsWith(' '))
                return (false, null, "Недопустимый сегмент в пути резервной копии.");
        }
        string raw = folder.Trim();
        if (!Path.IsPathFullyQualified(raw))
            return (false, null, "Нужен полный путь к локальной папке.");

        // Reject ADS colons beyond the drive prefix before normalization.
        if (raw.IndexOf(':', 2) >= 0)
            return (false, null, "Путь к папке содержит недопустимые символы.");

        string full;
        try { full = Path.GetFullPath(raw).TrimEnd('\\'); }
        catch { return (false, null, "Не удалось разобрать путь к папке."); }

        if (!SafeFs.IsLocal(full + "\\"))
            return (false, null, "Резервную копию можно сохранять только на локальный диск.");

        string? root = Path.GetPathRoot(full)?.TrimEnd('\\');
        if (string.IsNullOrEmpty(root) || string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return (false, null, "Выбери отдельную папку, а не корень диска.");

        foreach (var sys in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        })
        {
            if (string.IsNullOrWhiteSpace(sys)) continue;
            string normSys = Path.GetFullPath(sys).TrimEnd('\\');
            if (string.Equals(full, normSys, StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(normSys + "\\", StringComparison.OrdinalIgnoreCase))
                return (false, null, "Нельзя сохранять резервную копию в системную папку Windows.");
        }

        var checkReparse = noReparseCheck ?? SafeFs.HasNoReparsePoints;
        if (!checkReparse(full))
            return (false, null, "Путь содержит ссылку (symlink или junction). Выбери обычную папку.");
        if (noReparseCheck == null && Directory.Exists(full) && !SafeFs.IsLocalNoLinks(full))
            return (false, null, "Папка недоступна или содержит символьную ссылку.");

        return (true, full, null);
    }

    /// <summary>
    /// Parses output of `pnputil.exe /enum-drivers` (English or Russian locale) into DriverInfo entries.
    /// Captures all staged third-party oemNN.inf packages, including inactive/superseded versions.
    /// </summary>
    internal static List<DriverInfo> ParsePnpUtilEnumDrivers(string? output)
    {
        var list = new List<DriverInfo>();
        if (string.IsNullOrWhiteSpace(output)) return list;

        string? inf = null;
        string orig = "", provider = "", cls = "", date = "", version = "";

        void Flush()
        {
            if (IsOemInf(inf))
            {
                string device = !string.IsNullOrWhiteSpace(orig) ? orig : (!string.IsNullOrWhiteSpace(cls) ? cls : inf!);
                list.Add(new DriverInfo
                {
                    Inf = inf!.Trim().ToLowerInvariant(),
                    Device = device,
                    Provider = provider,
                    Class = cls,
                    Date = date,
                    Version = version
                });
            }
            inf = null; orig = ""; provider = ""; cls = ""; date = ""; version = "";
        }

        foreach (var raw in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                Flush();
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].Trim().ToLowerInvariant();
            string val = line[(colon + 1)..].Trim();
            if (val.Length == 0) continue;

            if (key.Contains("published name") || key.Contains("опубликованное имя"))
            {
                Flush();
                if (IsOemInf(val)) inf = val;
            }
            else if (key.Contains("original name") || key.Contains("исходное имя"))
                orig = val;
            else if (key.Contains("provider name") || key.Contains("имя поставщика") || key == "provider" || key == "поставщик")
                provider = val;
            else if (key.Contains("class name") || key.Contains("имя класса") || key == "class" || key == "класс")
                cls = val;
            else if (key.Contains("driver version") || key.Contains("версия драйвера"))
            {
                // Format: "04/12/2025 32.0.15.7283" or "12.04.2025 32.0.15.7283"
                var parts = val.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    date = parts[0];
                    version = parts[1];
                }
                else
                {
                    version = val;
                }
            }
        }
        Flush();
        return list;
    }

    /// <summary>Returns ALL active third-party oemNN.inf names across every device class, or null if WMI fails.</summary>
    public static HashSet<string>? ActiveOemInfsOrNull()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool ok = Wmi.TryQuery("SELECT InfName FROM Win32_PnPSignedDriver WHERE InfName IS NOT NULL", row =>
        {
            string inf = Wmi.Str(row, "InfName");
            if (IsOemInf(inf)) set.Add(inf.Trim().ToLowerInvariant());
        });
        return ok ? set : null;
    }

    /// <summary>Lists all third-party oemNN.inf packages staged in DriverStore via pnputil.exe /enum-drivers.</summary>
    public static List<DriverInfo>? DriverStorePackagesOrNull()
    {
        try
        {
            var (code, o) = Sh.Run(Sh.Sys32("pnputil.exe"), "/enum-drivers", 30_000);
            if (code != 0 || string.IsNullOrWhiteSpace(o)) return null;
            return ParsePnpUtilEnumDrivers(o);
        }
        catch (Exception ex)
        {
            Log.Skip("DriverStore (pnputil /enum-drivers): " + ex.Message);
            return null;
        }
    }

    /// <summary>Exports validated oemNN.inf driver packages to a validated local backup folder via pnputil.</summary>
    public static (int Exported, string? Error) ExportPackages(IEnumerable<string>? infNames, string? targetFolder)
    {
        var (okPath, fullPath, pathError) = ValidateBackupFolder(targetFolder);
        if (!okPath || string.IsNullOrEmpty(fullPath))
            return (0, pathError ?? "Недопустимая папка для резервной копии.");

        var validInfs = (infNames ?? Array.Empty<string>())
            .Where(IsOemInf)
            .Select(i => i.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (validInfs.Count == 0)
            return (0, "Не выбрано ни одного корректного пакета oem.inf.");

        using var operation = SystemOperation.TryEnter();
        if (operation == null) return (0, SystemOperation.BusyMessage);

        try
        {
            Directory.CreateDirectory(fullPath);
            if (!SafeFs.HasNoReparsePoints(fullPath) || !SafeFs.IsLocalNoLinks(fullPath))
                return (0, "Папка резервной копии содержит ссылку. Операция остановлена.");
        }
        catch (Exception ex)
        {
            return (0, "Не удалось создать папку резервной копии: " + ex.Message);
        }

        int exported = 0;
        var failed = new List<string>();
        foreach (var inf in validInfs)
        {
            Log.Write($"Сохраняю резервную копию драйвера: {inf} -> {fullPath}");
            var (code, o) = Sh.Run(Sh.Sys32("pnputil.exe"), $"/export-driver {inf} \"{fullPath}\"", 180_000);
            if (code == 0)
            {
                exported++;
                Log.Ok($"Копия драйвера сохранена: {inf}");
            }
            else
            {
                failed.Add(inf);
                Log.Warn($"Не удалось сохранить копию драйвера {inf}: {o}");
            }
        }

        if (failed.Count > 0)
            return (exported, $"Не удалось сохранить копию для: {string.Join(", ", failed.Take(6))}.");
        return (exported, null);
    }

    /// <summary>Удалить сторонний драйвер (oemNN.inf) из системы. Устройство откатится на драйвер Windows. null — успех.</summary>
    public static string? Remove(DriverInfo d)
    {
        if (d == null) return "Драйвер не найден.";
        if (!IsOemInf(d.Inf))
            return "Это драйвер Windows, его удалять не нужно.";
        string inf = d.Inf.Trim();
        using var operation = SystemOperation.TryEnter();
        if (operation == null) return SystemOperation.BusyMessage;
        Log.Write($"Удаляю драйвер: {d.Device} ({inf}, {d.Provider} {d.Version})");
        var (code, o) = Sh.Run(Sh.Sys32("pnputil.exe"), $"/delete-driver {inf} /uninstall /force", 180_000);
        // 3010 — готово, нужна перезагрузка
        if (code == 0 || code == 3010) { Log.Ok($"Драйвер удалён: {d.Device} (код {code})"); return null; }
        string details = (o ?? "").Trim();
        Log.Warn($"Драйвер «{d.Device}» ({inf}) удалить не получилось (код {code}): {details}");
        if (details.Contains("One or more devices are presently installed", StringComparison.OrdinalIgnoreCase))
            return "Этот пакет драйвера всё ещё используется устройством, поэтому Windows не дала его удалить. Попробуй повторить в безопасном режиме («Инструменты»). Подробности записаны в журнал.";
        return "Windows не разрешила удалить этот пакет драйвера. Попробуй повторить в безопасном режиме («Инструменты»). Подробности записаны в журнал.";
    }

    /// <summary>Поиск обновлений драйверов в Центре обновления Windows (может занять 1–3 минуты).</summary>
    public static (List<DriverUpdate> List, string? Error) FindUpdates()
    {
        var (code, o) = Sh.PS(@"try {
  $ErrorActionPreference = 'Stop'
  $s = New-Object -ComObject Microsoft.Update.Session
  $r = $s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Driver' and IsHidden=0"")
  if ([int]$r.ResultCode -ne 2) { 'ERR:search'; return }
  $items = @($r.Updates | ForEach-Object { [pscustomobject]@{
      Id = $_.Identity.UpdateID; Title = $_.Title; Class = $_.DriverClass
      Date = $(if ($_.DriverVerDate) { ([datetime]$_.DriverVerDate).ToString('dd.MM.yyyy') } else { '' })
      Size = [math]::Round($_.MaxDownloadSize / 1MB, 1) } })
  ConvertTo-Json -InputObject $items -Compress
} catch { 'ERR:search' }", 300_000);
        const string failure = "Не удалось найти обновления драйверов. Попробуй позже.";
        if (code != 0 || !o.StartsWith('['))
        {
            Log.Warn($"Поиск драйверов не завершён, код PowerShell {code}.");
            return (new(), o == Sh.TimedOut ? "Windows долго не отвечает. Попробуй позже." : failure);
        }
        try
        {
            using var doc = JsonDocument.Parse(o);
            var list = new List<DriverUpdate>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || !Guid.TryParseExact(Str(e, "Id"), "D", out var id) || id == Guid.Empty)
                    return (new(), failure);
                list.Add(new DriverUpdate
                {
                    Id = id.ToString("D"), Raw = Str(e, "Title"), Title = NiceUpdateTitle(Str(e, "Title"), Str(e, "Class")),
                    Class = Str(e, "Class"), Date = Str(e, "Date"),
                    Size = double.TryParse(Str(e, "Size"), NumberStyles.Any, CultureInfo.InvariantCulture, out var mb) && mb > 0 ? $"{mb:0.#} МБ" : ""
                });
            }
            return (list, null);
        }
        catch (JsonException)
        {
            Log.Warn("Поиск драйверов вернул повреждённый список.");
            return (new(), failure);
        }
    }

    /// <summary>Parses PowerShell driver installation output, validating ResultCode and installed counts.</summary>
    internal static (int Installed, bool Reboot, string? Error) ParseInstallOutput(string? output, int psCode, int requestedCount)
    {
        const string unknown = "Не удалось подтвердить результат установки драйверов. Проверь историю обновлений Windows.";
        var line = output?.Trim() ?? "";
        if (line == Sh.TimedOut)
            return (0, false, "Время ожидания истекло. Установка может продолжаться. Проверь состояние в Центре обновления Windows.");
        // У скрипта ровно одна итоговая строка. Диагностика PowerShell может содержать личные данные.
        if (!line.StartsWith("RES:", StringComparison.Ordinal) || line.AsSpan().IndexOfAny('\n', '\r', '\0') >= 0)
            return (0, false, unknown);
        var p = line.Split(':', 6);
        if (p.Length != 6 || !int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            || p[2] is not ("0" or "1")
            || !int.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out int total)
            || n > total || total > requestedCount || p[4] is not ("0" or "1" or "2" or "3" or "4" or "5"))
            return (0, false, unknown);
        bool reboot = p[2] == "1";
        var failures = p[5].Length == 0 ? Array.Empty<string>() : p[5].Split(',');
        if (failures.Length != total - n || failures.Any(code => !Regex.IsMatch(code, @"\A[0-5](?:\(0x[0-9A-Fa-f]{8}\))?\z")))
            return (0, false, unknown);
        if (psCode != 0) return (n, reboot, unknown);
        if (total == 0)
            return (0, reboot, requestedCount == 0 && line == "RES:0:0:0:0:" ? null : "Выбранные драйверы не найдены среди доступных обновлений.");
        if (n == 0 && p[5].Contains("0x80246007", StringComparison.OrdinalIgnoreCase))
            return (0, reboot, "Windows не смогла скачать пакет драйвера (код 0x80246007). Попробуй установить его через Центр обновления Windows.");
        if (n < requestedCount)
            return (n, reboot, $"Установлено драйверов: {n} из {requestedCount}. Остальные недоступны или не установились.");
        return (n, reboot, p[4] == "2" ? null : unknown);
    }

    /// <summary>Скачать и установить выбранные обновления драйверов. Возвращает (сколько установлено, нужна ли перезагрузка, ошибка).</summary>
    public static (int Installed, bool Reboot, string? Error) Install(IEnumerable<string> ids, CancellationToken stop = default)
    {
        var validIds = new HashSet<Guid>();
        bool invalid = false;
        foreach (var raw in ids ?? Array.Empty<string>())
        {
            if (!Guid.TryParseExact(raw?.Trim(), "D", out var id) || id == Guid.Empty) invalid = true;
            else validIds.Add(id);
        }
        if (invalid) return (0, false, validIds.Count == 0 ? "Не выбрано ни одного драйвера для установки."
            : "В списке есть неверный код драйвера. Обнови список и выбери драйверы заново.");
        if (validIds.Count == 0) return (0, false, null);
        stop.ThrowIfCancellationRequested();
        using var operation = SystemOperation.TryEnter();
        if (operation == null) return (0, false, "Очистка или другая установка ещё выполняется. Повтори позже.");
        var idList = string.Join(",", validIds.Select(i => "'" + i + "'"));
        Log.Write("Устанавливаю драйверы…");
        using var signal = new UpdateStop(stop);
        var (psCode, o) = Sh.PSInstall(signal, $@"try {{
  $ErrorActionPreference = 'Stop'
  $want = @({idList})
  if ($mernoStop -and $mernoStop.WaitOne(0)) {{ 'STOP:0:0'; return }}
  $s = New-Object -ComObject Microsoft.Update.Session
  $r = $s.CreateUpdateSearcher().Search(""IsInstalled=0 and Type='Driver' and IsHidden=0"")
  if ($mernoStop -and $mernoStop.WaitOne(0)) {{ 'STOP:0:0'; return }}
  if ([int]$r.ResultCode -ne 2) {{ 'ERR:search'; return }}
  $c = New-Object -ComObject Microsoft.Update.UpdateColl
  foreach ($u in $r.Updates) {{
    if ($want -notcontains $u.Identity.UpdateID) {{ continue }}
    if (-not $u.EulaAccepted) {{
      if ($mernoStop -and $mernoStop.WaitOne(0)) {{ 'STOP:0:0'; return }}
      [void]$u.AcceptEula()
    }}
    [void]$c.Add($u)
  }}
  $total = $c.Count
  if ($total -eq 0) {{ 'RES:0:0:0:0:'; return }}
  if ($mernoStop -and $mernoStop.WaitOne(0)) {{ 'STOP:0:0'; return }}
  $d = $s.CreateUpdateDownloader(); $d.Updates = $c; $dr = $d.Download()
  $ready = New-Object -ComObject Microsoft.Update.UpdateColl
  $dlBad = @()
  for ($k = 0; $k -lt $total; $k++) {{
    $u = $c.Item($k)
    $dres = $dr.GetUpdateResult($k)
    if ($u.IsDownloaded -and $dres.ResultCode -eq 2) {{ [void]$ready.Add($u) }}
    else {{ $dlBad += ('{{0}}(0x{{1:X8}})' -f [int]$dres.ResultCode, [int]$dres.HResult) }}
  }}
  if ($ready.Count -eq 0) {{
    'RES:0:0:' + $total + ':' + [int]$dr.ResultCode + ':' + ($dlBad -join ',')
    return
  }}
  if ($mernoStop -and $mernoStop.WaitOne(0)) {{ 'STOP:0:0'; return }}
  $i = $s.CreateUpdateInstaller(); $i.Updates = $ready; $res = $i.Install()
  $ok = 0; $bad = @($dlBad)
  for ($k = 0; $k -lt $ready.Count; $k++) {{
    $ires = $res.GetUpdateResult($k)
    if ($ires.ResultCode -eq 2) {{ $ok++ }} else {{ $bad += ('{{0}}(0x{{1:X8}})' -f [int]$ires.ResultCode, [int]$ires.HResult) }}
  }}
  'RES:' + $ok + ':' + [int]$res.RebootRequired + ':' + $total + ':' + [int]$res.ResultCode + ':' + ($bad -join ',')
}} catch {{ 'ERR:install' }}", 3_600_000);
        UpdateStop.CheckResult(o, stop);
        var result = ParseInstallOutput(o, psCode, validIds.Count);
        if (result.Error != null) Log.Warn($"Установка драйверов: подтверждено {result.Installed} из {validIds.Count}, код PowerShell {psCode}. {result.Error}");
        else Log.Ok($"Установлено драйверов: {result.Installed}" + (result.Reboot ? ", нужна перезагрузка" : ""));
        return result;
    }

    /// <summary>Сайт драйверов производителя видеокарты (по имени или по VEN_xxxx из DeviceID).</summary>
    public static (string? Vendor, string? Url) GpuVendor(string? gpu, string? deviceId = null)
    {
        gpu ??= "";
        if (gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return ("NVIDIA", "https://www.nvidia.com/ru-ru/drivers/");
        if (gpu.Contains("AMD", StringComparison.OrdinalIgnoreCase) || gpu.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return ("AMD", "https://www.amd.com/en/support/download/drivers.html");
        if (gpu.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return ("Intel", "https://www.intel.com/content/www/us/en/support/detect.html");
        var (_, maker) = HwId(deviceId ?? "");
        if (string.Equals(maker, "NVIDIA", StringComparison.OrdinalIgnoreCase)) return ("NVIDIA", "https://www.nvidia.com/ru-ru/drivers/");
        if (string.Equals(maker, "AMD", StringComparison.OrdinalIgnoreCase)) return ("AMD", "https://www.amd.com/en/support/download/drivers.html");
        if (string.Equals(maker, "Intel", StringComparison.OrdinalIgnoreCase)) return ("Intel", "https://www.intel.com/content/www/us/en/support/detect.html");
        return (null, null);
    }

    // ---------- каталог игровых и проблемных драйверов (Assets/drivers.json + онлайн-обновление) ----------
    // Политика: по умолчанию советуем СВЕЖИЙ стабильный драйвер. Старый 566.36 «ради FPS» —
    // только в расширенном режиме, последним и с честными минусами: нет исправлений безопасности, новые игры
    // и программы (OBS и др.) перестают с ним работать, прибавка FPS — по отзывам, не по замерам.
    // Самое полезное — обновляемый список проблемных версий (bad) и проверенных игровых веток (gaming).
    public const string NvFps = "566.36", NvNew = "617.42", NvLegacyLast = "582.78";
    const string AmdFallbackUrl = "https://www.amd.com/en/support/download/drivers.html";
    const string CatalogUrl = "https://raw.githubusercontent.com/" + Updater.Repo + "/main/Assets/drivers.json";

    /// <summary>Версия с известными проблемами. Gpus — для каких карт (regex), null — для всех.</summary>
    public sealed record BadDriver(string Version, string? Gpus, string Why);
    public sealed record GamingPick(string Version, string? Gpus, string Title, string Text, string? Url, bool ExpertOnly);
    internal sealed class DriverCatalogData
    {
        public string FallbackNew = NvNew;
        public DateTime FallbackNewDate = new(2026, 10, 6);
        public string LegacyLast = NvLegacyLast;
        public string Fps = NvFps;
        public int StableAfterDays = 14;
        public HashSet<string> NvGood = new(StringComparer.OrdinalIgnoreCase) { NvNew, NvLegacyLast, "581.80", "581.94", "591.86", "596.36", "610.88" };
        public List<BadDriver> NvBad = new()
        {
            new("621.01", @"RTX\s*50\d\d", "По сведениям каталога Merno, на видеокартах RTX 50 с этой версией встречались чёрный экран и зависания видео. Попробуй другую версию из списка ниже."),
            new("595.59", null, "По сведениям каталога Merno, эта версия могла быть отозвана из-за ошибок. Попробуй другую версию из списка ниже."),
        };
        public List<GamingPick> NvGaming = new();
        public HashSet<string> AmdGood = new(StringComparer.OrdinalIgnoreCase) { "26.12.1", "26.11.2", "26.9.2", "26.6.1", "26.3.1", "25.12.1" };
        public List<BadDriver> AmdBad = new();
        public List<GamingPick> AmdGaming = new();
    }

    static DriverCatalogData? _catalog;
    static DateTime _catAt, _catFailAt = DateTime.MinValue;
    static readonly object _catLock = new();

    static DriverCatalogData Catalog
    {
        get
        {
            lock (_catLock) return _catalog ??= LoadInitialCatalog();
        }
    }

    /// <summary>Проверенные драйверы: если стоит один из них, совет «драйвер старше года» не показываем.
    /// 566.36 сюда не входит: он старый, и честно сказать об этом лучше, чем молчать.
    /// Свежие драйверы, которые вернула NVIDIA (RefreshNvidia), тоже считаются проверенными.</summary>
    public static HashSet<string> GoodDrivers => Catalog.NvGood;
    public static List<BadDriver> Bad => Catalog.NvBad;
    public static bool IsGood(string? nvVersion)
    {
        if (nvVersion == null) return false;
        if (Catalog.NvGood.Contains(nvVersion)) return true;
        var latest = GetNvLatestSnapshot();
        return latest?.Any(r => r.Version == nvVersion) ?? false;
    }

    internal static T? LoadNewestCache<T>(string fileName, Func<string, T?> parse, params string[] dirs)
    {
        var candidates = new List<(string Path, DateTime UpdatedUtc)>();
        foreach (var dir in dirs.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string path = Path.Combine(dir, fileName);
            try
            {
                if (File.Exists(path)) candidates.Add((path, File.GetLastWriteTimeUtc(path)));
            }
            catch { }
        }
        foreach (var item in candidates.OrderByDescending(c => c.UpdatedUtc))
        {
            try
            {
                var parsed = parse(File.ReadAllText(item.Path));
                if (parsed != null) return parsed;
            }
            catch { }
        }
        return default;
    }

    internal static void SaveCache(string dir, string fileName, string json)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        AtomicFile.Write(Path.Combine(dir, fileName), json);
    }

    static DriverCatalogData LoadInitialCatalog()
    {
        var cached = LoadNewestCache("drivers-catalog.json", ParseCatalog, Log.DataDir);
        if (cached != null) return cached;
        return LoadEmbeddedCatalog() ?? new DriverCatalogData();
    }

    internal static DriverCatalogData? LoadEmbeddedCatalog()
    {
        try
        {
            using var st = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("drivers.json");
            if (st != null)
            {
                using var sr = new StreamReader(st);
                return ParseCatalog(sr.ReadToEnd());
            }
        }
        catch { }
        return null;
    }

    internal static DriverCatalogData? ParseCatalog(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var data = new DriverCatalogData();

            if (root.TryGetProperty("nvidia", out var nv) && nv.ValueKind == JsonValueKind.Object)
            {
                if (nv.TryGetProperty("fallbackNew", out var fn) && fn.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fn.GetString()))
                    data.FallbackNew = fn.GetString()!.Trim();
                if (nv.TryGetProperty("fallbackNewDate", out var fnd) && DateTime.TryParseExact(fnd.GetString(), "yyyy-MM-dd",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedDate))
                    data.FallbackNewDate = parsedDate;
                if (nv.TryGetProperty("legacyLast", out var ll) && ll.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(ll.GetString()))
                    data.LegacyLast = ll.GetString()!.Trim();
                if (nv.TryGetProperty("fps", out var fp) && fp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fp.GetString()))
                    data.Fps = fp.GetString()!.Trim();
                if (nv.TryGetProperty("stableAfterDays", out var sad) && sad.TryGetInt32(out int days) && days >= 0 && days <= 90)
                    data.StableAfterDays = days;

                if (nv.TryGetProperty("good", out var good) && good.ValueKind == JsonValueKind.Array)
                {
                    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var g in good.EnumerateArray())
                        if (g.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(g.GetString()))
                            set.Add(g.GetString()!.Trim());
                    if (set.Count > 0) data.NvGood = set;
                }
                if (nv.TryGetProperty("bad", out var bad) && bad.ValueKind == JsonValueKind.Array)
                    data.NvBad = ParseBadList(bad);
                if (nv.TryGetProperty("gaming", out var gaming) && gaming.ValueKind == JsonValueKind.Array)
                    data.NvGaming = ParseGamingList(gaming);
            }

            if (root.TryGetProperty("amd", out var amd) && amd.ValueKind == JsonValueKind.Object)
            {
                if (amd.TryGetProperty("good", out var good) && good.ValueKind == JsonValueKind.Array)
                {
                    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var g in good.EnumerateArray())
                        if (g.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(g.GetString()))
                            set.Add(g.GetString()!.Trim());
                    if (set.Count > 0) data.AmdGood = set;
                }
                if (amd.TryGetProperty("bad", out var bad) && bad.ValueKind == JsonValueKind.Array)
                    data.AmdBad = ParseBadList(bad);
                if (amd.TryGetProperty("gaming", out var gaming) && gaming.ValueKind == JsonValueKind.Array)
                    data.AmdGaming = ParseGamingList(gaming);
            }
            return data;
        }
        catch { return null; }
    }

    static List<BadDriver> ParseBadList(JsonElement arr)
    {
        var list = new List<BadDriver>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            string v = Str(el, "version").Trim();
            string why = Str(el, "why").Trim();
            if (v.Length == 0 || why.Length == 0) continue;
            string? gpus = el.TryGetProperty("gpus", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null;
            list.Add(new BadDriver(v, string.IsNullOrWhiteSpace(gpus) ? null : gpus, why));
        }
        return list;
    }

    static List<GamingPick> ParseGamingList(JsonElement arr)
    {
        var list = new List<GamingPick>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;
            string v = Str(el, "version").Trim();
            string title = Str(el, "title").Trim();
            string text = Str(el, "text").Trim();
            if (v.Length == 0 || title.Length == 0) continue;
            string? gpus = el.TryGetProperty("gpus", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null;
            string? rawUrl = el.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()?.Trim() : null;
            string? safeUrl = IsTrustedDriverUrl(rawUrl) ? rawUrl : null;
            bool expertOnly = el.TryGetProperty("expertOnly", out var eo) && eo.ValueKind == JsonValueKind.True;
            list.Add(new GamingPick(v, string.IsNullOrWhiteSpace(gpus) ? null : gpus, title, text, safeUrl, expertOnly));
        }
        return list;
    }

    internal static bool IsTrustedDriverUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host.ToLowerInvariant();
        return host == "nvidia.com" || host.EndsWith(".nvidia.com")
            || host == "amd.com" || host.EndsWith(".amd.com")
            || host == "intel.com" || host.EndsWith(".intel.com");
    }

    static bool GpuMatches(string gpu, string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return true;
        try
        {
            return System.Text.RegularExpressions.Regex.IsMatch(gpu ?? "", pattern,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        }
        catch { return false; }
    }

    /// <summary>Быстро подгружает локальные дисковые кэши каталога драйверов и выпусков NVIDIA без выхода в сеть.</summary>
    internal static void EnsureLocalCaches()
    {
        _ = Catalog;
        lock (_nvLock)
        {
            if (_nvLatest == null && !_nvDiskLoaded)
            {
                _nvDiskLoaded = true;
                var cached = LoadNewestCache("nvidia-drivers.json", j => { var l = ParseNv(j); return l.Count > 0 ? l : null; }, Log.DataDir);
                if (cached != null) _nvLatest = cached;
            }
        }
    }

    /// <summary>Обновить базу игровых и проблемных драйверов с GitHub (раз в 6 часов). Нет сети — используем кэш или встроенную базу.</summary>
    public static void RefreshCatalog() => RefreshCatalogChanged();

    internal static bool RefreshCatalogChanged()
    {
        if (DateTime.Now - _catAt < TimeSpan.FromHours(6)) return false;
        if (DateTime.Now - _catFailAt < TimeSpan.FromMinutes(15)) return false;
        try
        {
            var json = NvHttp.GetStringAsync(CatalogUrl).GetAwaiter().GetResult();
            var parsed = ParseCatalog(json);
            if (parsed != null)
            {
                lock (_catLock) _catalog = parsed;
                _catAt = DateTime.Now;
                try { SaveCache(Log.DataDir, "drivers-catalog.json", json); } catch { }
                Log.Skip($"Каталог драйверов обновлён (NVIDIA good: {parsed.NvGood.Count}, bad: {parsed.NvBad.Count}, AMD gaming: {parsed.AmdGaming.Count})");
                return true;
            }
        }
        catch (Exception ex) { _catFailAt = DateTime.Now; Log.Skip("Каталог драйверов: не удалось обновить: " + ex.Message); }
        return false;
    }

    /// <summary>Чем плох этот драйвер для этой видеокарты (null — всё в порядке).</summary>
    public static string? BadFor(string version, string gpu)
    {
        var list = (gpu ?? "").Contains("AMD", StringComparison.OrdinalIgnoreCase) || (gpu ?? "").Contains("Radeon", StringComparison.OrdinalIgnoreCase)
            ? Catalog.AmdBad
            : Catalog.NvBad;
        return list.FirstOrDefault(b => string.Equals(b.Version, version, StringComparison.OrdinalIgnoreCase) && GpuMatches(gpu ?? "", b.Gpus))?.Why;
    }

    // ---------- свежие драйверы от NVIDIA ----------
    public sealed record NvRelease(string Version, DateTime Date, string? Url = null);
    static readonly object _nvLock = new();
    static List<NvRelease>? _nvLatest;
    static bool _nvDiskLoaded;
    static DateTime _nvAt;
    // Тот же запрос, что делает страница загрузки драйверов NVIDIA (GeForce RTX 40, Windows 10/11 64-bit, WHQL, DCH).
    // Игровые драйверы для RTX 20/30/40/50 и GTX 16 выходят общими — номер версии один.
    const string NvApi = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
                         "?func=DriverManualLookup&psid=127&pfid=995&osID=57&languageCode=1033&beta=0&isWHQL=1&dltype=-1&dch=1&upCRD=0&qnf=0&sort1=0&numberOfResults=5";
    static readonly System.Net.Http.HttpClient NvHttp = new() { Timeout = TimeSpan.FromSeconds(12) };

    /// <summary>Узнать у NVIDIA последние драйверы (раз в 6 часов). Нет интернета — берём сохранённый список.</summary>
    static DateTime _nvFailAt = DateTime.MinValue;

    static List<NvRelease>? GetNvLatestSnapshot()
    {
        lock (_nvLock) return _nvLatest;
    }

    public static void RefreshNvidia() => RefreshNvidiaChanged();

    internal static bool RefreshNvidiaChanged()
    {
        lock (_nvLock)
        {
            if (_nvLatest != null && _nvAt != default && DateTime.Now - _nvAt < TimeSpan.FromHours(6)) return false;
            // сайт недавно не ответил — не ждём его снова при каждом открытии «Драйверов» (15 минут)
            if (DateTime.Now - _nvFailAt < TimeSpan.FromMinutes(15)) return false;
        }
        try
        {
            var json = NvHttp.GetStringAsync(NvApi).GetAwaiter().GetResult();
            var list = ParseNv(json);
            if (list.Count > 0)
            {
                bool changed;
                lock (_nvLock)
                {
                    changed = _nvLatest == null || _nvLatest.Count != list.Count || _nvLatest[0].Version != list[0].Version;
                    _nvLatest = list;
                    _nvAt = DateTime.Now;
                    _nvDiskLoaded = true;
                }
                try { SaveCache(Log.DataDir, "nvidia-drivers.json", json); } catch { }
                Log.Skip($"Драйверы NVIDIA: самый свежий {list[0].Version} от {list[0].Date:dd.MM.yyyy}");
                return changed;
            }
        }
        catch (Exception ex) { lock (_nvLock) _nvFailAt = DateTime.Now; Log.Skip("Драйверы NVIDIA: сайт не ответил: " + ex.Message); }
        var cached = LoadNewestCache("nvidia-drivers.json", j => { var l = ParseNv(j); return l.Count > 0 ? l : null; }, Log.DataDir);
        if (cached != null)
        {
            bool changed;
            lock (_nvLock)
            {
                changed = _nvLatest == null;
                _nvLatest ??= cached;
                _nvAt = DateTime.Now;
                _nvDiskLoaded = true;
            }
            return changed;
        }
        return false;
    }

    static List<NvRelease> ParseNv(string json)
    {
        var res = new List<NvRelease>();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("IDS", out var ids) || ids.ValueKind != System.Text.Json.JsonValueKind.Array) return res;
        foreach (var it in ids.EnumerateArray())
        {
            if (!it.TryGetProperty("downloadInfo", out var di)) continue;
            string? v = di.TryGetProperty("Version", out var vv) ? vv.GetString() : null;
            // номер идёт в адрес загрузки — берём только вид «621.01»
            if (v == null || !System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{3}\.\d{2}$")) continue;
            DateTime.TryParseExact(di.TryGetProperty("ReleaseDateTime", out var dd) ? dd.GetString() : "", "ddd MMM d, yyyy",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date);
            string? rawDl = di.TryGetProperty("DownloadURL", out var dl) && dl.ValueKind == System.Text.Json.JsonValueKind.String ? dl.GetString()?.Trim() : null;
            string? safeDl = IsTrustedDriverUrl(rawDl) ? rawDl : null;
            res.Add(new NvRelease(v, date, safeDl));
        }
        return res;
    }

    /// <summary>Рекомендуемый драйвер для этой карты: самый свежий от NVIDIA, вышедший не меньше StableAfterDays дней назад
    /// и не из списка проблемных; таких нет — самый свежий непроблемный; NVIDIA не ответила — FallbackNew из каталога.</summary>
    static NvRelease LatestFor(string gpu)
    {
        var cat = Catalog;
        var ok = GetNvLatestSnapshot()?.Where(r => BadFor(r.Version, gpu) == null).ToList();
        return ok?.FirstOrDefault(r => r.Date != default && r.Date <= DateTime.Today.AddDays(-cat.StableAfterDays))
            ?? ok?.FirstOrDefault()
            ?? new NvRelease(cat.FallbackNew, cat.FallbackNewDate);
    }

    public sealed record GameDriver(string Version, string Title, string Text, string Url);

    /// <summary>Версия драйвера NVIDIA из версии Windows: 32.0.15.6636 → 566.36.</summary>
    public static string? NvidiaVersion(string? winVersion)
    {
        var p = (winVersion ?? "").Split('.');
        if (p.Length < 4 || p[2].Length == 0 || p[3].Length != 4) return null;
        var d = p[2][^1] + p[3];          // «5» + «6636»
        return d[..3] + "." + d[3..];     // 566.36
    }

    static string NvUrl(string v, bool laptop) =>
        $"https://us.download.nvidia.com/Windows/{v}/{v}-{(laptop ? "notebook" : "desktop")}-win10-win11-64bit-international-dch-whql.exe";

    /// <summary>Что сказать тому, у кого стоит старый FPS-драйвер (null — у вас не он).</summary>
    public static string? OldFpsNote(string? current, string gpu)
    {
        if (current != Catalog.Fps) return null;
        var nw = LatestFor(gpu ?? "");
        return "Драйвер декабря 2024 года: для него нет более поздних исправлений безопасности, а новые игры и программы (например, свежие версии OBS) " +
               $"могут с ним не работать. Если всё устраивает, эту версию можно оставить. Иначе рассмотрите обновление до {nw.Version}.";
    }

    /// <summary>
    /// Игровые драйверы для видеокарты NVIDIA, первым — рекомендуемый (свежий стабильный),
    /// далее — проверенные игровые ветки из каталога (включая старый FPS-драйвер в расширенном режиме).
    /// Пусто — карта не NVIDIA или слишком старая/неизвестная.
    /// </summary>
    public static List<GameDriver> GameDrivers(string gpu, bool laptop, bool expert = false)
    {
        var res = new List<GameDriver>();
        gpu ??= "";
        if (!gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) && !gpu.Contains("GeForce", StringComparison.OrdinalIgnoreCase)) return res;
        var cat = Catalog;
        bool M(string re) => GpuMatches(gpu, re);
        var nw = LatestFor(gpu);
        string when = nw.Date == default ? "" : nw.Date.ToString("dd.MM.yyyy");
        string nwUrl = (!laptop && nw.Url != null) ? nw.Url : NvUrl(nw.Version, laptop);
        bool isModern = false;
        if (M(@"RTX\s*50\d\d"))
        {   // RTX 50 вышли позже 566.36 — со старым драйвером не работают
            res.Add(new GameDriver(nw.Version, "Рекомендуемая Merno версия", $"Выпуск NVIDIA{(when != "" ? " от " + when : "")} из подборки Merno. Результат в играх зависит от видеокарты, игр и системы.", nwUrl));
            isModern = true;
        }
        else if (M(@"RTX\s*[234]0\d\d|GTX\s*16\d\d|TITAN\s*RTX"))
        {
            res.Add(new GameDriver(nw.Version, "Рекомендуемая Merno версия", $"Выпуск NVIDIA{(when != "" ? " от " + when : "")} из подборки Merno. Результат в играх зависит от видеокарты, игр и системы.", nwUrl));
            isModern = true;
        }
        else if (M(@"GTX\s*(9[5-8]0|10[5-8]0)|GT\s*10[13]0|TITAN\s*X|TITAN\s*V\b|GTX\s*745|GTX\s*750"))
        {
            res.Add(new GameDriver(cat.LegacyLast, "Версия для твоей видеокарты (подборка Merno)",
                "Последняя поддерживаемая ветка из каталога Merno для GTX 900 и GTX 10 (актуальность поддержки уточняйте на сайте NVIDIA).", NvUrl(cat.LegacyLast, laptop)));
            isModern = true;
        }

        if (!isModern) return res;

        foreach (var pick in cat.NvGaming)
        {
            if (pick.ExpertOnly && !expert) continue;
            if (!GpuMatches(gpu, pick.Gpus)) continue;
            if (res.Any(r => string.Equals(r.Version, pick.Version, StringComparison.OrdinalIgnoreCase))) continue;
            res.Add(new GameDriver(pick.Version, pick.Title, pick.Text, pick.Url ?? NvUrl(pick.Version, laptop)));
        }
        return res;
    }

    /// <summary>Проверенные игровые драйверы AMD Adrenalin из каталога для этой видеокарты.</summary>
    public static List<GameDriver> AmdGameDrivers(string gpu, bool expert = false) =>
        AmdGameDrivers(Catalog, gpu, expert);

    internal static List<GameDriver> AmdGameDrivers(DriverCatalogData catalog, string gpu, bool expert = false)
    {
        var res = new List<GameDriver>();
        gpu ??= "";
        if (!gpu.Contains("AMD", StringComparison.OrdinalIgnoreCase) && !gpu.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return res;
        foreach (var pick in catalog.AmdGaming)
        {
            if (pick.ExpertOnly && !expert) continue;
            if (!GpuMatches(gpu, pick.Gpus)) continue;
            if (res.Any(r => string.Equals(r.Version, pick.Version, StringComparison.OrdinalIgnoreCase))) continue;
            res.Add(new GameDriver(pick.Version, pick.Title, pick.Text, pick.Url ?? AmdFallbackUrl));
        }
        return res;
    }
}
