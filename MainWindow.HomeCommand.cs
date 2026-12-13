// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using Merno.Core;

namespace Merno;

// Новая «Главная»: Быстрые действия (с таймером выключения) и полноразмерный правый инспектор.
public partial class MainWindow
{
    private int _shutdownMinutes;

    private void InitHomeCommand()
    {
        QaRecycle.Click += (_, _) =>
        {
            var bin = _clean.FirstOrDefault(c => c.Recycle);
            if (bin != null) Fire(() => CleanSelectedAsync(bin), "Корзина");
        };
        QaExplorer.Click += (_, _) => Fire(async () =>
        {
            if (await Busy("Перезапускаю Проводник…", ShellMenu.RestartExplorer, adminRequired: false))
                SetStatus("Проводник перезапущен");
        }, "Проводник");
        QaDns.Click += (_, _) => Fire(async () =>
        {
            int code = -1;
            if (await Busy("Сбрасываю кэш DNS…", () => code = Sh.Run(Sh.Sys32("ipconfig.exe"), "/flushdns", 30_000).Code, adminRequired: false))
                SetStatus(code == 0 ? "Кэш DNS очищен" : "Не получилось сбросить кэш DNS");
        }, "Кэш DNS");
        QaDisk.Click += (_, _) =>
        {
            NavClean.IsChecked = true;
            Fire(AnalyzeDiskAsync, "Анализ диска");
        };
        QaShutdown.Click += (_, _) => OpenShutdownTimerMenu();
        QaTools.Click += (_, _) => NavTools.IsChecked = true;
        foreach (var rb in new[] { ProfRec, ProfGame, ProfMin })
            rb.Checked += (_, _) => UpdateHomeProfDesc();
        UpdateHomeProfDesc();
        QaGrid.SizeChanged += (_, e) =>
        {
            int cols = e.NewSize.Width < 560 ? 2 : 3;
            if (QaGrid.Columns != cols) QaGrid.Columns = cols;
        };
        HomeRootGrid.SizeChanged += (_, e) =>
        {
            double rightW = e.NewSize.Width < 1050 ? 310 : 370;
            if (Math.Abs(HomeRightCol.Width.Value - rightW) > 1) HomeRightCol.Width = new GridLength(rightW);
        };
        NarrowRow(HomeProfSeg, textMin: 180);
        NarrowRow(HomeGoButtons, textMin: 220);

        Loaded += (_, _) => _ = RefreshHomeInspectorAsync();
    }

    private void OpenShutdownTimerMenu()
    {
        var menu = new ContextMenu();
        void AddOpt(string label, int minutes)
        {
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) => SetShutdownTimer(minutes);
            menu.Items.Add(mi);
        }
        AddOpt("Через 30 минут", 30);
        AddOpt("Через 1 час", 60);
        AddOpt("Через 2 часа", 120);
        if (_shutdownMinutes > 0)
        {
            menu.Items.Add(new Separator());
            AddOpt("Отменить таймер", 0);
        }
        menu.PlacementTarget = QaShutdown;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void SetShutdownTimer(int minutes)
    {
        if (minutes <= 0)
        {
            var (code, _) = Sh.Run(Sh.Sys32("shutdown.exe"), "/a", 10_000, quiet: true);
            _shutdownMinutes = 0;
            QaShutdownSub.Text = "Выкл";
            QaShutdownSub.Foreground = B("Sub");
            SetStatus(code == 0 ? "Таймер выключения отменён" : "Активного таймера выключения нет");
            return;
        }
        Sh.Run(Sh.Sys32("shutdown.exe"), "/a", 10_000, quiet: true);
        int seconds = minutes * 60;
        var (rc, _) = Sh.Run(Sh.Sys32("shutdown.exe"), $"/s /t {seconds}", 10_000);
        if (rc == 0)
        {
            _shutdownMinutes = minutes;
            QaShutdownSub.Text = minutes < 60 ? $"Через {minutes} мин" : $"Через {minutes / 60} ч";
            QaShutdownSub.Foreground = B("Accent");
            SetStatus($"Компьютер выключится через {(minutes < 60 ? $"{minutes} мин" : $"{minutes / 60} ч")}");
            Log.Ok("Таймер выключения: " + QaShutdownSub.Text);
        }
        else
        {
            SetStatus("Не удалось поставить таймер выключения");
        }
    }

    private void UpdateHomeProfDesc()
    {
        if (HomeProfDesc == null) return;
        HomeProfDesc.Text = ProfGame.IsChecked == true
            ? "Рекомендуемый + игровой режим, приоритет игр и меньше задержек."
            : ProfMin.IsChecked == true
                ? "Только самое безопасное: телеметрия, реклама и фоновый мусор."
                : "Убирает телеметрию, рекламу и лишние фоновые задачи. Подходит почти всем.";
    }

    private void UpdateHomeQuickStats()
    {
        if (QaRecycleSub != null)
            QaRecycleSub.Text = _adviceRecycle > 0 ? $"{Sh.Size(_adviceRecycle)} (Очистить)" : "Очистить";
    }

    private async Task RefreshHomeInspectorAsync()
    {
        if (HomeDisksList == null || HomeStatusList == null) return;
        try
        {
            var drives = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
                .ToList();
            string sysRoot = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";

            TempsResult? temps = null;
            (bool? Active, string Text) act = (null, "");
            (bool Found, string Name, DateTime When) rp = default;
            long binSize = 0;

            await Task.Run(() =>
            {
                Parallel.Invoke(
                    () => { try { temps = Temps.Read(gpu: true, disks: true); } catch { } },
                    () => { try { act = WinUpdate.Activation(); } catch { } },
                    () => { try { rp = Backup.LastRestorePoint(); } catch { } },
                    () =>
                    {
                        var bin = _clean.FirstOrDefault(c => c.Recycle);
                        if (bin != null) try { binSize = Cleaner.Measure(bin); } catch { }
                    });
            });

            if (_adviceRecycle <= 0 && binSize > 0) _adviceRecycle = binSize;
            UpdateHomeQuickStats();

            RenderHomeDisks(drives, sysRoot, temps);
            RenderHomeStatus(temps, act, rp);
        }
        catch (Exception ex) { Log.Skip("Инспектор Главной: " + ex.Message); }
    }

    private void RenderHomeDisks(List<DriveInfo> drives, string sysRoot, TempsResult? temps)
    {
        HomeDisksList.Children.Clear();
        var diskReadings = temps?.Items.Where(i => !i.Gpu).ToList() ?? new List<TempReading>();
        int idx = 0;
        foreach (var d in drives.Take(4))
        {
            bool isSys = string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase);
            string letter = d.Name.TrimEnd('\\');
            string label = isSys ? $"Диск {letter} (Система)" : string.IsNullOrWhiteSpace(d.VolumeLabel) ? $"Диск {letter}" : $"Диск {letter} ({d.VolumeLabel})";
            double usedRatio = Math.Clamp(1.0 - (d.AvailableFreeSpace / (double)d.TotalSize), 0.02, 1.0);

            var box = new StackPanel { Margin = new Thickness(0, 0, 0, idx == drives.Count - 1 ? 0 : 14), Cursor = System.Windows.Input.Cursors.Hand };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var freeTb = new TextBlock
            {
                Text = $"{Sh.Size(d.AvailableFreeSpace)} свободно",
                FontSize = 12,
                FontFamily = new FontFamily("Consolas, Segoe UI"),
                Foreground = B("Text"),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(freeTb, Dock.Right);
            var titleTb = new TextBlock
            {
                Text = label,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            head.Children.Add(freeTb);
            head.Children.Add(titleTb);
            box.Children.Add(head);

            var barGrid = new Grid { Height = 4, Margin = new Thickness(0, 0, 0, 6) };
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(usedRatio, GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1.0 - usedRatio), GridUnitType.Star) });
            var track = new Border { Background = B("Line"), CornerRadius = new CornerRadius(2) };
            Grid.SetColumnSpan(track, 2);
            var fill = new Border { Background = usedRatio > 0.9 ? B("Warn") : B("Accent"), CornerRadius = new CornerRadius(2) };
            barGrid.Children.Add(track);
            barGrid.Children.Add(fill);
            box.Children.Add(barGrid);

            var reading = idx < diskReadings.Count ? diskReadings[idx] : null;
            if (reading != null)
            {
                var parts = new List<string> { reading.Name ?? "Диск" };
                if (reading.C.HasValue) parts.Add($"{reading.C} °C");
                if (!string.IsNullOrWhiteSpace(reading.Extra)) parts.Add(reading.Extra);
                box.Children.Add(new TextBlock
                {
                    Text = string.Join(" · ", parts),
                    FontSize = 11.5,
                    FontFamily = new FontFamily("Consolas, Segoe UI"),
                    Foreground = B("Sub"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            else
            {
                box.Children.Add(new TextBlock
                {
                    Text = $"Всего {Sh.Size(d.TotalSize)}",
                    FontSize = 11.5,
                    FontFamily = new FontFamily("Consolas, Segoe UI"),
                    Foreground = B("Sub")
                });
            }

            box.MouseLeftButtonUp += (_, _) => { NavClean.IsChecked = true; Fire(AnalyzeDiskAsync, "Анализ диска"); };
            HomeDisksList.Children.Add(box);
            idx++;
        }
    }

    private void RenderHomeStatus(TempsResult? temps, (bool? Active, string Text) act, (bool Found, string Name, DateTime When) rp)
    {
        HomeStatusList.Children.Clear();
        void AddRow(string key, string value, Brush? dotBrush = null, Action? onClick = null)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            if (onClick != null) { dp.Cursor = System.Windows.Input.Cursors.Hand; dp.MouseLeftButtonUp += (_, _) => onClick(); }
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (dotBrush != null)
                right.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = dotBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
            right.Children.Add(new TextBlock
            {
                Text = value,
                FontSize = 12.5,
                Foreground = B("Text"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 185
            });
            DockPanel.SetDock(right, Dock.Right);
            dp.Children.Add(right);
            dp.Children.Add(new TextBlock { Text = key, FontSize = 12.5, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center });
            HomeStatusList.Children.Add(dp);
        }

        var gpu = temps?.Items.FirstOrDefault(i => i.Gpu);
        if (gpu != null)
            AddRow("Видеокарта", gpu.C.HasValue ? $"{gpu.Name ?? "GPU"} · {gpu.C} °C" : (gpu.Name ?? "GPU"), onClick: () => HomeTabPc.IsChecked = true);
        else if (!string.IsNullOrWhiteSpace(_ctx.S?.Gpu))
            AddRow("Видеокарта", _ctx.S.Gpu, onClick: () => HomeTabPc.IsChecked = true);

        bool drvBad = _health.TryGetValue("drivers", out var dh) && dh.Sev >= 2;
        AddRow("Драйверы", drvBad ? "Есть проблема" : "В порядке", drvBad ? B("Bad") : B("Ok"), () => NavDrivers.IsChecked = true);

        string winVal = act.Active == true ? "Активирована" : act.Active == false ? "Не активирована" : "Неизвестно";
        AddRow("Windows", winVal, act.Active == true ? B("Ok") : act.Active == false ? B("Warn") : B("Sub"), () => NavUpdates.IsChecked = true);

        int startupCount = _startup.Count(x => x.Enabled);
        if (startupCount > 0)
            AddRow("Автозагрузка", $"{startupCount} {Plural(startupCount, "программа", "программы", "программ")} ›", onClick: () => NavStartup.IsChecked = true);

        string rpVal = rp.Found
            ? (rp.When.Date == DateTime.Today ? $"Сегодня, {rp.When:HH:mm}" : rp.When.Date == DateTime.Today.AddDays(-1) ? $"Вчера, {rp.When:HH:mm}" : rp.When.ToString("dd.MM, HH:mm"))
            : "Нет";
        AddRow("Точка восстановления", rpVal, onClick: () => NavRollback.IsChecked = true);
    }
}
