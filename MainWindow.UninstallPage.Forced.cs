// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using Merno.Core;

namespace Merno;

// Forced Uninstall (Revo-style) UI helpers for the Installed Apps page.
public partial class MainWindow
{
    private async Task OfferForcedUninstallAfterFailureAsync(InstalledApp app, string? error)
    {
        if (app == null || app.System || app.AppxName != null) return;
        if (!Uninstall.ShouldOfferForcedUninstall(false, app.UninstallCmd, error)) return;

        string name = string.IsNullOrWhiteSpace(app.Name) ? "Программа" : app.Name;
        string msg = $"Обычное удаление «{name}» не завершилось.\n\n" +
                     "Запустить принудительное удаление? Merno покажет список процессов, служб, файлов, ярлыков и записей реестра перед удалением. " +
                     "Ничего не удалится без вашего подтверждения.";
        if (!Ask(msg, "Принудительное удаление", MessageBoxImage.Warning, "Показать список", "Не сейчас"))
            return;

        await RunForcedUninstallAsync(app, string.IsNullOrWhiteSpace(error) ? "Обычный деинсталлятор не сработал" : error);
    }

    private async Task RunForcedUninstallAsync(InstalledApp app, string? triggerReason = null)
    {
        if (app == null || app.System || app.AppxName != null) return;
        string name = string.IsNullOrWhiteSpace(app.Name) ? "Программа" : app.Name;

        ForcedUninstallPlan? plan = null;
        if (!await Busy($"Ищу файлы, службы и остатки «{name}»…", () => plan = Uninstall.BuildForcedUninstallPlan(app), adminRequired: false))
            return;

        if (plan == null || !plan.HasItems)
        {
            Warn($"Для «{name}» не найдено безопасных объектов для принудительного удаления.");
            return;
        }

        var (confirmed, selected) = ShowForcedUninstallPreviewDialog(plan, triggerReason);
        if (!confirmed || selected.Count == 0) return;

        string confirmText = $"Удалить выбранные элементы ({selected.Count}) для «{name}»?\n\n" +
                             "Ключи реестра перед удалением сохраняются в «Откате». " +
                             "Занятые файлы будут помечены на удаление при следующей перезагрузке Windows.";
        if (RestorePointPolicy.ShouldCreate(RestorePointOperation.ForcedUninstall))
            confirmText += "\n\n" + RestorePointPolicy.ConfirmNotice.Replace("—", "-");

        if (!Ask(confirmText, "Подтверждение удаления", MessageBoxImage.Warning, "Удалить выбранное", "Отмена"))
            return;

        var cmd = BuildForcedUninstallCommand(plan, selected);
        var job = new ElevatedJob
        {
            RestorePoint = RestorePointPolicy.ShouldCreate(RestorePointOperation.ForcedUninstall),
            ForcedUninstall = cmd
        };

        var jr = await RunElevatedJobAsync(job, $"Принудительно удаляю «{name}»…", returnOnPartialFailure: true);
        if (jr == null) return;

        InvalidateProgramCaches();

        if (jr.Reboot || jr.PendingRebootDeletes > 0)
        {
            string rebootMsg = Uninstall.RebootRequiredNotice;
            if (jr.PendingRebootDeletes > 0)
                rebootMsg += $"\nОтложено файлов на удаление после перезагрузки: {jr.PendingRebootDeletes}.";
            if (!string.IsNullOrWhiteSpace(jr.Message))
                rebootMsg += "\n\n" + jr.Message;
            Warn(rebootMsg);
            SetStatus(Uninstall.RebootRequiredNotice);
        }
        else if (!string.IsNullOrWhiteSpace(jr.Message))
        {
            Warn("Принудительное удаление завершено с замечаниями:\n" + jr.Message);
        }
        else
        {
            SetStatus($"«{name}» принудительно удалена");
        }

        await BuildUninstallAsync(force: true);
    }

    private static ForcedUninstallCommand BuildForcedUninstallCommand(ForcedUninstallPlan plan, List<ForcedUninstallItem> selected)
    {
        var cmd = new ForcedUninstallCommand
        {
            AppName = plan.AppName,
            InstallDir = plan.InstallDir
        };

        foreach (var item in selected)
        {
            switch (item.Kind)
            {
                case ForcedItemKind.Process:
                    if (int.TryParse(item.Target, out int pid) && pid > 4)
                        cmd.ProcessIds.Add(pid);
                    break;
                case ForcedItemKind.Service:
                    if (!string.IsNullOrWhiteSpace(item.Target))
                        cmd.ServiceNames.Add(item.Target);
                    break;
                case ForcedItemKind.InstallDir:
                    cmd.DeleteInstallDir = true;
                    break;
                case ForcedItemKind.UninstallRegistry:
                    cmd.UninstallHive = item.Hive;
                    cmd.UninstallPath = item.RegistryPath;
                    break;
                case ForcedItemKind.Shortcut:
                    if (!string.IsNullOrWhiteSpace(item.Target))
                        cmd.ShortcutPaths.Add(item.Target);
                    break;
                case ForcedItemKind.StartupEntry:
                    var parts = item.Target.Split('|', 5);
                    if (parts.Length == 5)
                    {
                        cmd.StartupEntries.Add(new StartupRemoveCommand
                        {
                            Kind = parts[0],
                            Hive = parts[1],
                            RunKey = parts[2],
                            Name = parts[3],
                            Command = parts[4]
                        });
                    }
                    break;
                case ForcedItemKind.ScheduledTask:
                    if (!string.IsNullOrWhiteSpace(item.Target))
                        cmd.TaskPaths.Add(item.Target);
                    break;
                case ForcedItemKind.LeftoverDir:
                    if (!string.IsNullOrWhiteSpace(item.Target))
                        cmd.LeftoverDirs.Add(item.Target);
                    break;
                case ForcedItemKind.LeftoverRegistry:
                    if (!string.IsNullOrWhiteSpace(item.Hive) && !string.IsNullOrWhiteSpace(item.RegistryPath))
                    {
                        cmd.LeftoverRegistry.Add(new ForcedUninstallRegistryTarget
                        {
                            Hive = item.Hive,
                            Path = item.RegistryPath,
                            ValueName = item.RegistryValueName
                        });
                    }
                    break;
            }
        }

        return cmd;
    }

    private (bool Confirmed, List<ForcedUninstallItem> Selected) ShowForcedUninstallPreviewDialog(ForcedUninstallPlan plan, string? triggerReason)
    {
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        root.Children.Add(new TextBlock
        {
            Text = $"Принудительное удаление: {plan.AppName}",
            Style = (Style)FindResource("H2"),
            FontSize = 18,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });

        var introLines = new List<string>();
        if (!string.IsNullOrWhiteSpace(triggerReason))
            introLines.Add($"Причина: {triggerReason}.");
        string sizePart = plan.TotalBytes > 0 ? $" (примерно {Uninstall.Size(plan.TotalBytes)})" : "";
        introLines.Add($"Найдено объектов: {plan.Items.Count}{sizePart}. Точные совпадения отмечены заранее, похожие оставлены снятыми для ручной проверки.");
        introLines.Add("Перед удалением ключей реестра Merno сохранит резервную копию в «Откате».");

        root.Children.Add(new TextBlock
        {
            Text = string.Join(" ", introLines),
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var listPanel = new StackPanel();
        var checks = new List<(ForcedUninstallItem Item, CheckBox Check)>();

        var groups = new (ForcedItemKind Kind, string Title)[]
        {
            (ForcedItemKind.Process, "ПРОЦЕССЫ"),
            (ForcedItemKind.Service, "СЛУЖБЫ ПРОГРАММЫ (НЕ СИСТЕМНЫЕ)"),
            (ForcedItemKind.InstallDir, "ПАПКА ПРОГРАММЫ"),
            (ForcedItemKind.UninstallRegistry, "ЗАПИСЬ УДАЛЕНИЯ В РЕЕСТРЕ"),
            (ForcedItemKind.Shortcut, "ЯРЛЫКИ"),
            (ForcedItemKind.StartupEntry, "АВТОЗАГРУЗКА"),
            (ForcedItemKind.ScheduledTask, "ЗАДАЧИ ПЛАНИРОВЩИКА"),
            (ForcedItemKind.LeftoverDir, "ОСТАТКИ В APPDATA / PROGRAMDATA"),
            (ForcedItemKind.LeftoverRegistry, "ОСТАТКИ В РЕЕСТРЕ")
        };

        bool first = true;
        foreach (var (kind, title) in groups)
        {
            var items = plan.Items.Where(i => i.Kind == kind).ToList();
            if (items.Count == 0) continue;

            listPanel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                Margin = new Thickness(0, first ? 2 : 12, 0, 6)
            });
            first = false;

            foreach (var item in items)
            {
                string label = item.DisplayName;
                if (item.Bytes > 0) label += $" ({Uninstall.Size(item.Bytes)})";
                if (item.MatchKind == ForcedMatchKind.Ambiguous) label += " [проверьте вручную]";
                else if (!string.IsNullOrWhiteSpace(item.Detail) && !string.Equals(item.Detail, item.DisplayName, StringComparison.OrdinalIgnoreCase))
                    label += $" ({item.Detail})";

                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = item.SelectedByDefault,
                    Margin = new Thickness(0, 3, 0, 3),
                    Content = new TextBlock
                    {
                        Text = label,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = item.MatchKind == ForcedMatchKind.Ambiguous ? B("Sub") : B("Text"),
                        FontSize = 13
                    }
                };
                checks.Add((item, cb));
                listPanel.Children.Add(cb);
            }
        }

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = 400,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = listPanel
        });

        var actions = new DockPanel { Margin = new Thickness(0, 18, 0, 0) };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var selectAllBtn = new Button { Content = "Выбрать всё", Style = (Style)FindResource("Outline"), MinWidth = 96 };
        var clearAmbiguousBtn = new Button { Content = "Только точные", Style = (Style)FindResource("Outline"), MinWidth = 108, Margin = new Thickness(8, 0, 0, 0) };
        leftBtns.Children.Add(selectAllBtn);
        leftBtns.Children.Add(clearAmbiguousBtn);
        DockPanel.SetDock(leftBtns, Dock.Left);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button { Content = "Отмена", Style = (Style)FindResource("Outline"), MinWidth = 96, IsCancel = true };
        var okBtn = new Button { Content = "Удалить выбранное", Style = (Style)FindResource("Primary"), MinWidth = 148, Margin = new Thickness(8, 0, 0, 0) };
        rightBtns.Children.Add(cancelBtn);
        rightBtns.Children.Add(okBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);

        actions.Children.Add(leftBtns);
        actions.Children.Add(rightBtns);
        root.Children.Add(actions);

        var win = new Window
        {
            Title = "Принудительное удаление",
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 640,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = B("Bg"),
            Foreground = B("Text"),
            FontFamily = FontFamily,
            FontSize = 14,
            Content = root
        };
        if (IsLoaded && IsVisible) win.Owner = this; else win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        win.SourceInitialized += (_, _) => DarkTitleBar(win);

        selectAllBtn.Click += (_, _) => { foreach (var (_, c) in checks) c.IsChecked = true; };
        clearAmbiguousBtn.Click += (_, _) => { foreach (var (it, c) in checks) c.IsChecked = it.SelectedByDefault; };
        okBtn.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => cancelBtn.Focus();

        bool ok = false;
        try { ok = win.ShowDialog() == true; }
        catch (Exception ex) { Log.Warn("Диалог принудительного удаления: " + ex.Message); return (false, new()); }
        if (!ok) return (false, new());

        return (true, checks.Where(x => x.Check.IsChecked == true).Select(x => x.Item).ToList());
    }
}
