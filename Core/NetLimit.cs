// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Merno.Core;

/// <summary>
/// «Настройки → Ограничить скорость скачивания»: чтобы игры, видео и звонки не тормозили, пока что-то качается.
///  • обновления Windows и Microsoft Store — политика «Оптимизации доставки» (DOMax…DownloadBandwidth, КБ/с);
///  • winget — переключаем на скачивание через ту же «Оптимизацию доставки» (network.downloader = "do"), тогда лимит действует и на него;
///  • собственные скачивания Merno (обновление, Spotify, winget) — паузы в цикле копирования (Pace).
/// </summary>
public static class NetLimit
{
    /// <summary>Варианты в Мбит/с; 0 — без ограничения.</summary>
    public static readonly int[] Choices = { 0, 5, 10, 25, 50, 100 };

    /// <summary>Текущий лимит для скачиваний самого Merno (Мбит/с, 0 — нет). Ставится из настроек при запуске.</summary>
    public static volatile int Mbps;

    const string DoKey = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";
    static readonly string[] Names = { "DOMaxForegroundDownloadBandwidth", "DOMaxBackgroundDownloadBandwidth", "DOMaxDownloadBandwidth" };

    /// <summary>Прежнее значение политики «Оптимизации доставки»: его вернём, когда лимит снимут.</summary>
    public sealed class SavedValue
    {
        public string? Name { get; set; }
        public bool Exists { get; set; }
        public string? Kind { get; set; }
        public long N { get; set; }
        public string? S { get; set; }
        public string? B64 { get; set; }
    }

    /// <summary>Чьи значения сейчас в политике: true — их поставил Merno, а в Values лежат прежние.</summary>
    public sealed class State
    {
        public bool ByMerno { get; set; }
        public List<SavedValue> Values { get; set; } = new();
    }

    public sealed record Result(bool Ok, bool WingetByMerno, bool DoByMerno);

    /// <summary>Пауза после очередной порции, чтобы средняя скорость не превышала лимит. total — скачано байт с начала.</summary>
    public static void Pace(long total, Stopwatch sw)
    {
        int ms = WaitMs(total, sw);
        if (ms > 0) Thread.Sleep(ms);
    }

    public static Task PaceAsync(long total, Stopwatch sw)
    {
        int ms = WaitMs(total, sw);
        return ms > 0 ? Task.Delay(ms) : Task.CompletedTask;
    }

    static int WaitMs(long total, Stopwatch sw)
    {
        int mbps = Mbps;
        if (mbps <= 0) return 0;
        double needSec = total / (mbps * 125_000.0);   // 1 Мбит/с = 125 000 байт/с
        double ms = (needSec - sw.Elapsed.TotalSeconds) * 1000;
        return ms > 5 ? (int)Math.Min(ms, 2000) : 0;
    }

    static string StatePath => Path.Combine(Log.DataDir, "netlimit.json");
    static string PendingPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Merno", "pending-netlimit.txt");

    internal static void SavePending(int mbps) => SavePendingTo(PendingPath, mbps);
    internal static int? ConsumePending() => ConsumePendingFrom(PendingPath);
    internal static void ClearPending() => ClearPendingAt(PendingPath);

    internal static void SavePendingTo(string path, int mbps)
    {
        if (mbps < 0 || mbps > 1000) return;
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(dir)) return;
            Directory.CreateDirectory(dir);
            if (!SafeFs.IsLocalNoLinks(dir) || (File.Exists(path) && !SafeFs.IsLocalNoLinks(path))) return;
            AtomicFile.Write(path, mbps.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) { Log.Skip("NetLimit pending save: " + ex.Message); }
    }

    internal static int? ConsumePendingFrom(string path)
    {
        try
        {
            if (!File.Exists(path) || !SafeFs.IsLocalNoLinks(path)) return null;
            string raw = File.ReadAllText(path).Trim();
            ClearPendingAt(path);
            return int.TryParse(raw, out int v) && v >= 0 && v <= 1000 ? v : null;
        }
        catch { ClearPendingAt(path); return null; }
    }

    internal static void ClearPendingAt(string path)
    {
        try { if (File.Exists(path) && SafeFs.IsLocalNoLinks(path)) File.Delete(path); }
        catch { }
    }

    internal static State LoadState(string path)
    {
        try
        {
            if (!File.Exists(path)) return new State();
            return JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? new State();
        }
        catch (Exception ex)
        {
            Log.Warn("Прежние настройки ограничения скорости не прочитались: " + ex.Message);
            return new State();
        }
    }

    internal static bool SaveState(string path, State state)
    {
        try { AtomicFile.Write(path, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true })); return true; }
        catch (Exception ex) { Log.Warn("Настройки ограничения скорости не сохранены: " + ex.Message); return false; }
    }

    /// <summary>
    /// Записать/снять лимит в политике, не теряя чужие значения: перед первой записью сохраняем текущие,
    /// при снятии возвращаем их. mbps = 0 и чужая политика — не трогаем ничего.
    /// </summary>
    internal static bool ApplyValues(int mbps, State state, Func<string, SavedValue?> read, Action<SavedValue> write,
        Action<string> delete, Action save, out string? error)
    {
        error = null;
        state.Values ??= new();
        if (mbps > 0)
        {
            int kbps = mbps * 125;   // КБ/с
            bool captured = false;
            if (!state.ByMerno)
            {
                state.Values = Names.Select(read).Where(v => v != null).Select(v => v!).ToList();
                state.ByMerno = true;
                captured = true;
                try { save(); }
                catch (Exception ex)
                {
                    state.ByMerno = false; state.Values.Clear();
                    error = "не удалось сохранить прежние значения: " + ex.Message;
                    return false;
                }
            }
            // Snapshot current values before overwriting an existing Merno limit so partial-write rollback restores them.
            List<SavedValue>? prev = captured ? null : Names.Select(read).Where(v => v != null).Select(v => v!).ToList();
            try
            {
                foreach (var name in Names)
                    write(new SavedValue { Name = name, Exists = true, Kind = RegistryValueKind.DWord.ToString(), N = kbps });
                return true;
            }
            catch (Exception ex)
            {
                // частичная запись: возвращаем то, что было до неё
                var rollbackState = prev != null ? new State { ByMerno = state.ByMerno, Values = prev } : state;
                if (!RestoreValues(rollbackState, write, delete, out string? rollback))
                    Log.Warn("Ограничение скорости: не удалось вернуть прежние значения: " + rollback);
                if (captured) { state.ByMerno = false; state.Values.Clear(); try { save(); } catch { } }
                error = ex.Message;
                return false;
            }
        }
        if (!state.ByMerno) return true;   // чужие значения не трогаем
        if (!RestoreValues(state, write, delete, out error)) return false;
        state.ByMerno = false; state.Values.Clear();
        try { save(); } catch (Exception ex) { Log.Warn("Состояние ограничения скорости не сохранено: " + ex.Message); }
        return true;
    }

    internal static bool RestoreValues(State state, Action<SavedValue> write, Action<string> delete, out string? error)
    {
        error = null;
        int failed = 0;
        foreach (var name in Names)
        {
            try
            {
                var saved = state.Values?.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
                if (saved != null && saved.Exists) write(saved);
                else delete(name);
            }
            catch (Exception ex) { failed++; error = ex.Message; }
        }
        if (failed > 0)
        {
            error = $"не удалось вернуть {failed} {SysInfo.Plural(failed, "значение", "значения", "значений")}: {error}";
            return false;
        }
        return true;
    }

    /// <summary>
    /// Применить лимит к Windows и winget. wingetByMerno — ставил ли Merno раньше "do" в настройки winget
    /// (тогда при снятии лимита убираем; свою настройку пользователя не трогаем). doByMerno — стоят ли в политике
    /// значения Merno. Ok = false — политику изменить не удалось; тогда UI не должен показывать «Готово».
    /// </summary>
    public static Result ApplySystem(int mbps, bool wingetByMerno, bool doByMerno)
    {
        Mbps = mbps;
        using var ownSession = Backup.Current == null ? Backup.Session() : null;
        bool hadState = File.Exists(StatePath);
        var state = LoadState(StatePath);
        // настройки старой версии: файла состояния ещё нет, но лимит могла ставить Merno
        if (doByMerno && !state.ByMerno && !hadState) state.ByMerno = true;
        bool wasByMerno = state.ByMerno;
        bool ok; string? error = null;
        try
        {
            RegistryKey? key = null;
            try
            {
                if (mbps > 0)
                {
                    key = Registry.LocalMachine.CreateSubKey(DoKey, true);
                    if (key == null) throw new UnauthorizedAccessException("Нет доступа к политике «Оптимизации доставки».");
                    // старая версия (до netlimit.json) писала ровно mbps*125 во все три значения. Если они совпадают,
                    // это наши значения: чужих не сохраняем, при снятии лимита их можно удалить.
                    if (!state.ByMerno && !hadState && LooksLikeMernoValues(mbps, name => ReadValue(key, name)))
                    {
                        state.ByMerno = true;
                        if (!SaveState(StatePath, state)) throw new IOException("не удалось сохранить файл состояния.");
                    }
                    // прежние политики — в общий «Откат изменений» (как и netlimit.json для снятия лимита)
                    if (!state.ByMerno)
                        foreach (var name in Names) Backup.Record("HKLM", DoKey, name, key);
                }
                else if (state.ByMerno)
                    key = Registry.LocalMachine.OpenSubKey(DoKey, true);   // снимаем только то, что ставили; пустой ключ не создаём
                ok = ApplyValues(mbps, state,
                    name => ReadValue(key, name),
                    value => WriteValue(key, value),
                    name => key?.DeleteValue(name, false),
                    () => { if (!SaveState(StatePath, state)) throw new IOException("не удалось сохранить файл состояния."); },
                    out error);
            }
            finally { key?.Dispose(); }
        }
        catch (Exception ex) { ok = false; error = ex.Message; }
        if (ok)
        {
            if (mbps > 0)
                Log.Ok($"Скорость скачивания ограничена: {mbps} Мбит/с (обновления Windows, Microsoft Store, программы)");
            else if (wasByMerno)
                Log.Ok("Ограничение скорости скачивания снято, прежние значения политики возвращены");
        }
        else Log.Warn("Ограничение скорости для Windows: " + (error ?? "не удалось изменить политику"));
        bool doNow = ok ? mbps > 0 : state.ByMerno;
        if (mbps <= 0 && !wingetByMerno) return new Result(ok, false, doNow);   // менять в winget нечего
        try { return new Result(ok, SetWingetDownloader(mbps > 0, wingetByMerno), doNow); }
        catch (Exception ex) { Log.Skip("Ограничение скорости для winget: " + ex.Message); return new Result(ok, wingetByMerno, doNow); }
    }

    internal static bool LooksLikeMernoValues(int mbps, Func<string, SavedValue?> read)
    {
        long kbps = mbps * 125L;
        return Names.All(name =>
        {
            var v = read(name);
            return v != null && v.Exists && v.N == kbps;
        });
    }

    static SavedValue? ReadValue(RegistryKey? key, string name)
    {
        object? v;
        try { v = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); }
        catch { return null; }
        if (v == null) return null;
        var e = new SavedValue { Name = name, Exists = true, Kind = key!.GetValueKind(name).ToString() };
        switch (v)
        {
            case byte[] b: e.B64 = Convert.ToBase64String(b); break;
            case string[] m: e.S = string.Join("\n", m); break;
            case int i: e.N = (uint)i; break;
            case long l: e.N = l; break;
            default: e.S = v.ToString(); break;
        }
        return e;
    }

    static void WriteValue(RegistryKey? key, SavedValue e)
    {
        if (key == null) throw new UnauthorizedAccessException("Нет доступа к политике «Оптимизации доставки».");
        var kind = Enum.TryParse<RegistryValueKind>(e.Kind, out var parsed) ? parsed : RegistryValueKind.DWord;
        object v = kind switch
        {
            RegistryValueKind.Binary => Convert.FromBase64String(e.B64 ?? ""),
            RegistryValueKind.MultiString => (e.S ?? "").Split('\n'),
            RegistryValueKind.DWord => unchecked((int)(uint)e.N),
            RegistryValueKind.QWord => e.N,
            _ => e.S ?? ""
        };
        key.SetValue(e.Name ?? "", v, kind);
    }

    static string WingetSettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe\LocalState\settings.json");

    /// <summary>on — скачивание winget через «Оптимизацию доставки» (лимит действует). Возвращает, стоит ли теперь значение Merno.</summary>
    static bool SetWingetDownloader(bool on, bool byMerno)
        => Unelevated.AsUser(() => SetWingetDownloaderCore(on, byMerno));
    static bool SetWingetDownloaderCore(bool on, bool byMerno)
    {
        string path = WingetSettingsPath;
        string? dir = Path.GetDirectoryName(path);
        if (dir == null || !Directory.Exists(dir)) return false;   // winget не установлен
        var opts = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        JsonObject? root = null;
        if (File.Exists(path))
        {
            try { root = JsonNode.Parse(File.ReadAllText(path), null, opts) as JsonObject; }
            catch { Log.Skip("Настройки winget не прочитались. Оставляю их без изменений"); return byMerno; }
        }
        root ??= new JsonObject { ["$schema"] = "https://aka.ms/winget-settings.schema.json" };
        var net = root["network"] as JsonObject;
        string? cur = net?["downloader"]?.GetValue<string>();
        if (on)
        {
            if (cur == "do") return byMerno;        // уже так (сами или пользователь)
            if (cur != null && cur != "default") { Log.Skip($"winget: у тебя выбран способ скачивания «{cur}». Оставляю его без изменений. Ограничение скорости для winget не действует"); return false; }
            if (net == null) root["network"] = net = new JsonObject();
            net["downloader"] = "do";
            Write(path, root);
            return true;
        }
        if (!byMerno || cur != "do") return false;  // ставил не Merno — оставляем как есть
        net?.Remove("downloader");
        if (net != null && net.Count == 0) root.Remove("network");
        Write(path, root);
        return false;
    }

    static void Write(string path, JsonObject root) =>
        AtomicFile.Write(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}
