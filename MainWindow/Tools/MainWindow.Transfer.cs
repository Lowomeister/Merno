// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using Merno.Core;

namespace Merno;

// «Перенос на другой компьютер»: настройки, программы и скрытые пункты меню — в один файл
public partial class MainWindow
{
    private void InitTransfer()
    {
        // плоская секция в правом инспекторе на вкладке «Настройки» (без внешней карточки)
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = "ПЕРЕНОС НА ДРУГОЙ КОМПЬЮТЕР",
            Style = (Style)FindResource("RailSecTitle"),
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        });
        sp.Children.Add(new TextBlock
        {
            Text = Typo.Nbsp("Сохрани настройки и список программ в один файл. Открой его в Merno на новом компьютере."),
            Style = (Style)FindResource("SubText")
        });
        var save = new Button { Content = "Сохранить в файл", Style = (Style)FindResource("Outline"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(14, 8, 14, 8) };
        var load = new Button { Content = "Загрузить из файла", Style = (Style)FindResource("Ghost"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0) };
        save.Click += (_, _) => Fire(ExportTransferAsync, "Перенос");
        load.Click += (_, _) => Fire(ImportTransferAsync, "Перенос");
        _actionButtons.Add(save); _actionButtons.Add(load);
        sp.Children.Add(save); sp.Children.Add(load);

        sp.Children.Add(new Border { Style = (Style)FindResource("RailDivider"), Margin = new Thickness(0, 16, 0, 16) });
        sp.Children.Add(new TextBlock
        {
            Text = "СВОЙ НАБОР НАСТРОЕК МАСТЕРА",
            Style = (Style)FindResource("RailSecTitle"),
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        });
        sp.Children.Add(new TextBlock
        {
            Text = Typo.Nbsp("Сохрани свой набор настроек из мастера в файл или загрузи сохранённый набор."),
            Style = (Style)FindResource("SubText")
        });
        var savePreset = new Button { Content = "Сохранить набор в файл", Style = (Style)FindResource("Outline"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(14, 8, 14, 8) };
        var loadPreset = new Button { Content = "Загрузить набор из файла", Style = (Style)FindResource("Ghost"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0) };
        savePreset.Click += (_, _) => ExportFirstRunPresetDialog(fromWizard: _frBuilt && _frView == FrView.Wizard);
        loadPreset.Click += (_, _) => Fire(() => ImportFirstRunPresetDialogAsync(navigateToWizard: true), "Свой набор настроек");
        _actionButtons.Add(savePreset); _actionButtons.Add(loadPreset);
        sp.Children.Add(savePreset); sp.Children.Add(loadPreset);

        RowTransfer.Child = sp;
    }

    private async Task ExportTransferAsync()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = Transfer.Filter, FileName = $"Перенос настроек Merno {DateTime.Now:dd.MM.yyyy}.merno" };
        if (dlg.ShowDialog(this) != true) return;
        TransferData? d = null; string? err = null;
        var tweaks = _tweaks.ToList();
        if (!await Busy("Сохраняю настройки…", () =>
        {
            try { d = Transfer.Collect(_ctx, tweaks); Transfer.Save(dlg.FileName, d); }
            catch (Exception ex) { err = ex.GetType().Name; }
        })) return;
        if (err != null || d == null) { if (err != null) Log.Warn("Перенос, сохранение: " + err); Warn("Не удалось сохранить файл переноса. Выбери другую папку."); return; }
        Log.Ok("Файл переноса сохранён");
        Info($"Сохранено. Настроек: {d.appliedTweaks.Count}, программ: {d.installedCatalogApps.Count}, пунктов меню: {d.hiddenContextMenu.Count}.\n\n" +
             "Скопируй файл на новый компьютер и нажми там «Загрузить из файла».\n\n" +
             "Не переносятся: оформление (тема и значок), лимит скорости, автозагрузка Merno и свои панели «Быстрого доступа», их нужно настроить отдельно.");
    }

    private async Task ImportTransferAsync()
    {
        if (ShouldEnqueue) { EnqueueOrRun("Загрузка настроек из файла", ImportTransferAsync, "transfer:import"); return; }
        if (_ctx.S == null) { SetStatus("Подожди пару секунд, Merno ещё загружается"); return; }
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Transfer.Filter };
        if (dlg.ShowDialog(this) != true) return;
        TransferPlan? plan = null;
        var catalog = _tweaks.ToList();
        string path = dlg.FileName;
        if (!await Busy("Проверяю файл переноса…", () =>
        {
            try
            {
                plan = Transfer.Plan(Transfer.Load(path), _ctx, catalog, Apps.Load(),
                    items => Apps.Installed(items), () => ShellMenu.Scan());
            }
            catch (Exception ex) { Log.Warn("Чтение файла переноса: " + ex.GetType().Name); }
        })) return;
        if (plan == null) { Warn("Не удалось проверить набор. Убедись, что файл совместим с Merno."); return; }

        var (tweaks, apps, menu) = plan;
        if (tweaks.Count + apps.Count + menu.Count == 0) { Info("В файле нет доступных изменений для этого компьютера."); return; }
        bool needsRp = RestorePointPolicy.ShouldCreate(RestorePointOperation.TransferImport);
        var lines = plan.Actions.ToList();
        var preview = string.Join("\n", lines.Select(line => "• " + line));
        if (menu.Count > 0) preview += "\n\nПосле скрытия пунктов меню Проводник перезапустится. Сначала заверши копирование файлов.";
        if (tweaks.Any(t => t.Reboot)) preview += "\nМожет потребоваться перезагрузка.";
        if (needsRp) preview += "\nПеред переносом можно будет создать точку восстановления.";
        if (!Ask(preview, "Перенос", MessageBoxImage.Warning, "Перенести")) return;

        if (needsRp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync("Импорт настроек переноса", askUser: true);
            if (!proceed) return;
        }

        int tOk = 0, hidden = 0, menuFail = 0; var aOk = new List<string>(); var aFail = new List<string>(); bool noWinget = false;
        int step = 0, processed = 0;
        QueueStart("Перенос", lines);
        var stop = QueueStopToken;
        bool BeginStep(out int index)
        {
            index = step;
            if (stop.IsCancellationRequested) return false;
            Dispatcher.Invoke(() => SetStatus($"{step + 1} из {lines.Count}: {lines[step]}"));
            if (stop.IsCancellationRequested) return false;
            step++;
            QueueSet(index, QState.Now);
            return true;
        }
        bool ran = await Busy("Переношу настройки…", () =>
        {
            Log.Head("Перенос с другого компьютера");
            if (tweaks.Count > 0)
            {
                using var backupSession = Backup.Session();
                try
                {
                    foreach (var t in tweaks)
                    {
                        if (!BeginStep(out int index)) break;
                        try
                        {
                            if (t.IsApplied(_ctx))
                            {
                                QueueSet(index, QState.Skipped, "Уже применено");
                            }
                            else
                            {
                                t.Apply(_ctx);
                                tOk++;
                                QueueSet(index, QState.Done);
                            }
                            processed++;
                        }
                        catch (Exception ex)
                        {
                            processed++;
                            Log.Warn($"Перенос, настройка {t.Id}: {ex.GetType().Name}");
                            QueueSet(index, QState.Fail, "Не удалось применить");
                        }
                    }
                }
                finally
                {
                    Backup.Save();
                    _ctx.RefreshAppx();
                }
            }
            if (apps.Count > 0 && !stop.IsCancellationRequested)
            {
                noWinget = !Apps.WingetAvailable();
                if (stop.IsCancellationRequested) return;
                var inst = Apps.Installed(apps);
                foreach (var a in apps)
                {
                    if (!BeginStep(out int index)) break;
                    if (inst.Contains(a.name)) { processed++; QueueSet(index, QState.Skipped, "Уже установлено"); continue; }
                    if (noWinget) { processed++; aFail.Add(a.name); QueueSet(index, QState.Fail, "Нет установщика программ"); continue; }
                    try
                    {
                        var (ok, message) = Apps.Install(a, stop);
                        (ok ? aOk : aFail).Add(a.name);
                        processed++;
                        QueueSet(index, ok ? QState.Done : QState.Fail, ok ? null : message);
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        QueueSet(index, QState.Cancelled);
                        break;
                    }
                    catch (Exception ex)
                    {
                        processed++;
                        aFail.Add(a.name);
                        Log.Warn($"Перенос, установка {a.name}: {ex.GetType().Name}");
                        QueueSet(index, QState.Fail, "Не получилось установить");
                    }
                }
            }
            foreach (var it in menu)
            {
                if (!BeginStep(out int index)) break;
                try
                {
                    var (ok, _) = ShellMenu.SetHidden(it, true);
                    if (ok) hidden++; else menuFail++;
                    processed++;
                    QueueSet(index, ok ? QState.Done : QState.Fail);
                }
                catch (Exception ex)
                {
                    processed++;
                    menuFail++;
                    Log.Warn("Перенос, контекстное меню: " + ex.GetType().Name);
                    QueueSet(index, QState.Fail);
                }
            }
            if (hidden > 0 && !stop.IsCancellationRequested) ShellMenu.RestartExplorer();
        });
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        QueueFinish();
        if (!ran) return;

        bool stopped = stop.IsCancellationRequested;
        var msg = (stopped ? $"Перенос остановлен. Обработано {processed} из {lines.Count}.\n" : "") +
                  $"Применено настроек: {tOk} из {tweaks.Count}.\n" +
                  (noWinget ? "Программы не установлены. Скачай «Установщик приложения» из Microsoft Store.\n" : $"Установлено программ: {aOk.Count}." + (aFail.Count > 0 ? " Не удалось: " + string.Join(", ", aFail) + "." : "") + "\n") +
                  $"Скрыто пунктов меню: {hidden}." + (menuFail > 0 ? $" Не удалось скрыть: {menuFail}." : "") +
                  (hidden > 0 && stopped ? "\nЧтобы меню обновилось, перезапусти Проводник." : "") +
                  (tOk > 0 && tweaks.Any(t => t.Reboot) ? "\nМожет потребоваться перезагрузка компьютера." : "");
        if (stopped || tOk != tweaks.Count || aFail.Count > 0 || menuFail > 0) Warn(msg, "Перенос"); else Info(msg, "Перенос");
        _appsBuilt = false;
        await BuildTweaksAsync();
        if (_tweakCoordinator.IsDisposed) return;
        UpdatePlan();
    }
}
