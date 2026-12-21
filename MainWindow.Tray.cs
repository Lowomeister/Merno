// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Merno.Core;

namespace Merno;

// Нативный значок в трее (Shell_NotifyIconW через TrayIcon, без WinForms),
// тёмное меню значка (WPF ContextMenu из Dark.xaml), закрытие в трей, автозапуск и показ окна по второму запуску
public partial class MainWindow
{
    private TrayIcon? _tray;
    private ContextMenu? _trayMenu;
    private readonly List<MenuItem> _trayBusyItems = new();
    private bool _autostartGuard;

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);

    private void InitTray()
    {
        if (ShotDir != null) return;
        TrayIcon? tray = null;
        try
        {
            var (icon, owns) = LoadTrayIcon();
            tray = new TrayIcon("Merno", icon, owns);
            tray.LeftClick += ShowFromTray;
            tray.RightClick += ShowTrayMenu;
            tray.DoubleClick += ShowFromTray;
            tray.BalloonClick += ShowFromTray;
            _tray = tray;
        }
        catch (Exception ex)
        {
            tray?.Dispose();
            _tray = null;
            Log.Warn("Значок в трее: " + ex.Message);
        }

        // повторный запуск Merno — показать это окно
        if (Program.ShowSignal != null)
            _showWait = ThreadPool.RegisterWaitForSingleObject(Program.ShowSignal,
                (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray)), null, -1, false);

        // «При закрытии окна»
        // 0: спросить при первом закрытии (так по умолчанию)
        SetCloseAsk.IsChecked = _settings.CloseAction is not (1 or 2);
        SetCloseTray.IsChecked = _settings.CloseAction == 1;
        SetCloseExit.IsChecked = _settings.CloseAction == 2;
        SetCloseAsk.Checked += (_, _) => { _settings.CloseAction = 0; _settings.Save(); Log.Write("При закрытии окна: спросить"); };
        SetCloseTray.Checked += (_, _) => { _settings.CloseAction = 1; _settings.Save(); Log.Write("При закрытии окна: сворачивать в трей"); };
        SetCloseExit.Checked += (_, _) => { _settings.CloseAction = 2; _settings.Save(); Log.Write("При закрытии окна: закрывать программу"); };

        // «Запускать вместе с Windows»: показываем реальное состояние задания в Планировщике
        _autostartGuard = true; SetAutostart.IsChecked = _settings.Autostart; _autostartGuard = false;
        SetAutostart.Checked += (_, _) => ToggleAutostart(true);
        SetAutostart.Unchecked += (_, _) => ToggleAutostart(false);
        Task.Run(Autostart.SyncDetailed).ContinueWith(t =>
        {
            if (t.IsFaulted) { _ = t.Exception; return; }
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                var (on, unsafeTask) = t.Result;
                if (_settings.Autostart != on) { _settings.Autostart = on; _settings.Save(); }
                _autostartGuard = true; SetAutostart.IsChecked = on; _autostartGuard = false;
                if (unsafeTask && !App.IsAdmin)
                {
                    if (Ask("Обнаружено устаревшее или небезопасное задание автозапуска Merno в Планировщике заданий.\n\nОтключить его с правами администратора?",
                            "Автозапуск Merno", MessageBoxImage.Warning, "Отключить", "Позже"))
                    {
                        if (_busy || _externalJobActive)
                        {
                            EnqueueOrRun("Отключение небезопасного автозапуска", async () =>
                            {
                                var r = await RunElevatedJobAsync(new ElevatedJob { AutostartOn = false }, "Отключаю небезопасный автозапуск с правами администратора…");
                                if (r != null && r.Ok) SetStatus("Небезопасный автозапуск Merno отключён");
                                else SetStatus(!string.IsNullOrEmpty(r?.Message) ? r.Message : "Не удалось отключить небезопасный автозапуск. Удалите задание «Merno» в Планировщике заданий.");
                            }, "autostart:unsafe-off");
                        }
                        else
                        {
                            var r = await RunElevatedJobAsync(new ElevatedJob { AutostartOn = false }, "Отключаю небезопасный автозапуск с правами администратора…");
                            if (r != null && r.Ok) SetStatus("Небезопасный автозапуск Merno отключён");
                            else SetStatus(!string.IsNullOrEmpty(r?.Message) ? r.Message : "Не удалось отключить небезопасный автозапуск. Удалите задание «Merno» в Планировщике заданий.");
                        }
                    }
                    else
                    {
                        SetStatus("Внимание: небезопасное задание автозапуска «Merno» всё ещё активно.");
                    }
                }
            }));
        });
    }

    private (IntPtr Icon, bool Owns) LoadTrayIcon()
    {
        try
        {
            // в цветах выбранной темы
            var themed = ThemedTrayIcon();
            if (themed != IntPtr.Zero) return (themed, true);
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/logo.png"));
            if (res != null)
            {
                using var st = res.Stream;
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.StreamSource = st;
                bmp.EndInit();
                bmp.Freeze();
                IntPtr h = TrayIcon.CreateIconFromBitmap(bmp, TrayIcon.SmallIconWidth, TrayIcon.SmallIconHeight);
                if (h != IntPtr.Zero) return (h, true);
            }
        }
        catch (Exception ex) { Log.Skip("Значок трея из ресурсов: " + ex.Message); }
        return TrayIcon.LoadDefaultIcon(Environment.ProcessPath);
    }

    /// <summary>Ожидание сигнала «покажи окно»; снимаем при закрытии, иначе после смены темы сигнал мог уйти старому окну.</summary>
    private RegisteredWaitHandle? _showWait;

    private void DisposeTray()
    {
        try { _showWait?.Unregister(null); _showWait = null; } catch { }
        try { _tray?.Dispose(); _tray = null; } catch { }
    }

    private void Balloon(string text, string title = "Merno")
    {
        Log.Skip($"Уведомление в трее: {text}");
        try { _tray?.ShowBalloon(title, text); } catch { }
    }

    /// <summary>Запуск с --tray: окно не показываем (сведения о компьютере, «Что нового» и проверка обновлений — когда окно откроют).</summary>
    public void StartHidden()
    {
        ShowInTaskbar = false;
        try { new WindowInteropHelper(this).EnsureHandle(); } catch { }
        Log.Skip("Merno запущен в трее");
        if (_tray == null) Show();   // значка нет — без окна программой не воспользоваться
    }

    private void ShowFromTray()
    {
        try
        {
            ShowInTaskbar = true;
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = _restoreState;
            Activate();
            Topmost = true; Topmost = false;   // поверх остальных окон, даже если Windows не дала фокус
            Focus();
        }
        catch (Exception ex) { Log.Warn("Показ окна: " + ex.Message); }
    }

    private void HideToTray()
    {
        if (_tray == null) { WindowState = WindowState.Minimized; return; }
        Hide();
        ShowInTaskbar = false;
        Log.Skip("Окно свёрнуто в трей");
        if (!_settings.TrayHintShown)
        {
            _settings.TrayHintShown = true; _settings.Save();
            Balloon("Merno свёрнут в трей. Дважды щёлкните по значку, чтобы открыть Merno. Правый щелчок открывает меню быстрых действий.");
        }
    }

    /// <summary>Каким было окно до сворачивания — чтобы из трея вернуть развёрнутым, если было развёрнуто.</summary>
    private WindowState _restoreState = WindowState.Normal;

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        // «Свернуть» оставляет окно на панели задач; в трей уходит только по крестику
        if (WindowState != WindowState.Minimized) _restoreState = WindowState;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || App.ForceExit || _themeSwap) return;
        int act = _settings.CloseAction;
        if (act == 0 && _tray != null)
        {
            bool tray = MernoDialog("Свёрнутый Merno ждёт в трее. Правый щелчок по значку открывает очистку временных файлов и кэша обновлений, и другие действия. " +
                                    "Выбор можно поменять в «Настройках» → «При закрытии окна».",
                                    "Свернуть Merno в трей или закрыть?", "Свернуть", "Закрыть", false);
            act = tray ? 1 : 2;
            _settings.CloseAction = act; _settings.Save();
            SetCloseAsk.IsChecked = false; SetCloseTray.IsChecked = act == 1; SetCloseExit.IsChecked = act == 2;
        }
        if (act == 1 && _tray != null) { e.Cancel = true; HideToTray(); return; }
        if (_winInstalling && !Ask("Merno ставит обновления Windows. Если закрыть сейчас, часть обновлений не установится. Всё равно закрыть?",
                          "Merno", MessageBoxImage.Warning, "Закрыть", "Не закрывать")) { e.Cancel = true; return; }
        if (_busy && !Ask("Merno ещё работает. Если закрыть сейчас, дело не будет доделано. Всё равно закрыть?",
                          "Merno", MessageBoxImage.Warning, "Закрыть", "Не закрывать")) { e.Cancel = true; return; }
        App.ForceExit = true;
        Diag.ExitStep("окно закрывается (крестик)");   // «чёрный ящик» выхода — Core/Diag.cs
    }

    private void ExitFromTray()
    {
        if (_winInstalling && !Ask("Merno ставит обновления Windows. Если выйти сейчас, часть обновлений не установится. Всё равно выйти?",
                               "Merno", MessageBoxImage.Warning, "Выйти", "Не выходить")) return;
        if (_busy && !Ask("Merno ещё работает. Если выйти сейчас, дело не будет доделано. Всё равно выйти?",
                          "Merno", MessageBoxImage.Warning, "Выйти", "Не выходить")) return;
        Log.Write("Выход из Merno (меню в трее)");
        App.ForceExit = true;
        Diag.ExitStep("выход из меню в трее");
        DisposeTray();
        Application.Current.Shutdown();
    }

    // ---------------------------------------------------------------- меню значка
    private void ShowTrayMenu()
    {
        try
        {
            if (_trayMenu == null) BuildTrayMenu();
            if (_trayMenu == null) return;
            foreach (var mi in _trayBusyItems) mi.IsEnabled = !_busy;
            // своё окно на передний план — иначе меню не закроется щелчком мимо него
            var h = new WindowInteropHelper(this).EnsureHandle();
            SetForegroundWindow(h);
            _trayMenu.Placement = PlacementMode.MousePoint;
            _trayMenu.IsOpen = true;
        }
        catch (Exception ex) { Log.Warn("Меню в трее: " + ex.Message); }
    }

    private void BuildTrayMenu()
    {
        var menu = new ContextMenu();
        _trayMenu = menu;
        MenuItem Item(string text, Action click, bool busyAware)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => { menu.IsOpen = false; click(); };
            if (busyAware) _trayBusyItems.Add(mi);
            menu.Items.Add(mi);
            return mi;
        }
        var open = Item("Открыть Merno", ShowFromTray, false);
        open.FontWeight = FontWeights.SemiBold;
        menu.Items.Add(new Separator());
        Item("Очистить корзину", TrayRecycle, true);
        Item("Очистить временные файлы и кэш обновлений", TrayQuickClean, true);
        Item("Освободить память, занятую кэшем", TrayCleanRam, true);
        Item("Очистить кэш DNS", () => TrayRun("Кэш DNS", "Очищаю кэш DNS…", () =>
        {
            var (code, _) = Sh.Run(Sh.Sys32("ipconfig.exe"), "/flushdns", 30_000);
            if (code == 0) { Log.Ok("Кэш DNS очищен"); return "Кэш DNS очищен. Если сайты не открывались, попробуйте открыть их снова."; }
            Log.Warn("Не удалось очистить кэш DNS");
            return "Не получилось очистить кэш DNS. Попробуйте ещё раз или перезагрузите компьютер.";
        }, adminRequired: false), true);
        Item("Перезапустить Проводник", () => TrayRun("Проводник", "Перезапускаю Проводник…", () =>
        {
            ShellMenu.RestartExplorer();
            return "Проводник перезапущен. Открытые окна папок закрылись.";
        }, adminRequired: false), true);
        menu.Items.Add(new Separator());
        Item("Выход", ExitFromTray, false);
    }

    /// <summary>Действие из трея: в фоне (окно может быть скрыто), результат — уведомлением.</summary>
    private async void TrayRun(string title, string status, Func<string> work, bool adminRequired = false)
    {
        try
        {
            if (_busy || _externalJobActive) { EnqueueOrRunSync(title, () => TrayRun(title, status, work, adminRequired), $"tray:{title}", showBalloon: true); return; }
            if (adminRequired && !App.IsAdmin) { Elevation.Ensure(status.TrimEnd('…', ':')); return; }
            Log.Head("Трей: " + title);
            string? msg = null;
            Exception? workErr = null;
            bool started = await Busy(status, () =>
            {
                try { msg = work(); }
                catch (Exception ex) { workErr = ex; }
            }, adminRequired: adminRequired);
            if (!started) { Balloon("Merno занят. Подождите немного.", title); return; }
            if (workErr != null)
            {
                Log.Warn($"Трей ({title}): {workErr.Message}");
                Log.Skip(workErr.ToString());
                string errText = ForPerson(workErr, "Не получилось. Попробуйте ещё раз.");
                SetStatus(errText);
                Balloon(errText, title);
                return;
            }
            SetStatus(msg ?? "Готово");
            Balloon(msg ?? "Не получилось. Попробуйте ещё раз.", title);
        }
        catch (Exception ex) { Log.Warn($"Трей ({title}): {ex.Message}"); }
    }

    private void TrayRecycle()
    {
        if (_busy || _externalJobActive) { EnqueueOrRunSync("Очистка корзины", TrayRecycle, "tray:recycle", showBalloon: true); return; }
        bool confirmed = IsVisible
            ? Ask("Удалённое из корзины не вернуть. Очистить?", "Корзина", MessageBoxImage.Warning, "Очистить")
            : MessageBox.Show("Удалённое из корзины не вернуть. Очистить корзину на всех дисках?", "Корзина — Merno",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        if (!confirmed) return;

        TrayRun("Корзина", "Очищаю корзину…", () =>
        {
            var t = Cleaner.Targets().First(x => x.Recycle);
            long beforeSize = Cleaner.Measure(t);
            var outcome = Cleaner.CleanDetailed(t);
            if (outcome.Failed)
                return outcome.Message ?? "Не удалось очистить корзину.";
            long reported = outcome.Freed > 0 ? outcome.Freed : beforeSize;
            Log.Ok("Корзина очищена" + (reported > 0 ? $": {Sh.Size(reported)}" : ""));
            return reported > 0 ? $"Корзина очищена. Освобождено {Sh.Size(reported)}." : "Корзина уже пустая.";
        }, adminRequired: false);
    }

    private async Task<ElevatedResult?> RunTrayElevatedJobAsync(ElevatedJob job, string status, string title)
    {
        ElevatedResult? result = null;
        bool ran = await Busy(status, () => result = Elevation.Run(
            job,
            onStatus: msg => Dispatcher.BeginInvoke(() => SetStatus(msg, detectError: false)),
            onLog: (line, level) => Dispatcher.BeginInvoke(() => OnLog(line, level))),
            adminRequired: false);
        if (!ran) { Balloon("Merno занят. Подождите немного.", title); return null; }

        bool hidden = Visibility != Visibility.Visible || WindowState == WindowState.Minimized;
        if (result == null || !result.Ok)
        {
            string err = string.IsNullOrWhiteSpace(result?.Message)
                ? "Не удалось выполнить действие. Попробуйте ещё раз."
                : result.Message;
            SetStatus(err);
            if (hidden) Balloon(err, title);
            else Warn(err, title);
            return null;
        }
        if (!string.IsNullOrWhiteSpace(result.Message)) Log.Warn("Повышенный процесс: " + result.Message);
        return result;
    }

    private async void TrayQuickClean()
    {
        const string title = "Очистка временных файлов";
        if (_busy || _externalJobActive) { EnqueueOrRunSync(title, TrayQuickClean, "tray:quickclean", showBalloon: true); return; }
        if (App.IsAdmin) { TrayRun(title, "Очищаю временные файлы и кэш обновлений…", QuickClean, adminRequired: true); return; }
        try
        {
            var ids = Cleaner.Targets().Where(x => x.Default && !x.Recycle && !x.Dism && !x.Leftovers).Select(x => x.Id).ToList();
            var r = await RunTrayElevatedJobAsync(new ElevatedJob { Clean = ids }, "Очищаю временные файлы и кэш обновлений…", title);
            if (r == null) return;
            string msg = $"Очистка завершена. Освобождено {Sh.Size(r.Freed)}.";
            if (!string.IsNullOrWhiteSpace(r.Message)) msg = $"{msg} {r.Message}";
            SetStatus(msg);
            Balloon(msg, title);
        }
        catch (Exception ex) { Log.Warn($"Трей (Быстрая очистка): {ex.Message}"); }
    }

    private async void TrayCleanRam()
    {
        if (_busy || _externalJobActive) { EnqueueOrRunSync("Очистка ОЗУ", TrayCleanRam, "tray:cleanram", showBalloon: true); return; }
        var areas = MemoryCleaner.SanitizeAreas(_settings.RamCleanMask);
        if (App.IsAdmin)
        {
            TrayRun("Очистка памяти", "Освобождаю память, занятую кэшем…", () =>
            {
                var mr = MemoryCleaner.Clean(areas);
                Dispatcher.BeginInvoke(() =>
                {
                    if (mr.Ok) MarkRamCleanedNow(mr.FreedBytes, isAuto: false);
                    RefreshToolsRamSnapshot();
                });
                if (!mr.Ok) return mr.Error ?? "Не удалось освободить память.";
                return MemoryCleaner.FormatResultMessage(mr.FreedBytes);
            }, adminRequired: true);
            return;
        }
        try
        {
            var r = await RunTrayElevatedJobAsync(
                new ElevatedJob { CleanMemoryMask = (int)areas },
                "Освобождаю память, занятую кэшем…",
                "Очистка памяти");
            if (r == null) return;
            MarkRamCleanedNow(r.Freed, isAuto: false);
            RefreshToolsRamSnapshot();
            string msg = MemoryCleaner.FormatResultMessage(r.Freed);
            if (!string.IsNullOrWhiteSpace(r.Message)) msg = $"{msg} {r.Message}";
            SetStatus(msg);
            Balloon(msg, "Очистка памяти");
        }
        catch (Exception ex) { Log.Warn($"Трей (Очистка ОЗУ): {ex.Message}"); }
    }

    /// <summary>Безопасные пункты очистки по умолчанию — без корзины, долгой очистки компонентов Windows и остатков программ (их лучше видеть в «Очистке»).</summary>
    private static string QuickClean()
    {
        long freed = 0;
        foreach (var c in Cleaner.Targets().Where(x => x.Default && !x.Recycle && !x.Dism && !x.Leftovers))
        {
            try { freed += Math.Max(0, Cleaner.Clean(c)); }
            catch (Exception ex) { Log.Warn($"{c.Name}: {ex.Message}"); }
        }
        Log.Ok($"Быстрая очистка: освобождено {Sh.Size(freed)}");
        return $"Очистка завершена. Освобождено {Sh.Size(freed)}.";
    }

    private void ToggleAutostart(bool on)
    {
        if (_autostartGuard) return;
        if (!App.IsAdmin) { _ = ToggleAutostartElevatedAsync(on); return; }
        SetAutostart.IsEnabled = false;
        Task.Run(() => on ? Autostart.Enable() : Autostart.Disable()).ContinueWith(t =>
        {
            bool ok = !t.IsFaulted && t.Result;
            if (t.IsFaulted) Log.Warn("Автозапуск: " + t.Exception?.GetBaseException().Message);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SetAutostart.IsEnabled = true;
                if (ok) { _settings.Autostart = on; _settings.Save(); SetStatus(on ? "Merno будет запускаться вместе с компьютером" : "Автозапуск Merno выключен"); }
                else
                {
                    _autostartGuard = true; SetAutostart.IsChecked = !on; _autostartGuard = false;
                    SetStatus(on ? "Автозапуск работает только в установленной версии Merno. У копии, запущенной не из установки, его нет." : "Не удалось выключить автозапуск. Запустите Merno от администратора.");
                }
            }));
        });
    }

    private async Task ToggleAutostartElevatedAsync(bool on)
    {
        if (_busy || _externalJobActive)
        {
            EnqueueOrRun(
                on ? "Включение автозапуска" : "Отключение автозапуска",
                () => ToggleAutostartElevatedAsync(on),
                "autostart:toggle",
                onCancel: () => { _autostartGuard = true; SetAutostart.IsChecked = _settings.Autostart; _autostartGuard = false; });
            return;
        }
        SetAutostart.IsEnabled = false;
        var r = await RunElevatedJobAsync(new ElevatedJob { AutostartOn = on },
            on ? "Включаю автозапуск с правами администратора…" : "Выключаю автозапуск с правами администратора…");
        SetAutostart.IsEnabled = true;
        if (r == null || !r.Ok)
        {
            _autostartGuard = true; SetAutostart.IsChecked = _settings.Autostart; _autostartGuard = false;
            if (r != null) SetStatus(!string.IsNullOrEmpty(r.Message) ? r.Message : (on ? "Не удалось включить автозапуск." : "Не удалось выключить автозапуск."));
            return;
        }
        _settings.Autostart = on;
        _settings.Save();
        _autostartGuard = true; SetAutostart.IsChecked = on; _autostartGuard = false;
        SetStatus(on ? "Merno будет запускаться вместе с компьютером" : "Автозапуск Merno выключен");
    }
}
