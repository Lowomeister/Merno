// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text.Json;

namespace Merno.Core;

/// <summary>Своя панель в «Быстром доступе»: название и что открыть (программа, файл, папка или адрес ms-settings:).</summary>
public class QuickCustom
{
    public string? Name { get; set; }
    public string? Target { get; set; }
}

/// <summary>Настройки самой программы (не компьютера).</summary>
public class AppSettings
{
    public bool Advanced { get; set; }
    public bool SideOpen { get; set; }
    public bool Onboarded { get; set; }
    /// <summary>Step index (0-based) to resume the interactive tour from, or -1 if nothing to resume.</summary>
    public int TourResumeStep { get; set; } = -1;
    /// <summary>User dismissed the "Continue tour" banner on Overview.</summary>
    public bool TourResumeDismissed { get; set; }
    /// <summary>Выбранная сортировка на страницах (номер варианта).</summary>
    public int SortUninstall { get; set; }
    public int SortStartup { get; set; }
    public int SortClean { get; set; }
    /// <summary>Проверять обновления при каждом запуске.</summary>
    public bool AutoUpdateCheck { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    /// <summary>Итог последней проверки — для строки в Настройках.</summary>
    public string? LastUpdateResult { get; set; }
    /// <summary>Случайный номер установки из прежних версий. Не создаётся и не используется; оставлено, чтобы старый settings.json читался.</summary>
    public string? InstallId { get; set; }
    /// <summary>Прежняя галочка «Отправлять отчёты об ошибках». Не используется: Merno сам ничего не отправляет, отчёт о сбое
    /// предлагается скопировать и написать в Telegram (Core/CrashReport.cs). Оставлено, чтобы старый settings.json читался.</summary>
    public bool CrashReports { get; set; }
    /// <summary>Что делать при закрытии окна: 0 — ещё не спрашивали, 1 — свернуть в трей, 2 — закрыть программу.</summary>
    public int CloseAction { get; set; }
    /// <summary>Размер интерфейса в процентах; 0 — «Авто» (по ширине монитора).</summary>
    public int UiScale { get; set; }
    /// <summary>Повышенная (плавная) анимация интерфейса внутри Merno, независимо от настроек Windows.</summary>
    public bool SmoothAnimations { get; set; } = true;
    /// <summary>Подсказку «Merno работает в трее» уже показывали.</summary>
    public bool TrayHintShown { get; set; }
    /// <summary>Запуск вместе с Windows (задание «Merno» в Планировщике).</summary>
    public bool Autostart { get; set; }
    /// <summary>«Быстрый доступ»: какие панели показывать (id из каталога). null — набор по умолчанию.</summary>
    public List<string>? QuickPanels { get; set; }
    /// <summary>«Быстрый доступ»: свои панели пользователя.</summary>
    public List<QuickCustom> QuickCustom { get; set; } = new();
    /// <summary>Тема оформления (id из Theme.All).</summary>
    public string Theme { get; set; } = "teal";
    /// <summary>Значок в окне, на панели задач и в трее: "smooth" (базовый, он же у exe и ярлыка) или "pixel".</summary>
    public string Logo { get; set; } = "smooth";
    /// <summary>Интенсивность снегопада в новогодней теме: 0 — Нет, 1 — Слабый, 2 — Снегопад, 3 — Метель.</summary>
    public int SnowLevel { get; set; } = 2;
    /// <summary>Пользователь нажал «Понятно» под итогами проверки — советы скрыты до следующей проверки.</summary>
    public bool CheckDismissed { get; set; }
    public List<string> StartupAdviceIgnored { get; set; } = new();
    public Dictionary<string, string> KeptDriverVersions { get; set; } = new();
    /// <summary>Мастер «Настройка» пройден (нажали «Начать»): «Главная» дальше открывается на «Проверке».</summary>
    public bool FirstRunDone { get; set; }
    /// <summary>Программы, которые winget «обновляет» без толку (ChatGPT и др.): Id → версия, на которой застряли.
    /// Пока версия та же — в «Обновлениях программ» они отдельно, без галочки.</summary>
    public Dictionary<string, string> UpdStuck { get; set; } = new();
    /// <summary>«Застрявшие» обновления, которые пользователь скрыл («✕»): Id → версия (To). Новая версия — снова показываем.</summary>
    public Dictionary<string, string> UpdStuckHidden { get; set; } = new();
    /// <summary>Winget IDs of apps whose updates the user chose to ignore completely.</summary>
    public List<string> UpdIgnored { get; set; } = new();
    /// <summary>Winget ID -> skipped target version (To). When a newer/different version appears, the update is shown again.</summary>
    public Dictionary<string, string> UpdSkippedVersions { get; set; } = new();
    /// <summary>Ограничение скорости скачивания, Мбит/с; 0 — без ограничения (Core/NetLimit.cs).</summary>
    public int DownloadLimitMbps { get; set; }
    /// <summary>Способ скачивания winget «do» поставил Merno (для лимита) — при снятии лимита убрать.</summary>
    public bool WingetDoByMerno { get; set; }
    /// <summary>Политику «Оптимизации доставки» поставил Merno; прежние значения хранятся в netlimit.json.</summary>
    public bool NetLimitByMerno { get; set; }
    /// <summary>Bitmask of MemoryCleanAreas selected by the user; 0 means default areas.</summary>
    public int RamCleanMask { get; set; }
    /// <summary>Whether background automatic RAM cleaning is enabled.</summary>
    public bool RamAutoCleanEnabled { get; set; }
    /// <summary>Auto-clean interval in minutes (0 = off; 5, 15, 30, 60).</summary>
    public int RamAutoCleanIntervalMinutes { get; set; } = MemoryCleaner.DefaultAutoCleanIntervalMinutes;
    /// <summary>Auto-clean RAM load threshold in percent (0 = off; 70, 80, 90).</summary>
    public int RamAutoCleanThresholdPercent { get; set; } = MemoryCleaner.DefaultAutoCleanThresholdPercent;
    /// <summary>UTC timestamp of the last successful RAM cleanup (default if never cleaned).</summary>
    public DateTime RamLastCleanUtc { get; set; }
    /// <summary>Bytes freed during the last successful RAM cleanup.</summary>
    public long RamLastCleanFreedBytes { get; set; }
    /// <summary>Whether the last successful RAM cleanup was triggered automatically.</summary>
    public bool RamLastCleanAuto { get; set; }
    /// <summary>Tweak IDs explicitly applied by the user (used for drift detection after Windows updates).</summary>
    public List<string> AppliedTweakIds { get; set; } = new();
    /// <summary>Last Windows build snapshot (Build.UBR) recorded when tweaks were applied or verified.</summary>
    public string? LastOsBuild { get; set; }
    /// <summary>Время последнего сохранения настроек (UTC).</summary>
    public DateTime UiUpdatedUtc { get; set; }

    private static string FilePath => Path.Combine(Log.DataDir, "settings.json");
    private static string LegacyUserDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Merno");

    /// <summary>Legacy per-user UI settings schema from pre-2.3 non-admin builds, used only for one-time migration.</summary>
    internal sealed class LegacyUserUiSettings
    {
        public DateTime UiUpdatedUtc { get; set; }
        public bool Advanced { get; set; }
        public bool SideOpen { get; set; }
        public bool Onboarded { get; set; }
        public int TourResumeStep { get; set; } = -1;
        public bool TourResumeDismissed { get; set; }
        public bool FirstRunDone { get; set; }
        public int SortUninstall { get; set; }
        public int SortStartup { get; set; }
        public int SortClean { get; set; }
        public bool AutoUpdateCheck { get; set; } = true;
        public DateTime LastUpdateCheck { get; set; }
        public string? LastUpdateResult { get; set; }
        public int CloseAction { get; set; }
        public int UiScale { get; set; }
        public bool SmoothAnimations { get; set; } = true;
        public bool TrayHintShown { get; set; }
        public List<string>? QuickPanels { get; set; }
        public List<QuickCustom> QuickCustom { get; set; } = new();
        public string Theme { get; set; } = "teal";
        public string Logo { get; set; } = "smooth";
        public int SnowLevel { get; set; } = 2;
        public bool CheckDismissed { get; set; }
        public List<string> StartupAdviceIgnored { get; set; } = new();
        public Dictionary<string, string> KeptDriverVersions { get; set; } = new();
        public Dictionary<string, string> UpdStuck { get; set; } = new();
        public Dictionary<string, string> UpdStuckHidden { get; set; } = new();
        public List<string> UpdIgnored { get; set; } = new();
        public Dictionary<string, string> UpdSkippedVersions { get; set; } = new();
        public int RamCleanMask { get; set; }
        public bool RamAutoCleanEnabled { get; set; }
        public int RamAutoCleanIntervalMinutes { get; set; } = MemoryCleaner.DefaultAutoCleanIntervalMinutes;
        public int RamAutoCleanThresholdPercent { get; set; } = MemoryCleaner.DefaultAutoCleanThresholdPercent;
        public DateTime RamLastCleanUtc { get; set; }
        public long RamLastCleanFreedBytes { get; set; }
        public bool RamLastCleanAuto { get; set; }
        public List<string> AppliedTweakIds { get; set; } = new();
        public string? LastOsBuild { get; set; }

        public void ApplyTo(AppSettings target)
        {
            target.UiUpdatedUtc = UiUpdatedUtc != default ? UiUpdatedUtc : DateTime.UtcNow;
            target.Advanced = Advanced;
            target.SideOpen = SideOpen;
            target.Onboarded = Onboarded;
            target.TourResumeStep = TourResumeStep;
            target.TourResumeDismissed = TourResumeDismissed;
            target.FirstRunDone = FirstRunDone;
            target.SortUninstall = SortUninstall;
            target.SortStartup = SortStartup;
            target.SortClean = SortClean;
            target.AutoUpdateCheck = AutoUpdateCheck;
            target.LastUpdateCheck = LastUpdateCheck;
            target.LastUpdateResult = LastUpdateResult;
            target.CloseAction = CloseAction;
            target.UiScale = UiScale;
            target.SmoothAnimations = SmoothAnimations;
            target.TrayHintShown = TrayHintShown;
            target.QuickPanels = QuickPanels;
            target.QuickCustom = QuickCustom ?? new();
            target.Theme = string.IsNullOrWhiteSpace(Theme) ? "teal" : Theme;
            target.Logo = string.IsNullOrWhiteSpace(Logo) ? "smooth" : Logo;
            target.SnowLevel = Math.Clamp(SnowLevel, 0, 3);
            target.CheckDismissed = CheckDismissed;
            target.StartupAdviceIgnored = StartupAdviceIgnored ?? new();
            target.KeptDriverVersions = KeptDriverVersions ?? new();
            target.UpdStuck = UpdStuck ?? new();
            target.UpdStuckHidden = UpdStuckHidden ?? new();
            target.UpdIgnored = UpdIgnored ?? new();
            target.UpdSkippedVersions = UpdSkippedVersions ?? new();
            target.RamCleanMask = RamCleanMask;
            target.RamAutoCleanEnabled = RamAutoCleanEnabled;
            target.RamAutoCleanIntervalMinutes = MemoryCleaner.SanitizeAutoCleanInterval(RamAutoCleanIntervalMinutes, allowDevInterval: Advanced);
            target.RamAutoCleanThresholdPercent = MemoryCleaner.SanitizeAutoCleanThreshold(RamAutoCleanThresholdPercent);
            target.RamLastCleanUtc = RamLastCleanUtc;
            target.RamLastCleanFreedBytes = RamLastCleanFreedBytes < 0 ? 0 : RamLastCleanFreedBytes;
            target.RamLastCleanAuto = RamLastCleanAuto;
            target.AppliedTweakIds = AppliedTweakIds ?? new();
            target.LastOsBuild = LastOsBuild;
        }
    }

    private bool _saveBlocked;
    public static AppSettings Load() => LoadFrom(FilePath, Log.Warn, Log.Skip);

    /// <summary>
    /// One-time migration from legacy %LOCALAPPDATA%\Merno\ui-settings.json (or settings.json)
    /// into C:\ProgramData\Merno\settings.json. Preserves system settings (Autostart, DownloadLimitMbps)
    /// and renames the legacy file to *.migrated so migration runs at most once.
    /// </summary>
    internal static bool TryMigrateLegacyUserSettings()
    {
        if (ReadOnly || !Environment.IsPrivilegedProcess) return false;
        return TryMigrateLegacyUserSettings(
            FilePath,
            LegacyUserDir,
            renameLegacy: (src, dst) => Unelevated.AsUser(() => { File.Move(src, dst, overwrite: true); return true; }),
            logInfo: Log.Skip,
            logWarn: Log.Skip);
    }

    internal static bool TryMigrateLegacyUserSettings(
        string systemPath,
        string legacyUserDir,
        Action<string, string>? renameLegacy = null,
        Action<string>? logInfo = null,
        Action<string>? logWarn = null)
    {
        if (string.IsNullOrWhiteSpace(systemPath) || string.IsNullOrWhiteSpace(legacyUserDir))
            return false;

        string uiPath = Path.Combine(legacyUserDir, "ui-settings.json");
        string altPath = Path.Combine(legacyUserDir, "settings.json");
        string? sourcePath = File.Exists(uiPath) ? uiPath : (File.Exists(altPath) ? altPath : null);
        if (sourcePath == null) return false;

        try
        {
            if (!SafeFs.IsLocalNoLinks(sourcePath) || !SafeFs.HasNoReparsePoints(sourcePath))
            {
                logWarn?.Invoke("Миграция пользовательских настроек пропущена: небезопасный путь.");
                return false;
            }

            var legacy = JsonSerializer.Deserialize<LegacyUserUiSettings>(File.ReadAllText(sourcePath));
            if (legacy == null) return false;

            bool systemExists = File.Exists(systemPath);
            bool migrated = false;

            if (!systemExists)
            {
                var target = new AppSettings();
                legacy.ApplyTo(target);
                target.SaveTo(systemPath);
                migrated = true;
            }
            else
            {
                var existing = LoadFrom(systemPath, null, logWarn);
                if (!existing._saveBlocked)
                {
                    if (legacy.UiUpdatedUtc != default && legacy.UiUpdatedUtc > existing.UiUpdatedUtc)
                    {
                        legacy.ApplyTo(existing);
                        existing.SaveTo(systemPath);
                        migrated = true;
                    }
                    else if ((existing.QuickCustom == null || existing.QuickCustom.Count == 0) &&
                             legacy.QuickCustom is { Count: > 0 })
                    {
                        existing.QuickCustom = legacy.QuickCustom;
                        existing.SaveTo(systemPath);
                        migrated = true;
                    }
                }
            }

            string archivedPath = sourcePath + ".migrated";
            try
            {
                if (renameLegacy != null) renameLegacy(sourcePath, archivedPath);
                else File.Move(sourcePath, archivedPath, overwrite: true);
            }
            catch (Exception ex)
            {
                logWarn?.Invoke("Не удалось переименовать старый файл настроек после миграции: " + ex.Message);
            }

            if (migrated)
                logInfo?.Invoke("Настройки интерфейса перенесены в защищённую папку Merno.");
            return migrated;
        }
        catch (Exception ex)
        {
            logWarn?.Invoke("Миграция старых настроек: " + ex.GetType().Name + ": " + ex.Message);
            return false;
        }
    }

    /// <param name="warning">понятное сообщение (видно в строке состояния)</param>
    /// <param name="detail">подробности ошибки — только для журнала</param>
    internal static AppSettings LoadFrom(string path, Action<string>? warning, Action<string>? detail = null)
    {
        if (!File.Exists(path)) return new AppSettings();
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? throw new InvalidDataException("Пустые настройки."); }
        catch (Exception ex)
        {
            bool preserved = false;
            try { File.Copy(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"), false); preserved = true; } catch { }
            string reason = ex is JsonException or InvalidDataException ? "файл повреждён" : "файл недоступен";
            warning?.Invoke("Не удалось прочитать настройки: " + reason + ". " + (preserved
                ? "Его копия сохранена рядом, Merno начнёт с настройками по умолчанию."
                : "Merno начнёт с настройками по умолчанию и не будет их сохранять, чтобы не затереть этот файл."));
            detail?.Invoke("Настройки: " + ex.GetType().Name + ": " + ex.Message);
            return new AppSettings { _saveBlocked = !preserved };
        }
    }

    public static bool ReadOnly;
    public void Save()
    {
        if (ReadOnly) return;
        UiUpdatedUtc = DateTime.UtcNow;
        try { SaveTo(FilePath); }
        catch (Exception ex) { Log.Warn("Настройки не сохранены: " + ex.Message); }
    }
    internal void SaveTo(string path)
    {
        if (_saveBlocked) throw new IOException("Сохранение запрещено, пока исходный файл настроек недоступен.");
        AtomicFile.Write(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
