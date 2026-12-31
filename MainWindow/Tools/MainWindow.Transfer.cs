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
        savePreset.Click += (_, _) => ExportFirstRunPresetDialog();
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
            catch (Exception ex) { err = ex.ToString(); }
        })) return;
        if (err != null || d == null) { if (err != null) Log.Warn("Перенос, сохранение: " + err); Warn("Не удалось сохранить файл переноса. Выбери другую папку."); return; }
        Log.Ok("Файл переноса сохранён: " + System.IO.Path.GetFileName(dlg.FileName));
        Info($"Сохранено. Настроек: {d.appliedTweaks.Count}, программ: {d.installedCatalogApps.Count}, пунктов меню: {d.hiddenContextMenu.Count}.\n\n" +
             "Скопируй файл на новый компьютер и нажми там «Загрузить из файла».\n\n" +
             "Не переносятся: оформление (тема и значок), лимит скорости, автозагрузка Merno и свои панели «Быстрого доступа», их нужно настроить отдельно.");
    }

    private async Task ImportTransferAsync()
    {
        if (_busy) { EnqueueOrRun("Загрузка настроек из файла", ImportTransferAsync, "transfer:import"); return; }
        if (_ctx.S == null) { SetStatus("Подожди пару секунд, Merno ещё загружается"); return; }
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = Transfer.Filter };
        if (dlg.ShowDialog(this) != true) return;
        TransferData d;
        try { d = Transfer.Load(dlg.FileName); }
        catch (Exception ex) { Log.Warn("Перенос, чтение: " + ex.Message); Warn("Не удалось прочитать файл. Возможно, это не файл переноса Merno."); return; }
        if (d == null) { Warn("Файл пустой или испорчен. Сохрани его заново."); return; }

        var ids = (d.appliedTweaks ?? new()).ToHashSet();
        // рискованное и необратимое (удаление приложений, Edge, OneDrive) при переносе не применяем
        var (tweaks, skipped) = Transfer.SelectImportTweaks(d, _tweaks, _ctx.S);
        var names = (d.installedCatalogApps ?? new()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var apps = Apps.Load().Where(a => a.tab == null && names.Contains(a.name) && !string.IsNullOrEmpty(a.winget) && !Apps.IsYandex(a.name) && !Apps.IsYandex(a.winget)).ToList();
        var menu = (d.hiddenContextMenu ?? new()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (tweaks.Count + apps.Count + menu.Count == 0) { Info("В файле нет ничего, что можно применить на этом компьютере."); return; }
        bool needsRp = RestorePointPolicy.ShouldCreate(RestorePointOperation.TransferImport);
        if (!Ask($"Файл переноса от {d.date:dd.MM.yyyy}.\n\n" +
                 $"• Настроек: {tweaks.Count}" + (ids.Count - skipped > tweaks.Count ? $" (ещё {ids.Count - skipped - tweaks.Count} не подходят этому компьютеру)" : "") + "\n" +
                 (skipped > 0 ? $"• Пропущено рискованных: {skipped}\n" : "") +
                 $"• Программ: {apps.Count} (установленные будут пропущены)\n" +
                 $"• Скрыть пунктов меню: {menu.Count}\n" +
                 "\nОформление, лимит скорости, автозагрузка Merno и свои панели «Быстрого доступа» не переносятся, их нужно настроить отдельно.\n\n" +
                 "Продолжить?",
                 "Перенос", MessageBoxImage.Question, "Перенести")) return;

        if (needsRp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync("Импорт настроек переноса", askUser: true);
            if (!proceed) return;
        }

        int total = tweaks.Count + apps.Count + (menu.Count > 0 ? 1 : 0), step = 0;
        void Step(string text) { step++; Dispatcher.Invoke(() => SetStatus($"{step} из {total}: {text}")); }
        // полоска внизу: настройки одним пунктом, программы по одной, меню
        var qn = new List<string>();
        if (tweaks.Count > 0) qn.Add($"Настройки Windows ({tweaks.Count})");
        qn.AddRange(apps.Select(a => a.name));
        if (menu.Count > 0) qn.Add("Контекстное меню");

        QueueStart("Перенос", qn, canStop: total > 1);
        var stopToken = QueueStopToken;
        var ops = new TransferRunOps
        {
            BeginBackupSession = Backup.Session,
            SaveBackup = Backup.Save,
            RefreshAppx = () => _ctx.RefreshAppx(),
            IsTweakApplied = t => t.IsApplied(_ctx),
            ApplyTweak = t => t.Apply(_ctx),
            WingetAvailable = Apps.WingetAvailable,
            InstalledApps = list => Apps.Installed(list),
            InstallApp = a => Apps.Install(a),
            ScanMenu = () => ShellMenu.Scan(),
            SetMenuHidden = ShellMenu.SetHidden,
            RestartExplorer = ShellMenu.RestartExplorer,
            OnStep = Step,
            OnQueue = (index, state, note) => QueueSet(index, state switch
            {
                FirstRunQueueState.Now => QState.Now,
                FirstRunQueueState.Done => QState.Done,
                FirstRunQueueState.Stopped => QState.Stopped,
                FirstRunQueueState.Wait => QState.Wait,
                _ => QState.Fail
            }, string.IsNullOrEmpty(note) ? null : note),
            LogHead = Log.Head,
            LogOk = Log.Ok,
            LogWarn = Log.Warn,
            FormatError = (ex, fallback) => ForPerson(ex, fallback)
        };

        TransferRunResult? res = null;
        bool ran = await Busy("Переношу настройки…", () =>
        {
            res = Transfer.RunImport(tweaks, apps, menu, ops, stopToken);
        });
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        QueueFinish();
        if (!ran || res == null) return;

        var lines = new List<string>();
        if (res.Stopped) lines.Add(res.SummaryMessage + ".");
        string tweaksLine = $"Применено настроек: {res.TweaksApplied} из {tweaks.Count}"
            + (res.TweaksSkipped > 0 ? $" (уже включены: {res.TweaksSkipped})" : "")
            + (res.TweaksFailed > 0 ? $" (ошибок: {res.TweaksFailed})" : "") + ".";
        lines.Add(tweaksLine);
        if (res.NoWinget)
            lines.Add("Программы не установлены. Скачай «Установщик приложения» из Microsoft Store.");
        else
            lines.Add($"Установлено программ: {res.AppsInstalled.Count}." + (res.AppsFailed.Count > 0 ? " Не удалось: " + string.Join(", ", res.AppsFailed) + "." : ""));
        lines.Add($"Скрыто пунктов меню: {res.MenuHidden}." + (res.MenuFailed > 0 ? $" Не удалось скрыть: {res.MenuFailed}." : ""));
        if (res.NeedsReboot)
            lines.Add("\nПерезагрузи компьютер, чтобы всё заработало.");

        string msg = string.Join("\n", lines);
        if (res.Stopped) SetStatus(res.SummaryMessage);
        if (res.Stopped || res.TweaksFailed > 0 || res.AppsFailed.Count > 0 || res.MenuFailed > 0)
            Warn(msg, "Перенос");
        else
            Info(msg, "Перенос");
        _appsBuilt = false;
        await BuildTweaksAsync();
        UpdatePlan();
    }
}
