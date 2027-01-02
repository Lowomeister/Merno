// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.Json;
using Microsoft.Win32;

namespace Merno.Core;

public class RegEntry
{
    public string? Hive { get; set; }
    public string? Path { get; set; }
    public string? Name { get; set; }
    public bool Exists { get; set; }
    public bool KeyExisted { get; set; } = true;
    public string? Kind { get; set; }
    public string? S { get; set; }
    public long N { get; set; }
    public string? B64 { get; set; }
    public string[]? M { get; set; }
    /// <summary>Id твика, из-за которого сделана запись (null — старые бэкапы).</summary>
    public string? Tweak { get; set; }
}

/// <summary>Нереестровое изменение твика: kind = task | taskoff | powerundo | powerscheme | hibernate | defender | defender_svc.</summary>
public class TweakExtra
{
    public string? Tweak { get; set; }
    public string? Kind { get; set; }
    public string? Value { get; set; }
}

public class BackupData
{
    public string Version { get; set; } = App.Version;
    public DateTime Date { get; set; } = DateTime.Now;
    public string Computer { get; set; } = Environment.MachineName;
    public List<RegEntry> Reg { get; set; } = new();
    public List<string> Tasks { get; set; } = new();
    public List<string> Tweaks { get; set; } = new();
    public string? PowerScheme { get; set; }
    public bool HibernateWasOn { get; set; }
    /// <summary>Аргументы powercfg для отката (выполняются в обратном порядке).</summary>
    public List<string> PowerUndo { get; set; } = new();
    /// <summary>Те же задачи/powercfg/гибернация, но с привязкой к твику (для отката одного твика).</summary>
    public List<TweakExtra> Extras { get; set; } = new();
    /// <summary>Подпись для «Отката» и «Последних действий», если это не настройки (например, очистка остатков программ).</summary>
    public string? Title { get; set; }
    public bool IsEmpty => Reg.Count == 0 && Tasks.Count == 0 && PowerScheme == null && !HibernateWasOn && Tweaks.Count == 0 && PowerUndo.Count == 0 && Extras.Count == 0;
}

/// <summary>Работа с реестром с записью исходных значений в бэкап.</summary>
public static class Reg
{
    public static RegistryKey Root(string hive) => RegistryKey.OpenBaseKey(hive switch
    {
        "HKLM" => RegistryHive.LocalMachine,
        "HKCU" => RegistryHive.CurrentUser,
        _ => throw new ArgumentException("Недопустимая ветвь реестра.", nameof(hive))
    }, RegistryView.Registry64);

    public static object? Get(string hive, string path, string name)
    {
        try
        {
            using var root = Root(hive);
            using var k = root.OpenSubKey(path);
            return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        catch { return null; }
    }

    public static bool KeyExists(string hive, string path)
    {
        try { using var root = Root(hive); using var k = root.OpenSubKey(path); return k != null; } catch { return false; }
    }

    public static bool Has(string hive, string path, string name)
    {
        try
        {
            using var root = Root(hive);
            using var k = root.OpenSubKey(path);
            return k != null && k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) != null;
        }
        catch { return false; }
    }

    public static bool Equal(object? cur, object? want)
    {
        if (cur == null) return false;
        if (cur is byte[] a && want is byte[] b) return a.SequenceEqual(b);
        if (cur is string[] sa && want is string[] sb) return sa.SequenceEqual(sb, StringComparer.Ordinal);
        if (cur is int ci) return Convert.ToInt64(want) == (uint)ci || Convert.ToInt64(want) == ci;
        if (cur is long cl) return Convert.ToInt64(want) == cl;
        return string.Equals(cur.ToString(), want?.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool Set(string hive, string path, string name, object? value, RegistryValueKind kind = RegistryValueKind.DWord)
        => SetCore(hive, path, name, value, kind, true);

    /// <summary>Запись без попадания в общий бэкап (у вызывающего свой способ отката).</summary>
    public static bool SetNoBackup(string hive, string path, string name, object? value, RegistryValueKind kind = RegistryValueKind.DWord)
        => SetCore(hive, path, name, value, kind, false);

    static bool SetCore(string hive, string path, string name, object? value, RegistryValueKind kind, bool backup)
    {
        try
        {
            using var root = Root(hive);
            if (backup)
            {
                using var previous = root.OpenSubKey(path);
                Backup.Record(hive, path, name, previous);
            }
            using var k = root.CreateSubKey(path, true);
            if (k == null) throw new UnauthorizedAccessException();
            object v = kind switch
            {
                RegistryValueKind.DWord => unchecked((int)Convert.ToInt64(value)),
                RegistryValueKind.QWord => Convert.ToInt64(value),
                _ => value!
            };
            k.SetValue(name, v, kind);
            return true;
        }
        catch
        {
            Log.Warn($"Не удалось изменить настройку: {name}");
            return false;
        }
    }

    public static void Delete(string hive, string path, string name)
    {
        try { using var root = Root(hive); using var k = root.OpenSubKey(path, true); k?.DeleteValue(name, false); } catch { }
    }

    /// <summary>Тип запуска службы: 2 — авто, 3 — вручную, 4 — отключена.</summary>
    public static int? ServiceStart(string svc)
    {
        var v = Get("HKLM", $@"SYSTEM\CurrentControlSet\Services\{svc}", "Start");
        return v is int i ? i : null;
    }

    /// <summary>false — записать не удалось (службы нет — это не ошибка).</summary>
    public static bool SetService(string svc, int start)
    {
        if (ServiceStart(svc) == null) return true;
        if (!Set("HKLM", $@"SYSTEM\CurrentControlSet\Services\{svc}", "Start", start)) return false;
        if (start == 4) Sh.Run(Sh.Sys32("sc.exe"), $"stop {svc}", 15_000);
        return true;
    }
}

public static class Backup
{
    // В открытой сессии списки только пополняются. Изменения при откате пишутся
    // отдельно через WriteData и не используют этот снимок.
    private readonly record struct Revision(int Reg, int Tasks, int Tweaks, int PowerUndo,
        int Extras, string? Scheme, bool Hibernate, string? Title);

    private sealed class Recording
    {
        internal BackupData Data = new();
        internal Revision? Written;
        internal string? File, Tweak;
        internal HashSet<string> Seen = new();
    }
    private static readonly AsyncLocal<Recording?> Active = new();
    public static BackupData? Current => Active.Value?.Data;
    public static string? CurrentTweak { get => Active.Value?.Tweak; set { if (Active.Value != null) Active.Value.Tweak = value; } }
    private static string? _file => Active.Value?.File;
    private static HashSet<string> _seen => Active.Value!.Seen;

    public static void Begin() => BeginAt(System.IO.Path.Combine(Log.DataDir, $"backup-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.json"));
    private static void BeginAt(string file)
    {
        if (Current != null) throw new InvalidOperationException("Другая запись отката ещё не завершена.");
        Active.Value = new Recording { File = file };
    }
    public static IDisposable Session() => new RecordingScope(null);
    internal static IDisposable SessionAt(string file) => new RecordingScope(file);
    private sealed class RecordingScope : IDisposable
    {
        private readonly Recording recording;
        internal RecordingScope(string? file) { if (file == null) Begin(); else BeginAt(file); recording = Active.Value!; }
        public void Dispose()
        {
            if (!ReferenceEquals(Active.Value, recording)) return;
            try { Persist(); } finally { End(); }
        }
    }

    static string SeenId(string? hive, string? path, string? name) => $"{hive}\\{path}\\{name}".ToLowerInvariant();

    public static void Record(string hive, string path, string name, RegistryKey? k)
    {
        if (Current == null) throw new InvalidOperationException("Для изменения требуется запись отката.");
        var e = new RegEntry { Hive = hive, Path = path, Name = name, Tweak = CurrentTweak, KeyExisted = k != null };
        var v = k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (v != null) // GetValue регистронезависим, в отличие от GetValueNames().Contains
        {
            e.Exists = true;
            var kind = k!.GetValueKind(name);
            e.Kind = kind.ToString();
            switch (v)
            {
                case byte[] b: e.B64 = Convert.ToBase64String(b); break;
                case string[] m: e.M = m; break;
                case int i: e.N = (uint)i; break;
                case long l: e.N = l; break;
                default: e.S = v?.ToString(); break;
            }
        }
        RecordEntry(e);
    }

    internal static void RecordEntry(RegEntry entry)
    {
        var cur = Current ?? throw new InvalidOperationException("Запись отката не начата.");
        lock (cur)
        {
            string id = SeenId(entry.Hive, entry.Path, entry.Name);
            if (_seen.Contains(id)) return;
            cur.Reg.Add(entry);
            try { Persist(); _seen.Add(id); }
            catch { cur.Reg.Remove(entry); throw; }
        }
    }

    private static void Persist()
    {
        var cur = Current;
        if (cur == null) return;
        lock (cur)
        {
            if (cur.IsEmpty || Active.Value is not { File: string file } session) return;
            var revision = new Revision(cur.Reg.Count, cur.Tasks.Count, cur.Tweaks.Count, cur.PowerUndo.Count,
                cur.Extras.Count, cur.PowerScheme, cur.HibernateWasOn, cur.Title);
            if (session.Written == revision && File.Exists(file)) return;
            WriteData(file, cur);
            session.Written = revision;
        }
    }
    internal static void WriteData(string file, BackupData data) =>
        AtomicFile.Write(file, stream => JsonSerializer.Serialize(stream, data));

    public static void Save()
    {
        Persist();
        if (Current != null && !Current.IsEmpty) Log.Ok($"Резервная копия сохранена: {System.IO.Path.GetFileName(_file)}");
    }

    public static void End() => Active.Value = null;

    public static List<(string File, BackupData Data)> List()
    {
        var res = new List<(string, BackupData)>();
        if (!Directory.Exists(Log.DataDir)) return res;
        foreach (var f in Directory.GetFiles(Log.DataDir, "backup-*.json").OrderByDescending(x => x))
        {
            try { res.Add((f, ReadData(f))); }
            catch (Exception ex) { Log.Warn($"Не удалось прочитать резервную копию ({ex.GetType().Name})."); }
        }
        return res;
    }


    // ---- запись нереестровых изменений с привязкой к твику ----
    static void AddExtra(string kind, string value)
    {
        if (Current == null) return;
        lock (Current) { Current.Extras.Add(new TweakExtra { Tweak = CurrentTweak, Kind = kind, Value = value }); Persist(); }
    }
    public static void AddTask(string task)
    {
        if (Current == null) return;
        lock (Current) Current.Tasks.Add(task);
        AddExtra("task", task);
    }
    /// <summary>Задачу включили: для отката её нужно снова выключить (в Tasks такие не попадают).</summary>
    public static void AddTaskOff(string task) => AddExtra("taskoff", task);
    public static void AddPowerUndo(string args)
    {
        if (Current == null) throw new IOException("Не удалось сохранить параметры питания для отката.");
        lock (Current) Current.PowerUndo.Add(args);
        AddExtra("powerundo", args);
    }
    public static void SetPowerScheme(string? scheme)
    {
        if (Current == null || scheme == null) throw new IOException("Не удалось сохранить текущую схему питания.");
        if (Current.PowerScheme != null) { Persist(); return; }
        lock (Current) Current.PowerScheme = scheme;
        AddExtra("powerscheme", scheme);
    }
    public static void MarkHibernate()
    {
        if (Current == null) return;
        lock (Current) Current.HibernateWasOn = true;
        AddExtra("hibernate", "on");
    }

    private static readonly HashSet<string> AllowedDevEnvVars = new(StringComparer.OrdinalIgnoreCase)
    {
        "JAVA_HOME",
        "CUDA_PATH",
        "ANDROID_HOME",
        "ANDROID_SDK_ROOT",
        "NVM_HOME",
        "NVM_SYMLINK",
        "PYTHONHOME",
        "GOROOT",
        "GOPATH",
        "CARGO_HOME",
        "RUSTUP_HOME",
        "DOTNET_ROOT",
        "GRADLE_HOME",
        "MAVEN_HOME",
        "VCPKG_ROOT",
        "PNPM_HOME"
    };

    internal static bool IsAllowedDevEnvVarName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && AllowedDevEnvVars.Contains(name.Trim());

    // Значения из файла копии идут в командную строку schtasks/powercfg/sc — пропускаем только то, что Merno сам туда пишет:
    // имя задачи без кавычек, «/setacvalueindex схема раздел параметр число», схема/служба — буквы, цифры, {}-._
    static bool TaskOk(string? t) => !string.IsNullOrWhiteSpace(t) && t.Length < 260 && t.IndexOfAny(new[] { '"', '\r', '\n' }) < 0;
    static bool PowerUndoOk(string? a) => a != null && System.Text.RegularExpressions.Regex.IsMatch(a, @"^/setacvalueindex [\w{}\-]+ [\w{}\-]+ [\w{}\-]+ \d+$");
    static bool NameOk(string? s) => s != null && System.Text.RegularExpressions.Regex.IsMatch(s, @"^[\w{}.\-]{1,80}$");

    internal static bool EntryAllowed(RegEntry e)
    {
        if (e == null || e.Hive is not ("HKLM" or "HKCU") || e.Path == null || e.Name == null ||
            e.Path.Split('\\').Any(part => part is "" or "." or "..") || e.Path.Contains('/') || e.Path.Any(char.IsControl)) return false;
        bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        foreach (var tweak in Catalog.All())
        {
            if (tweak.Reg.Any(r => r.Hive == e.Hive && Eq(r.Path, e.Path) && Eq(r.Name, e.Name))) return true;
            if (e.Hive == "HKLM" && Eq(e.Name, "Start") && tweak.Svc.Any(svc => Eq(e.Path, @"SYSTEM\CurrentControlSet\Services\" + svc.Svc))) return true;
        }
        if (e.Hive == "HKCU" && Eq(e.Path, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32") && e.Name == "") return true;
        if (e.Hive == "HKCU" && Eq(e.Path, @"Software\Microsoft\DirectX\UserGpuPreferences") && Eq(e.Name, "DirectXUserGlobalSettings")) return true;
        if (DefenderControl.IsAllowedDefenderPolicy(e.Hive, e.Path, e.Name)) return true;
        const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        if (new[] { "Run", "Run32", "StartupFolder" }.Any(end => Eq(e.Path, approved + end))) return true;
        // «Убрать из автозагрузки»: запись Run/RunOnce возвращается при откате
        const string runCU = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        const string runOnceCU = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
        const string runOnce32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce";
        if (Eq(e.Hive, "HKCU") && (Eq(e.Path, runCU) || Eq(e.Path, runOnceCU))) return true;
        if (e.Hive == "HKLM" && (Eq(e.Path, runCU) || Eq(e.Path, run32) || Eq(e.Path, runOnceCU) || Eq(e.Path, runOnce32))) return true;
        // «Умный аудит»: откат переменной Path и разрешённых переменных разработки для пользователя и системы
        if (Eq(e.Hive, "HKCU") && Eq(e.Path, "Environment") && (Eq(e.Name, "Path") || IsAllowedDevEnvVarName(e.Name))) return true;
        if (Eq(e.Hive, "HKLM") && Eq(e.Path, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment") && (Eq(e.Name, "Path") || IsAllowedDevEnvVarName(e.Name))) return true;
        // состояние приложения Store: Merno включает/выключает его в автозагрузке
        if (e.Hive == "HKCU" && Eq(e.Name, "State") &&
            e.Path.StartsWith(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\", StringComparison.OrdinalIgnoreCase)) return true;
        // лимит скорости: прежние политики «Оптимизации доставки» возвращаются при откате
        if (e.Hive == "HKLM" && Eq(e.Path, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization") &&
            new[] { "DOMaxForegroundDownloadBandwidth", "DOMaxBackgroundDownloadBandwidth", "DOMaxDownloadBandwidth" }
                .Contains(e.Name, StringComparer.OrdinalIgnoreCase)) return true;
        foreach (var uninstall in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\" })
            if (e.Path.StartsWith(uninstall, StringComparison.OrdinalIgnoreCase) && !e.Path[uninstall.Length..].Contains('\\') && e.Path.Length > uninstall.Length) return true;
        // службы из «Диспетчера служб»: возврат Start и DelayedAutostart для некритичных служб
        const string svcRoot = @"SYSTEM\CurrentControlSet\Services\";
        if (e.Hive == "HKLM" && e.Path.StartsWith(svcRoot, StringComparison.OrdinalIgnoreCase) &&
            (Eq(e.Name, "Start") || Eq(e.Name, "DelayedAutostart")))
        {
            string svcName = e.Path[svcRoot.Length..];
            if (!svcName.Contains('\\') && ServiceManager.IsValidServiceName(svcName) &&
                ServiceManager.LookupAdvice(svcName).Advice != ServiceAdviceKind.Critical)
                return true;
        }
        return false;
    }

    internal static bool EntryAllowed(TweakExtra? extra)
    {
        if (extra == null || string.IsNullOrWhiteSpace(extra.Kind)) return false;
        return extra.Kind switch
        {
            "task" or "taskoff" => TaskOk(extra.Value),
            "powerundo" => PowerUndoOk(extra.Value),
            "powerscheme" => NameOk(extra.Value),
            "hibernate" => extra.Value == "on",
            "defender" => !string.IsNullOrWhiteSpace(extra.Value),
            "defender_svc" => DefenderControl.IsValidServicesSnapshot(extra.Value),
            _ => false
        };
    }

    public static void RecordDefender() => AddExtra("defender", DefenderSnapshot.Capture());
    internal static void RecordDefenderSnapshot(string json) => AddExtra("defender", json);
    internal static void RecordDefenderServices(string json)
    {
        if (!DefenderControl.IsValidServicesSnapshot(json))
            throw new InvalidDataException("Некорректный снимок служб Защитника Windows.");
        AddExtra("defender_svc", json);
    }

    static bool RestoreEntry(RegEntry e)
    {
        try
        {
            if (!EntryAllowed(e))
            {
                Log.Warn($"Откат пропущен (путь не разрешён): {e.Hive}\\{e.Path}\\{e.Name}");
                return false;
            }
            using var root = Reg.Root(e.Hive!);
            if (!e.Exists)
            {
                bool empty;
                using (var previous = root.OpenSubKey(e.Path!, true))
                {
                    previous?.DeleteValue(e.Name ?? "", false);
                    empty = previous != null && previous.ValueCount == 0 && previous.SubKeyCount == 0;
                }
                if (!e.KeyExisted && empty) root.DeleteSubKey(e.Path!, false);
                return true;
            }
            using var k = root.CreateSubKey(e.Path!, true);
            var kind = Enum.Parse<RegistryValueKind>(e.Kind ?? "");
            object v = kind switch
            {
                RegistryValueKind.Binary => Convert.FromBase64String(e.B64 ?? ""),
                RegistryValueKind.MultiString => e.M ?? Array.Empty<string>(),
                RegistryValueKind.DWord => unchecked((int)(uint)e.N),
                RegistryValueKind.QWord => e.N,
                _ => e.S ?? ""
            };
            k.SetValue(e.Name ?? "", v, kind);
            return true;
        }
        catch (Exception ex) { Log.Warn($"Не удалось вернуть настройку {e.Hive}\\{e.Path}\\{e.Name}: {ex.Message}"); return false; }
    }

    static void StripTweak(BackupData d, string id)
    {
        if (d == null) return;
        lock (d)
        {
            if (ReferenceEquals(d, Current))
                lock (_seen)
                    foreach (var e in d.Reg.Where(e => e.Tweak == id)) _seen.Remove(SeenId(e.Hive, e.Path, e.Name));
            d.Reg.RemoveAll(e => e.Tweak == id);
            foreach (var x in d.Extras.Where(x => x.Tweak == id).ToList())
            {
                switch (x.Kind)
                {
                    case "task": d.Tasks.Remove(x.Value!); break;
                    case "powerundo": d.PowerUndo.Remove(x.Value!); break;
                    case "powerscheme": if (d.PowerScheme == x.Value) d.PowerScheme = null; break;
                    case "hibernate": d.HibernateWasOn = false; break;
                }
            }
            d.Extras.RemoveAll(x => x.Tweak == id);
            d.Tweaks.RemoveAll(t => t == id);

            // If all tweaks in a legacy backup have been reverted, clean up remaining untagged entries.
            if (d.Tweaks.Count == 0 && string.IsNullOrEmpty(d.Title))
            {
                if (ReferenceEquals(d, Current))
                    lock (_seen)
                        foreach (var e in d.Reg.Where(e => string.IsNullOrEmpty(e.Tweak))) _seen.Remove(SeenId(e.Hive, e.Path, e.Name));
                d.Reg.RemoveAll(e => string.IsNullOrEmpty(e.Tweak));
                foreach (var x in d.Extras.Where(x => string.IsNullOrEmpty(x.Tweak)).ToList())
                {
                    switch (x.Kind)
                    {
                        case "task": d.Tasks.Remove(x.Value!); break;
                        case "powerundo": d.PowerUndo.Remove(x.Value!); break;
                        case "powerscheme": if (d.PowerScheme == x.Value) d.PowerScheme = null; break;
                        case "hibernate": d.HibernateWasOn = false; break;
                    }
                }
                d.Extras.RemoveAll(x => string.IsNullOrEmpty(x.Tweak));
            }
        }
    }

    /// <summary>Исходные значения берём от старых копий к новым; при отказе копии не удаляются.</summary>
    public static (bool Ok, string Message) RevertTweak(Tweak t, Ctx c)
    {
        if (!t.CanRevert) return (false, "Это действие нельзя отменить автоматически.");
        try
        {
            var files = List().Where(x => x.Data != null).ToList();
            var sources = files.Where(x => x.Data.Reg.Any(e => e.Tweak == t.Id) ||
                x.Data.Extras.Any(e => e.Tweak == t.Id) || x.Data.Tweaks.Contains(t.Id)).ToList();
            // копии нет: настройку включили до Merno или в самой Windows — возвращаем как в Windows по умолчанию
            if (sources.Count == 0) return RevertToDefaults(t, c);
            int failed = ReplayTweak(Enumerable.Reverse(sources).Select(s => s.Data), t.Id, RestoreWithService, RestoreExtra, RestoreWithoutSnapshot);
            if (failed != 0) return (false, $"Не всё удалось вернуть ({failed}). Копии сохранены; можно повторить откат.");
            // Новые копии убираем первыми: при сбое записи старейшее исходное значение остаётся доступным.
            foreach (var (file, data) in sources)
            {
                StripTweak(data, t.Id);
                if (data.IsEmpty) File.Delete(file); else WriteData(file, data);
                if (file == _file) StripTweak(Current!, t.Id);
            }
            Log.Ok($"Откат: «{t.Name}» возвращён к исходному состоянию");
            return (true, "Настройка возвращена.");
        }
        catch (Exception ex)
        {
            Log.Warn("Откат не завершён: " + ex.Message);
            return (false, "Откат не завершён. Оставшиеся копии сохранены; повтори попытку.");
        }
    }

    /// <summary>Выключить настройку без копии «как было»: значения Windows по умолчанию (Catalog.DefaultsPlan).</summary>
    private static (bool Ok, string Message) RevertToDefaults(Tweak t, Ctx c)
    {
        if (t.Id == "usb_pcie_power")
        {
            const string usbSub = "2a737441-1930-4402-8d77-b2bebba308a3", usbSet = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
            const string pcieSub = "501a4d13-42af-4429-9fd1-a8218c268e20", pcieSet = "ee12f906-d277-404b-b6da-e5fa1a576df5";
            var (c1, _) = Sh.Run(Sh.Sys32("powercfg.exe"), $"/setacvalueindex SCHEME_CURRENT {usbSub} {usbSet} 1");
            var (c2, _) = Sh.Run(Sh.Sys32("powercfg.exe"), $"/setacvalueindex SCHEME_CURRENT {pcieSub} {pcieSet} 1");
            var (c3, _) = Sh.Run(Sh.Sys32("powercfg.exe"), "/setactive SCHEME_CURRENT");
            if (c1 != 0 || c2 != 0 || c3 != 0 || t.IsApplied(c))
                return (false, "Не получилось вернуть энергосбережение USB/PCI Express по умолчанию.");
            Log.Ok($"Откат: настройка «{t.Name}» возвращена к значению Windows по умолчанию");
            return (true, "Энергосбережение USB и PCI Express возвращено к значению по умолчанию.");
        }
        var plan = Catalog.DefaultsPlan(t, c?.S);
        if (plan == null)
            return (false, "Её включили до Merno, и Merno не знает, какой она была. Верни её в параметрах Windows или через точку восстановления.");
        foreach (var (op, value) in plan)
        {
            if (ReferenceEquals(value, Catalog.Absent)) Reg.Delete(op.Hive, op.Path, op.Name);
            else if (!Reg.SetNoBackup(op.Hive, op.Path, op.Name, value, op.Kind))
                return (false, "Не получилось вернуть значение Windows по умолчанию. Попробуй ещё раз.");
        }
        if (!VerifyDefaultPlanWritten(plan, (hive, path, name) => Reg.Get(hive, path, name)))
            return (false, "Не получилось вернуть значение Windows по умолчанию. Попробуй ещё раз.");
        Log.Ok($"Откат: настройка «{t.Name}» возвращена к значению Windows по умолчанию (копии не было)");
        return (true, "Настройка возвращена к значению Windows по умолчанию.");
    }

    /// <summary>
    /// Verifies that every registry entry in a default-reset plan matches the expected Windows default value.
    /// Needed for tweaks whose applied value equals the Windows default (e.g. reset-to-default mouse settings),
    /// where checking !t.IsApplied(c) would produce a false failure.
    /// </summary>
    internal static bool VerifyDefaultPlanWritten(
        IReadOnlyList<(RegOp Op, object? Value)> plan,
        Func<string, string, string, object?> readValue)
    {
        if (plan == null || plan.Count == 0) return false;
        foreach (var (op, expected) in plan)
        {
            var actual = readValue(op.Hive, op.Path, op.Name);
            if (ReferenceEquals(expected, Catalog.Absent))
            {
                if (actual != null) return false;
            }
            else
            {
                if (!Reg.Equal(actual, expected)) return false;
            }
        }
        return true;
    }

    public static (bool Found, string Name, DateTime When) LastRestorePoint()
    {
        int bestSeq = -1;
        string bestName = "";
        DateTime bestWhen = default;
        Wmi.TryQuery("SELECT SequenceNumber, Description, CreationTime FROM SystemRestore", row =>
        {
            int seq = Wmi.Int(row, "SequenceNumber", -1);
            var when = Wmi.Date(row, "CreationTime");
            if (seq >= bestSeq && when.HasValue)
            {
                bestSeq = seq;
                bestName = Wmi.Str(row, "Description");
                bestWhen = when.Value;
            }
        }, @"root\default");
        return bestSeq >= 0 ? (true, bestName, bestWhen) : (false, "", default);
    }

    public static void Rollback(string file)
    {
        var data = ReadData(file);
        Log.Head($"Откат изменений от {data.Date:dd.MM.yyyy HH:mm}");
        ReplayFile(file, RestoreWithService, RestoreExtra, RestoreWithoutSnapshot);
        Log.Ok("Настройки возвращены. Перезагрузи компьютер. Удалённые приложения автоматически не восстанавливаются.");
    }

    internal static void ReplayFile(string file, Func<RegEntry, bool> registry, Func<TweakExtra, bool> extra, Func<string, bool>? withoutSnapshot = null)
    {
        var data = ReadData(file);
        int failed = Replay(data, registry, extra, withoutSnapshot);
        if (failed != 0) throw new IOException($"Не всё удалось вернуть ({failed}). Копия сохранена; повтори откат.");
        string archived = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!,
            System.IO.Path.GetFileName(file).Replace("backup-", "rolledback-", StringComparison.Ordinal));
        File.Move(file, archived);
    }

    /// <param name="withoutSnapshot">Что делать с настройкой, для которой в копии нет исходного состояния:
    /// true — обработано (нечего возвращать или вернули прежним способом). null — это ошибка (так в тестах).</param>
    internal static int Replay(BackupData data, Func<RegEntry, bool> registry, Func<TweakExtra, bool> extra, Func<string, bool>? withoutSnapshot = null)
    {
        Normalize(data);
        int failed = 0;
        foreach (var entry in Enumerable.Reverse(data.Reg))
            try
            {
                if (!registry(entry))
                {
                    Log.Warn($"Откат не удался (реестр): {entry.Hive}\\{entry.Path}\\{entry.Name}");
                    failed++;
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Откат не удался (реестр): {entry.Hive}\\{entry.Path}\\{entry.Name} ({ex.Message})");
                failed++;
            }
        foreach (var item in Enumerable.Reverse(data.Extras))
            try
            {
                if (!extra(item))
                {
                    Log.Warn($"Откат не удался ({item.Kind}): {item.Value}");
                    failed++;
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Откат не удался ({item.Kind}): {item.Value} ({ex.Message})");
                failed++;
            }
        foreach (var tweak in data.Tweaks.Distinct())
            if (NeedsMissingSnapshot(data, tweak) && !Handled(withoutSnapshot, tweak))
            {
                Log.Warn($"Откат не удался (нет снимка): {tweak}");
                failed++;
            }
        return failed;
    }

    internal static int ReplayTweak(IEnumerable<BackupData> sources, string id, Func<RegEntry, bool> restoreRegistry, Func<TweakExtra, bool> restoreExtra,
        Func<string, bool>? withoutSnapshot = null)
    {
        var registry = new HashSet<string>();
        var extras = new HashSet<string>();
        int failed = 0;
        var all = sources.Select(Normalize).ToList();
        // есть копия со снимком Защитника: она и вернёт его настройки, прежний способ (значения по умолчанию) не нужен
        bool legacyDone = id == "defender_off" && all.Any(d => d.Extras.Any(x => x.Kind == "defender" && x.Tweak == id));
        foreach (var source in all)
        {
            var data = Normalize(source);
            bool includeUntagged = data.Tweaks.Contains(id);
            // с конца, как при полном откате: первая запись ключа (KeyExisted=false) восстанавливается последней,
            // когда ключ уже пуст, и он удаляется, а не остаётся пустым
            foreach (var entry in Enumerable.Reverse(data.Reg.Where(e => e.Tweak == id || (includeUntagged && string.IsNullOrEmpty(e.Tweak))).ToList()))
                if (registry.Add(SeenId(entry.Hive, entry.Path, entry.Name)))
                    try { if (!restoreRegistry(entry)) failed++; } catch { failed++; }
            foreach (var extra in Enumerable.Reverse(data.Extras.Where(x => x.Tweak == id || (includeUntagged && string.IsNullOrEmpty(x.Tweak))).ToList()))
                if (extras.Add(ExtraId(extra)))
                    try { if (!restoreExtra(extra)) failed++; } catch { failed++; }
            if (includeUntagged && NeedsMissingSnapshot(data, id))
            {
                // прежний способ отката достаточно выполнить один раз, даже если старых копий несколько
                if (legacyDone) continue;
                if (Handled(withoutSnapshot, id)) legacyDone = true; else failed++;
            }
        }
        return failed;
    }

    private static bool Handled(Func<string, bool>? withoutSnapshot, string id)
    {
        if (withoutSnapshot == null) return false;
        try { return withoutSnapshot(id); } catch { return false; }
    }

    /// <summary>Настройка без сохранённого исходного состояния.
    /// Необратимые (удаление приложений и т.п.) возвращать нечего: это не ошибка отката, о них предупреждает сообщение.
    /// Копии из прежних версий Merno не хранили снимок для Защитника и классического меню: для них прежний способ отката.</summary>
    private static bool RestoreWithoutSnapshot(string id)
    {
        var tweak = Catalog.All().FirstOrDefault(t => t.Id == id);
        if (tweak != null && !tweak.CanRevert) return true;
        switch (id)
        {
            case "defender_off":
                bool ok = DefenderSnapshot.Restore(DefenderSnapshot.WindowsDefaults);
                if (ok) Log.Write("Откат: Защитник Windows возвращён к настройкам по умолчанию (копия из прежней версии Merno)");
                return ok;
            case "classic_menu":
                using (var root = Reg.Root("HKCU"))
                    root.DeleteSubKeyTree(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}", false);
                return true;
            default:
                return false;
        }
    }

    private static bool NeedsMissingSnapshot(BackupData data, string id)
    {
        bool hasUntaggedFallback = data.Tweaks.Contains(id) &&
            (data.Reg.Any(x => string.IsNullOrEmpty(x.Tweak)) || data.Extras.Any(x => string.IsNullOrEmpty(x.Tweak)));
        if (!data.Reg.Any(x => x.Tweak == id) && !data.Extras.Any(x => x.Tweak == id) && !hasUntaggedFallback)
            return true;
        if (id == "defender_off" && !data.Extras.Any(x => x.Kind == "defender" && x.Tweak == id))
            return true;
        if (id == "classic_menu" && !data.Reg.Any(x => x.Tweak == id))
            return true;
        return false;
    }

    private static string ExtraId(TweakExtra x) => x.Kind is "powerscheme" or "hibernate" or "defender" or "defender_svc" ? x.Kind :
        x.Kind == "powerundo" ? System.Text.RegularExpressions.Regex.Replace(x.Value ?? "", @"\s\d+$", "") : x.Kind + "|" + x.Value;

    private static bool RestoreWithService(RegEntry entry)
    {
        if (!RestoreEntry(entry)) return false;
        if (entry.Exists && entry.Name == "Start" && entry.N == 2 && entry.Hive == "HKLM" &&
            entry.Path is string path && path.StartsWith(@"SYSTEM\CurrentControlSet\Services\", StringComparison.OrdinalIgnoreCase))
        {
            string service = path.Split('\\').Last();
            if (!NameOk(service)) return false;
            if (IsServiceBinaryMissingOnDisk(path, out string? missingExe))
            {
                Log.Warn($"Откат: служба {service} возвращена к исходному типу запуска, но запуск пропущен (файл не найден: {missingExe})");
                return true;
            }
            var result = Sh.Run(Sh.Sys32("sc.exe"), $"start {service}", 15_000);
            if (result.Code is 0 or 1056) return true;
            if (result.Code is 2 or 3)
            {
                Log.Warn($"Откат: служба {service} возвращена к исходному типу запуска, но файл службы отсутствует (код {result.Code})");
                return true;
            }
            Log.Warn($"Откат: не удалось запустить службу {service} (код {result.Code}): {(result.Output ?? "").Trim()}");
            return false;
        }
        return true;
    }

    private static bool IsServiceBinaryMissingOnDisk(string serviceRegPath, out string? exePath)
    {
        exePath = null;
        try
        {
            if (Reg.Get("HKLM", serviceRegPath, "ImagePath") is not string rawImagePath ||
                string.IsNullOrWhiteSpace(rawImagePath))
                return false;

            string candidate = ServiceManager.ExtractExecutablePath(rawImagePath);
            if (string.IsNullOrEmpty(candidate) || candidate.Contains('%') ||
                !candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return false;

            if (SystemHygieneAudit.ProbeFileExistence(candidate) == SystemHygieneAudit.FileProbeResult.NotFound)
            {
                exePath = candidate;
                return true;
            }
        }
        catch { }
        return false;
    }

    private static bool RestoreExtra(TweakExtra item)
    {
        if (!EntryAllowed(item))
        {
            Log.Warn($"Откат пропущен (действие не разрешено): {item?.Kind}");
            return false;
        }
        return item.Kind switch
        {
            "task" => TaskOk(item.Value) && Sh.Run(Sh.Sys32("schtasks.exe"), $"/Change /TN \"{item.Value}\" /Enable", 20_000).Code == 0,
            "taskoff" => TaskOk(item.Value) && Sh.Run(Sh.Sys32("schtasks.exe"), $"/Change /TN \"{item.Value}\" /Disable", 20_000).Code == 0,
            "powerundo" => PowerUndoOk(item.Value) && Sh.Run(Sh.Sys32("powercfg.exe"), item.Value).Code == 0 &&
                Sh.Run(Sh.Sys32("powercfg.exe"), "/setactive SCHEME_CURRENT").Code == 0,
            "powerscheme" => NameOk(item.Value) && Sh.Run(Sh.Sys32("powercfg.exe"), $"/setactive {item.Value}").Code == 0,
            "hibernate" => item.Value == "on" && Sh.Run(Sh.Sys32("powercfg.exe"), "/hibernate on").Code == 0,
            "defender" => DefenderSnapshot.Restore(item.Value!),
            "defender_svc" => DefenderControl.RestoreServicesAndTasks(item.Value!),
            _ => false
        };
    }

    internal static BackupData ReadData(string file) => Normalize(JsonSerializer.Deserialize<BackupData>(File.ReadAllText(file))
        ?? throw new InvalidDataException("Запись отката повреждена."));

    private static readonly Lazy<(Dictionary<string, List<string>> RegMap, Dictionary<string, List<string>> TaskMap)> LegacyCatalogMaps = new(() =>
    {
        var regMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var taskMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        static void AddMap(Dictionary<string, List<string>> map, string key, string tweakId)
        {
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<string>();
                map[key] = list;
            }
            if (!list.Contains(tweakId, StringComparer.Ordinal))
                list.Add(tweakId);
        }

        foreach (var tweak in Catalog.All())
        {
            foreach (var r in tweak.Reg)
                AddMap(regMap, SeenId(r.Hive, r.Path, r.Name), tweak.Id);
            foreach (var (svc, _) in tweak.Svc)
                AddMap(regMap, SeenId("HKLM", @"SYSTEM\CurrentControlSet\Services\" + svc, "Start"), tweak.Id);
            foreach (var task in tweak.Tasks)
                AddMap(taskMap, task, tweak.Id);
        }

        // Known Do-based tweaks that modify registry without declaring RegOp entries.
        AddMap(regMap, SeenId("HKCU", @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", ""), "classic_menu");
        AddMap(regMap, SeenId("HKCU", @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings"), "windowed_opt");
        foreach (var policy in DefenderControl.PolicyValues)
            AddMap(regMap, SeenId(policy.Hive, policy.Path, policy.Name), "defender_off");

        return (regMap, taskMap);
    });

    private static string? PickCandidate(IReadOnlyList<string>? candidates, List<string> backupTweaks)
    {
        if (candidates != null && candidates.Count > 0)
        {
            if (backupTweaks.Count > 0)
            {
                var inBackup = candidates.Where(c => backupTweaks.Contains(c, StringComparer.Ordinal)).ToList();
                if (inBackup.Count == 1) return inBackup[0];
            }
            if (candidates.Count == 1) return candidates[0];
        }
        return backupTweaks.Count == 1 ? backupTweaks[0] : null;
    }

    internal static BackupData Normalize(BackupData data)
    {
        data.Reg ??= new(); data.Tasks ??= new(); data.Tweaks ??= new(); data.PowerUndo ??= new(); data.Extras ??= new();
        var (regMap, taskMap) = LegacyCatalogMaps.Value;

        foreach (var entry in data.Reg)
        {
            if (!string.IsNullOrEmpty(entry.Tweak)) continue;
            regMap.TryGetValue(SeenId(entry.Hive, entry.Path, entry.Name), out var candidates);
            entry.Tweak = PickCandidate(candidates, data.Tweaks);
        }

        foreach (var task in data.Tasks.Where(t => !data.Extras.Any(e => e.Kind == "task" && e.Value == t)))
        {
            taskMap.TryGetValue(task, out var candidates);
            data.Extras.Add(new TweakExtra { Kind = "task", Value = task, Tweak = PickCandidate(candidates, data.Tweaks) });
        }
        foreach (var undo in data.PowerUndo.Where(t => !data.Extras.Any(e => e.Kind == "powerundo" && e.Value == t)))
            data.Extras.Add(new TweakExtra { Kind = "powerundo", Value = undo, Tweak = "usb_pcie_power" });
        if (data.PowerScheme != null && !data.Extras.Any(e => e.Kind == "powerscheme")) data.Extras.Add(new TweakExtra { Kind = "powerscheme", Tweak = "power_high", Value = data.PowerScheme });
        if (data.HibernateWasOn && !data.Extras.Any(e => e.Kind == "hibernate")) data.Extras.Add(new TweakExtra { Kind = "hibernate", Tweak = "hibernate_off", Value = "on" });

        foreach (var extra in data.Extras)
        {
            if (!string.IsNullOrEmpty(extra.Tweak)) continue;
            extra.Tweak = extra.Kind switch
            {
                "task" or "taskoff" => PickCandidate(extra.Value != null && taskMap.TryGetValue(extra.Value, out var c) ? c : null, data.Tweaks),
                "powerundo" => "usb_pcie_power",
                "powerscheme" => "power_high",
                "hibernate" => "hibernate_off",
                "defender" or "defender_svc" => "defender_off",
                _ => data.Tweaks.Count == 1 ? data.Tweaks[0] : null
            };
        }

        return data;
    }

    public const long RestorePointMinFreeBytes = 1024L * 1024 * 1024;
    internal const int RestorePointProbeTimeoutMs = 20_000;
    internal const int RestorePointEnableTimeoutMs = 60_000;
    internal const int RestorePointCreateTimeoutMs = 150_000;

    /// <summary>Last user-facing failure reason from <see cref="CreateRestorePoint(Action{string}?)"/>, or null on success.</summary>
    public static string? LastRestorePointError { get; private set; }

    /// <summary>Pure preflight check: ensures at least 1 GB free on system drive and required services are not disabled (Start=4).</summary>
    internal static string? CheckRestorePointPreflight(long freeBytes, int? vssStart, int? sdrsvcStart, int? swprvStart)
    {
        if (freeBytes >= 0 && freeBytes < RestorePointMinFreeBytes)
        {
            return $"На системном диске меньше 1 ГБ свободного места ({Sh.Size(freeBytes)}). Освободи место и повтори попытку.";
        }

        var disabled = new List<string>();
        if (vssStart == 4) disabled.Add("VSS (Теневое копирование томов)");
        if (sdrsvcStart == 4) disabled.Add("SDRSVC (Архивация Windows)");
        if (swprvStart == 4) disabled.Add("swprv (Поставщик теневого копирования)");

        if (disabled.Count > 0)
        {
            return $"Отключена системная служба (Start=4): {string.Join(", ", disabled)}. Включи её в services.msc.";
        }

        return null;
    }

    /// <summary>Returns true when Enable-ComputerRestore must be executed (protection not confirmed enabled).</summary>
    internal static bool ShouldEnableSystemRestore(bool? protectionEnabled) => protectionEnabled != true;

    /// <summary>Returns true when SystemRestorePointCreationFrequency needs to be temporarily set to 0.</summary>
    internal static bool ShouldOverrideRestoreFrequency(object? currentFreq)
    {
        if (currentFreq is int i && i == 0) return false;
        if (currentFreq is long l && l == 0) return false;
        if (currentFreq is string s && s.Trim() == "0") return false;
        return true;
    }

    /// <summary>Pure parser for restore-point stage errors: timeout, disabled service, low space, HRESULT 0x…, or missing point.</summary>
    internal static string ClassifyRestorePointError(int exitCode, string? output, bool timedOut, string stageName, bool verifiedMissing = false)
    {
        if (timedOut)
            return $"Превышено время ожидания на этапе «{stageName}». Служба теневого копирования Windows (VSS) отвечает слишком долго.";

        if (verifiedMissing)
            return "Команда завершилась, но новая точка восстановления не появилась в списке Windows.";

        string text = (output ?? "").Trim();
        var hexMatch = System.Text.RegularExpressions.Regex.Match(text, @"0x[0-9a-fA-F]{8}");
        string? code = hexMatch.Success ? hexMatch.Value.ToUpperInvariant() : null;

        if (code != null)
        {
            return code switch
            {
                "0X80070422" => $"Служба восстановления или VSS отключена (код {code}).",
                "0X80070070" or "0X8004230F" or "0X8004231F" => $"Недостаточно свободного места для теневой копии (код {code}).",
                "0X80070005" => $"Отказано в доступе при создании точки восстановления (код {code}).",
                "0X80042302" or "0X80042306" or "0X8004230C" => $"Ошибка службы теневого копирования томов VSS (код {code}).",
                "0X81000203" => $"Защита системы на системном диске отключена (код {code}).",
                _ => $"Ошибка Windows ({code}) на этапе «{stageName}»."
            };
        }

        string lower = text.ToLowerInvariant();
        if (lower.Contains("1058") || lower.Contains("disabled") || lower.Contains("отключ"))
            return "Защита системы или служба теневого копирования (VSS) отключена.";
        if (lower.Contains("space") || lower.Contains("места") || lower.Contains("disk full"))
            return "Недостаточно свободного места на системном диске для создания точки восстановления.";
        if (lower.Contains("1440") || lower.Contains("frequency") || lower.Contains("24"))
            return "Windows ограничила частоту создания точек восстановления (не чаще 1 раза в сутки).";
        if (exitCode != 0 && text.Length > 0 && text.Length <= 180 && text.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё'))
            return text;

        return "Не удалось создать точку восстановления Windows. Проверь защиту системы: Пуск → «Создание точки восстановления».";
    }

    private static int? ReadServiceStart(string serviceName)
    {
        var v = Reg.Get("HKLM", $@"SYSTEM\CurrentControlSet\Services\{serviceName}", "Start");
        return v is int i ? i : v is long l ? (int)l : null;
    }

    private static long SystemDriveFreeBytes()
    {
        try
        {
            string root = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return -1; }
    }

    private static bool? ProbeSystemRestoreEnabled()
    {
        const string probeScript =
            "$d = $env:SystemDrive.TrimEnd('\\'); $on = $false; " +
            "try { " +
            "  $cfg = Get-CimInstance -Namespace root\\default -ClassName SystemRestoreConfig -ErrorAction Stop; " +
            "  if ($cfg -and $cfg.RPSessionInterval -gt 0) { " +
            "    $clients = (Get-ItemProperty 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\SPP\\Clients' -ErrorAction SilentlyContinue).'{09F7EDC5-294E-4180-AF6A-FB0F6A5D7006}'; " +
            "    if ($clients) { " +
            "      $dl = $d.TrimEnd(':'); " +
            "      foreach ($e in $clients) { " +
            "        if ($e -and ($e -match ([regex]::Escape($d)) -or $e -match ($dl + '%3A'))) { $on = $true; break } " +
            "      } " +
            "    } " +
            "  } " +
            "} catch { 'UNKNOWN'; return }; " +
            "if ($on) { 'ENABLED' } else { 'DISABLED' }";

        var (code, output) = Sh.PS(probeScript, RestorePointProbeTimeoutMs);
        if (code != 0 || string.IsNullOrWhiteSpace(output)) return null;
        string trimmed = output.Trim();
        if (trimmed.Contains("ENABLED", StringComparison.OrdinalIgnoreCase)) return true;
        if (trimmed.Contains("DISABLED", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    public static bool CreateRestorePoint() => CreateRestorePoint(null);

    public static bool CreateRestorePoint(Action<string>? onStage)
    {
        LastRestorePointError = null;
        var totalSw = System.Diagnostics.Stopwatch.StartNew();
        Log.Write("Создание точки восстановления…");

        // Stage 1: Fast preflight (free space, VSS/SDRSVC/swprv services, protection probe)
        const string stage1 = "Проверяю защиту системы, службы и свободное место…";
        onStage?.Invoke(stage1);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long freeBytes = SystemDriveFreeBytes();
        int? vssStart = ReadServiceStart("VSS");
        int? sdrsvcStart = ReadServiceStart("SDRSVC");
        int? swprvStart = ReadServiceStart("swprv");
        string? preflightErr = CheckRestorePointPreflight(freeBytes, vssStart, sdrsvcStart, swprvStart);
        if (preflightErr != null)
        {
            LastRestorePointError = preflightErr;
            Log.Warn($"Точка восстановления: предпроверка не пройдена ({sw.ElapsedMilliseconds} мс): {preflightErr}");
            return false;
        }

        bool? protectionEnabled = ProbeSystemRestoreEnabled();
        Log.Skip($"Точка восстановления: предпроверка {sw.ElapsedMilliseconds} мс (свободно {(freeBytes >= 0 ? Sh.Size(freeBytes) : "?")}, защита={protectionEnabled?.ToString() ?? "неизвестно"})");

        // Stage 2: Enable System Restore only if not confirmed enabled
        if (ShouldEnableSystemRestore(protectionEnabled))
        {
            const string stage2 = "Включаю защиту системы…";
            onStage?.Invoke(stage2);
            sw.Restart();
            var (enCode, enOut) = Sh.PS("Enable-ComputerRestore -Drive \"$env:SystemDrive\\\" -ErrorAction Stop; 'OK'", RestorePointEnableTimeoutMs);
            bool enTimedOut = enCode == -1 && string.Equals(enOut, Sh.TimedOut, StringComparison.Ordinal);
            Log.Skip($"Точка восстановления: включение защиты {sw.ElapsedMilliseconds} мс (код {enCode})");
            if (enTimedOut || !(enOut ?? "").Split('\n').Any(l => l.Trim() == "OK"))
            {
                string err = ClassifyRestorePointError(enCode, enOut, enTimedOut, "включение защиты системы");
                LastRestorePointError = err;
                Log.Warn($"Точка восстановления: {err} (всего {totalSw.ElapsedMilliseconds} мс)");
                return false;
            }
        }
        else
        {
            Log.Skip("Точка восстановления: защита системы уже включена, шаг Enable-ComputerRestore пропущен");
        }

        // Stage 3: Temporarily lift 24h frequency limit only if not already 0, then run Checkpoint-Computer
        const string SR = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", FREQ = "SystemRestorePointCreationFrequency";
        var prevFreq = Reg.Get("HKLM", SR, FREQ);
        bool changedFreq = ShouldOverrideRestoreFrequency(prevFreq);
        if (changedFreq) Reg.SetNoBackup("HKLM", SR, FREQ, 0);

        const string stage3 = "Windows создаёт точку восстановления…";
        onStage?.Invoke(stage3);
        sw.Restart();
        (int code, string outp) res;
        try
        {
            res = Sh.PS($"Checkpoint-Computer -Description 'Merno {DateTime.Now:yyyy-MM-dd HH:mm}' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop; 'OK'", RestorePointCreateTimeoutMs);
        }
        finally
        {
            if (changedFreq)
            {
                if (prevFreq == null) Reg.Delete("HKLM", SR, FREQ);
                else Reg.SetNoBackup("HKLM", SR, FREQ, prevFreq, prevFreq is int ? RegistryValueKind.DWord : RegistryValueKind.String);
            }
        }
        long createMs = sw.ElapsedMilliseconds;
        bool createTimedOut = res.code == -1 && string.Equals(res.outp, Sh.TimedOut, StringComparison.Ordinal);
        string outp = res.outp ?? "";
        Log.Skip($"Точка восстановления: Checkpoint-Computer {createMs} мс (код {res.code})");

        if (createTimedOut || !outp.Split('\n').Any(l => l.Trim() == "OK"))
        {
            string err = ClassifyRestorePointError(res.code, outp, createTimedOut, "создание точки восстановления");
            LastRestorePointError = err;
            Log.Warn($"Точка восстановления: {err} (всего {totalSw.ElapsedMilliseconds} мс)");
            return false;
        }

        // Stage 4: Verify that the restore point actually appeared in WMI
        const string stage4 = "Проверяю, что точка восстановления создана…";
        onStage?.Invoke(stage4);
        sw.Restart();
        var (found, name, when) = LastRestorePoint();
        Log.Skip($"Точка восстановления: проверка WMI {sw.ElapsedMilliseconds} мс (found={found}, name={name})");
        if (found && name.StartsWith("Merno", StringComparison.OrdinalIgnoreCase) && (DateTime.Now - when).TotalMinutes < 10)
        {
            LastRestorePointError = null;
            Log.Ok($"Точка восстановления «{name}» создана в {when:HH:mm} ({totalSw.Elapsed.TotalSeconds:0.0} с)");
            return true;
        }

        LastRestorePointError = ClassifyRestorePointError(res.code, outp, timedOut: false, "проверка точки восстановления", verifiedMissing: true);
        Log.Warn($"Точка восстановления: {LastRestorePointError} (всего {totalSw.ElapsedMilliseconds} мс)");
        return false;
    }
}
