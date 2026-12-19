// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;

namespace Merno;

/// <summary>Точка входа: ловит любые ошибки запуска и сохраняет их в файл на рабочем столе.</summary>
public static class Program
{
    /// <summary>Одна копия Merno: пока держим мьютекс, повторный запуск только показывает окно уже запущенной.</summary>
    private static Mutex? _instance;
    /// <summary>Companion Local\ mutex so elevated Inno Setup detects a running instance via CheckForMutexes.</summary>
    private static Mutex? _installerMutex;
    /// <summary>Сигнал «покажи окно» от повторного запуска.</summary>
    internal static EventWaitHandle? ShowSignal;
    private const string ShowName = "Local\\Merno.ShowWindow";

    [STAThread]
    public static void Main()
    {
        var args = Environment.GetCommandLineArgs();

        // helper-режим: запускается без прав, разбирает только один файл и ничего не меняет
        if (Merno.Core.Helper.TryRun(args)) return;

        if (Merno.Core.ElevatedJobRunner.TryRun(args)) return;

        // Installed kit: native host sanitizes the environment before loading CLR; no native extraction.
        // Установленная версия не распаковывает файлы в %TEMP%: управляемые сборки single-file
        // загружаются из памяти, а нативные — лежат в Program Files и проверяются нативным запускателем.
        bool Has(string a) => args.Any(x => x.Equals(a, StringComparison.OrdinalIgnoreCase));
        bool updated = Has("--updated") || Has("--restart");   // --restart: перезапуск после смены темы — ждём, пока закроется прежняя копия
        App.StartInTray = Has("--tray");
        App.ModeSwitched = Has("--mode-switched");
        // служебный режим снимков экрана для проверки внешнего вида: --shot <папка> [страницы]
        int si = Array.FindIndex(args, a => a.Equals("--shot", StringComparison.OrdinalIgnoreCase));
        if (si >= 0 && si + 1 < args.Length)
        {
            MainWindow.ShotDir = args[si + 1];
            Merno.Core.AppSettings.ReadOnly = true;   // снимки ничего не сохраняют
            if (si + 2 < args.Length) MainWindow.ShotPages = args[si + 2];
            try { var app = new App(); app.InitializeComponent(); app.Run(); } catch (Exception ex) { try { File.WriteAllText(Path.Combine(args[si + 1], "shot-error.txt"), ex.ToString()); } catch { } }
            return;
        }
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        App.IsAdmin = new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        try
        {
            // До настроек, отчётов, заданий и любых изменений Windows.
            Merno.Core.ProcessEnvironment.Initialize();
            try
            {
                if (App.IsAdmin)
                {
                    if (!Merno.Core.SafeBoot.CleanupStored() && Merno.Core.SafeBoot.NormalBoot)
                        Merno.Core.Log.Warn("Не удалось убрать прежнюю запись безопасного режима.");
                }
                else if (Merno.Core.SafeBoot.HasPending && Merno.Core.SafeBoot.NormalBoot && !App.StartInTray)
                {
                    var sbRes = Elevation.Run(new Merno.Core.ElevatedJob { Tool = "safeboot_cleanup" });
                    if (!sbRes.Ok || !string.IsNullOrEmpty(sbRes.Message))
                        Merno.Core.Log.Warn("Не удалось убрать прежнюю запись безопасного режима: " + (sbRes.Message ?? "отменено"));
                }
            }
            catch (Exception ex) { Merno.Core.Log.Warn("Не удалось убрать прежнюю запись безопасного режима: " + ex.Message); }
            if (Merno.Core.Log.DataWarning != null)
                MessageBox.Show(Merno.Core.Log.DataWarning + "\n\nMerno начнёт с новыми настройками. Старые копии отката автоматически не загружаются.",
                    "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось подготовить защищённую папку Merno. Программа остановлена.\n\n" +
                ex.GetBaseException().Message, "Merno", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        // системные сбои (нарушение доступа в чужой DLL) не доходят до AppDomain.UnhandledException.
        // После --shot: режим снимков ничего не отправляет.
        Merno.Core.CrashReport.InstallNativeHandler();
        bool owned = false;
        try
        {
            // старый выпуск держит Local-мьютекс; после обновления/перезапуска его нужно дождаться по PID
            if (updated) Merno.Core.SingleInstance.WaitForOldProcess(args);
            _instance = Merno.Core.SingleInstance.Create(out bool created, out bool isGlobal);
            owned = created;
            if (!created)
            {
                if (updated)
                {
                    // после обновления или --restart старая копия ещё закрывается: ждём и при зависании завершаем по PID
                    Merno.Core.SingleInstance.WaitForOldProcess(args);
                    try { owned = _instance!.WaitOne(10_000); } catch (AbandonedMutexException) { owned = true; }
                    if (!owned)
                    {
                        if (!App.StartInTray)
                            try { using var ev = EventWaitHandle.OpenExisting(ShowName); ev.Set(); } catch { }
                        return;
                    }
                }
                else
                {
                    // уже запущено: просим ту копию показать окно (при автозапуске в трей — просто выходим)
                    if (!App.StartInTray)
                        try { using var ev = EventWaitHandle.OpenExisting(ShowName); ev.Set(); } catch { }
                    return;
                }
            }
            if (owned && isGlobal) _installerMutex = Merno.Core.SingleInstance.CreateInstallerSignal();
            ShowSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        }
        catch { /* без защиты от второй копии программа всё равно работает */ }

        // Рабочие папки прошлых запусков (установщики, TEMP дочерних программ): только когда мы единственная копия,
        // в фоне, чтобы не задерживать окно.
        if (owned)
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string dir = App.IsAdmin ? Merno.Core.Log.DataDir : Merno.Core.Log.UserDataDir;
                    int removed = Merno.Core.TrustedDataDirectory.RemoveStaleWorkDirectories(dir);
                    if (removed > 0) Merno.Core.Log.Skip($"Удалены рабочие папки прошлых запусков: {removed}");
                }
                catch (Exception ex) { Merno.Core.Log.Warn("Уборка рабочих папок: " + ex.Message); }
            });

        try
        {
            var app = new App();
            app.InitializeComponent();
            app.Run();
            GC.KeepAlive(_instance);
            GC.KeepAlive(_installerMutex);
        }
        catch (Exception ex)
        {
            // отчёт ляжет в папку данных — при следующем запуске его предложат отправить в Telegram (Core/CrashReport.cs)
            Merno.Core.CrashReport.Handle(ex, "Запуск", fatal: true);
            string text = $"Merno {App.Version}: ошибка запуска {DateTime.Now:dd.MM.yyyy HH:mm:ss}\r\n\r\n{ex}";
            try
            {
                var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Ошибка запуска Merno.txt");
                Merno.Core.Unelevated.WriteText(file, Merno.Core.CrashReport.Sanitize(text, int.MaxValue));
            }
            catch { }
            MessageBox.Show("Программа не смогла запуститься.\n\n" + ex.GetBaseException().Message +
                            "\n\nПодробности сохранены на рабочем столе в файле «Ошибка запуска Merno.txt».",
                            "Merno", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
