// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// «Драйверы»: дашборд железа (Concept A) — витрина GPU, 2-колоночный блок «Звук | Плата и периферия»,
// плитки программ производителей с floating dock и отдельная вкладка oem.inf в опытном режиме.
public partial class MainWindow
{
    private bool _drvBuilt, _drvSearching, _drvTabsWired;
    private int _drvGen;
    private List<DriverInfo> _drvOemCache = new();
    private List<DriverPackageStatus> _drvOemStatuses = new();
    private readonly HashSet<string> _drvOemSelected = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _drvOemChecks = new(StringComparer.OrdinalIgnoreCase);
    private string _drvOemQuery = "";
    private StackPanel? _drvOemList;
    private TextBlock? _drvOemEmpty, _drvOemSelInfo;
    private Button? _drvOemClearSelBtn, _drvOemBackupBtn, _drvOemDeleteSelBtn;

    private static SolidColorBrush AlphaBrush(Color c, byte alpha)
    {
        var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private void WireDrvTabs()
    {
        if (_drvTabsWired) return;
        _drvTabsWired = true;
        void SyncSubView()
        {
            if (DrvTabDrv.IsChecked != true) return;
            bool oem = DrvViewOem.IsChecked == true && DrvViewTabs.Visibility == Visibility.Visible;
            DrvScroll.Visibility = oem ? Visibility.Collapsed : Visibility.Visible;
            DrvOemScroll.Visibility = oem ? Visibility.Visible : Visibility.Collapsed;
            UpdateGroupBar(_drvGrp);
        }
        DrvViewMain.Checked += (_, _) => SyncSubView();
        DrvViewOem.Checked += (_, _) => SyncSubView();
    }

    private Border DrvIconBadge(string glyph, double boxSize = 34, double fontSize = 14, Brush? fg = null) => new()
    {
        Width = boxSize,
        Height = boxSize,
        CornerRadius = new CornerRadius(boxSize >= 40 ? 8 : 6),
        Background = B("Surface2"),
        BorderBrush = B("Line"),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = fontSize,
            Foreground = fg ?? B("Accent"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private DockPanel DrvSectionHeader(string title, string? rightMeta = null, bool first = false)
    {
        var dp = new DockPanel { Margin = new Thickness(2, first ? 0 : 18, 2, 8) };
        if (!string.IsNullOrEmpty(rightMeta))
        {
            var meta = new TextBlock
            {
                Text = rightMeta,
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(meta, Dock.Right);
            dp.Children.Add(meta);
        }
        dp.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        });
        return dp;
    }

    /// <summary>Alert-баннер проблемных устройств наверху страницы (показывается только при наличии проблем).</summary>
    private Border BuildProblemsBanner(List<DeviceProblem> problems)
    {
        var warnColor = (B("Warn") as SolidColorBrush)?.Color ?? Colors.Gold;
        var rowDividerBrush = AlphaBrush(warnColor, 45);
        var outer = new Border
        {
            Background = AlphaBrush(warnColor, 18),
            BorderBrush = AlphaBrush(warnColor, 115),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 16)
        };
        var root = new StackPanel();
        var head = new Border
        {
            BorderBrush = AlphaBrush(warnColor, 60),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 7, 14, 7)
        };
        var headDp = new DockPanel();
        var subNote = new TextBlock
        {
            Text = "Устройства без рабочего драйвера",
            FontSize = 12,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(subNote, Dock.Right);
        headDp.Children.Add(subNote);
        headDp.Children.Add(new TextBlock
        {
            Text = $"ТРЕБУЮТ ВНИМАНИЯ · {problems.Count}",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Warn"),
            VerticalAlignment = VerticalAlignment.Center
        });
        head.Child = headDp;
        root.Children.Add(head);

        for (int i = 0; i < problems.Count; i++)
        {
            var p = problems[i];
            bool vm = p.Maker is "VirtualBox" or "VMware" or "Red Hat VirtIO" or "Microsoft Hyper-V";
            string sub = vm
                ? $"{p.Problem}. Устройство виртуальной машины ({p.Maker}) — устанавливается с дополнениями гостевой ОС."
                : p.Maker.Length > 0
                    ? $"{p.Problem}. Производитель: {p.Maker}. Проверьте «Центр обновления Windows» или сайт {p.Maker}."
                    : $"{p.Problem}. Проверьте «Центр обновления Windows» или найдите драйвер по коду устройства в интернете.";

            var row = new Border
            {
                Padding = new Thickness(14, 10, 14, 10),
                BorderBrush = rowDividerBrush,
                BorderThickness = i < problems.Count - 1 ? new Thickness(0, 0, 0, 1) : new Thickness(0)
            };
            var dp = new DockPanel();

            if (!string.IsNullOrEmpty(p.HwId))
            {
                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                var find = new Button { Content = "Найти в интернете", Style = (Style)FindResource("Outline"), Padding = new Thickness(10, 5, 10, 5), FontSize = 12, ToolTip = "Открыть поиск по коду устройства в Google" };
                var hwid = p.HwId;
                find.Click += (_, _) => Sh.Open(Drivers.HwSearchUrl(hwid));
                var copy = new Button { Content = "Копировать код", Style = (Style)FindResource("Ghost"), Padding = new Thickness(9, 5, 9, 5), FontSize = 12, Margin = new Thickness(6, 0, 0, 0) };
                copy.Click += (_, _) => { try { Clipboard.SetText(hwid); SetStatus("Код устройства скопирован"); } catch { } };
                btns.Children.Add(find);
                btns.Children.Add(copy);
                DockPanel.SetDock(btns, Dock.Right);
                dp.Children.Add(btns);
            }

            var ic = DrvIconBadge(Glyph.Warn, 34, 14, B("Warn"));
            ic.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(ic, Dock.Left);
            dp.Children.Add(ic);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = p.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            if (!string.IsNullOrEmpty(p.HwId))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = p.HwId,
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = B("Sub"),
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            dp.Children.Add(sp);
            row.Child = dp;
            root.Children.Add(row);
        }

        outer.Child = root;
        return outer;
    }

    /// <summary>Hero-панель видеокарты: иконка, название, крупная версия в MonoFont, галочка «Оставить» и плитки версий NVIDIA / защита AMD.</summary>
    private Border BuildGpuHeroCard(DriverInfo g, bool singleGpu, out Action refreshRecommendations)
    {
        var (vendor, url) = Drivers.GpuVendor(g.Device + " " + g.Provider, g.DeviceId);
        var nv = Drivers.NvidiaVersion(g.Version);
        var ver = vendor == "NVIDIA" && nv != null ? nv : g.Version;
        string date = _ctx.S?.GpuDriverDate is DateTime gd && singleGpu ? gd.ToString("dd.MM.yyyy") : g.Date;
        bool isGoodNv = vendor == "NVIDIA" && Drivers.IsGood(nv);

        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 14)
        };
        var root = new StackPanel();

        // Top hero header
        var top = new Border { Padding = new Thickness(16, 14, 16, 14) };
        var topDp = new DockPanel();

        // Right block: large version number + date + vendor site button
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        if (!string.IsNullOrWhiteSpace(ver))
        {
            var verStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, url != null ? 14 : 0, 0) };
            verStack.Children.Add(new TextBlock
            {
                Text = ver,
                FontFamily = MonoFont,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                HorizontalAlignment = HorizontalAlignment.Right
            });
            if (!string.IsNullOrEmpty(date))
            {
                verStack.Children.Add(new TextBlock
                {
                    Text = "от " + date,
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = B("Sub"),
                    HorizontalAlignment = HorizontalAlignment.Right
                });
            }
            right.Children.Add(verStack);
        }
        if (url != null)
        {
            var site = new Button
            {
                Content = $"Сайт {vendor}",
                Style = (Style)FindResource("Outline"),
                Padding = new Thickness(12, 6, 12, 6),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = url
            };
            var u = url;
            site.Click += (_, _) => Sh.Open(u);
            right.Children.Add(site);
        }
        DockPanel.SetDock(right, Dock.Right);
        topDp.Children.Add(right);

        // Left block: 44x44 GPU icon + title + chip + keep checkbox
        var ic = DrvIconBadge(Glyph.Gpu, 44, 18, B("Accent"));
        ic.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(ic, Dock.Left);
        topDp.Children.Add(ic);

        var leftInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleLine = new WrapPanel { Orientation = Orientation.Horizontal };
        titleLine.Children.Add(new TextBlock
        {
            Text = g.Device,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        });
        var goodChip = Chip("В подборке Merno", "Ok");
        goodChip.ToolTip = "Эта версия входит в подборку Merno. Результат зависит от видеокарты, игр и системы.";
        goodChip.Visibility = isGoodNv ? Visibility.Visible : Visibility.Collapsed;
        titleLine.Children.Add(goodChip);
        leftInfo.Children.Add(titleLine);

        var metaLine = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
        metaLine.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(vendor) ? "Видеокарта" : $"Видеокарта {vendor}",
            FontSize = 12,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        });

        var choicesHost = new StackPanel();
        if (!string.IsNullOrWhiteSpace(g.DeviceId) && !string.IsNullOrWhiteSpace(g.Version))
        {
            metaLine.Children.Add(new TextBlock { Text = "·", FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            var keep = new CheckBox
            {
                Content = "Оставить эту версию",
                Style = (Style)FindResource("Check"),
                FontSize = 12,
                Foreground = B("Sub"),
                IsChecked = AdvicePolicy.DriverKept(_settings, g.DeviceId, g.Version),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Не напоминать об обновлении из-за возраста драйвера. Это не блокирует обновления Windows. После смены версии напоминания вернутся. Предупреждения об известных проблемах останутся."
            };
            void SaveChoice()
            {
                _settings.KeptDriverVersions ??= new();
                foreach (var key in _settings.KeptDriverVersions.Keys.Where(key => string.Equals(key, g.DeviceId, StringComparison.OrdinalIgnoreCase)).ToList())
                    _settings.KeptDriverVersions.Remove(key);
                if (keep.IsChecked == true) _settings.KeptDriverVersions[g.DeviceId] = g.Version;
                _settings.Save();
                RenderGpuBottom(choicesHost, g, vendor, nv);
                RefreshAdviceChoices();
            }
            keep.Checked += (_, _) => SaveChoice();
            keep.Unchecked += (_, _) => SaveChoice();
            metaLine.Children.Add(keep);
        }
        leftInfo.Children.Add(metaLine);
        topDp.Children.Add(leftInfo);
        top.Child = topDp;
        root.Children.Add(top);

        RenderGpuBottom(choicesHost, g, vendor, nv);
        root.Children.Add(choicesHost);

        refreshRecommendations = () =>
        {
            goodChip.Visibility = vendor == "NVIDIA" && Drivers.IsGood(nv) ? Visibility.Visible : Visibility.Collapsed;
            RenderGpuBottom(choicesHost, g, vendor, nv);
        };

        card.Child = root;
        return card;
    }

    private void RenderGpuBottom(StackPanel host, DriverInfo g, string? vendor, string? nvCurrent)
    {
        host.Children.Clear();
        var items = new StackPanel();
        bool missingVendorDriver = string.IsNullOrWhiteSpace(g.Version);

        if (missingVendorDriver)
        {
            string warnTitle = (g.Device ?? "").Contains("базовый драйвер", StringComparison.OrdinalIgnoreCase)
                ? "Работает базовый драйвер Windows"
                : "Драйвер видеокарты не установлен";
            string warnText = vendor != null
                ? $"Скачайте и установите официальный драйвер с сайта {vendor} (кнопка справа)."
                : "Скачайте и установите официальный драйвер производителя видеокарты.";
            items.Children.Add(BuildGpuWarnStrip(warnTitle, warnText));
        }

        if (vendor == "NVIDIA")
        {
            var list = Drivers.GameDrivers(g.Device, _ctx.S?.Laptop == true, _settings.Advanced);
            if (nvCurrent != null && Drivers.BadFor(nvCurrent, g.Device) is string bad)
                items.Children.Add(BuildGpuWarnStrip($"У вас драйвер {nvCurrent}, с которым есть известные проблемы", bad));
            else if (!AdvicePolicy.DriverKept(_settings, g.DeviceId, g.Version)
                     && !list.Any(d => d.Version == nvCurrent)
                     && Drivers.OldFpsNote(nvCurrent, g.Device) is string old)
                items.Children.Add(BuildGpuWarnStrip($"У вас старый драйвер {nvCurrent}", old));

            if (list.Count > 0)
                items.Children.Add(BuildDriverTilesGrid(
                    list,
                    nvCurrent,
                    "Откроется загрузка с сайта NVIDIA. Если ставите версию старше текущей, в установщике выберите «Выборочная установка» и «Чистая установка»."));
        }
        else if (vendor == "AMD")
        {
            items.Children.Add(AmdLockRow());
            var list = Drivers.AmdGameDrivers(g.Device, _settings.Advanced);
            if (list.Count > 0)
                items.Children.Add(BuildDriverTilesGrid(
                    list,
                    null,
                    "Откроется страница загрузки AMD. В установщике можно выбрать «Driver Only», если не нужна панель Adrenalin."));
        }

        if (items.Children.Count == 0) return;

        var footer = new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, 8, 8),
            Padding = new Thickness(14, 12, 14, 4),
            Child = items
        };
        host.Children.Add(footer);
    }

    private UniformGrid BuildDriverTilesGrid(List<Drivers.GameDriver> list, string? currentVersion, string downloadTooltip)
    {
        var grid = new UniformGrid { Columns = list.Count == 1 ? 1 : 2, Margin = new Thickness(0, 0, -10, 0) };
        if (list.Count > 1)
        {
            grid.SizeChanged += (_, e) =>
            {
                int cols = e.NewSize.Width >= 600 ? 2 : 1;
                if (grid.Columns != cols) grid.Columns = cols;
            };
        }
        foreach (var d in list)
        {
            bool isInstalled = currentVersion != null && string.Equals(d.Version, currentVersion, StringComparison.OrdinalIgnoreCase);
            var tile = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 10, 8)
            };
            var dp = new DockPanel();
            FrameworkElement right;
            if (isInstalled) right = Chip("Установлен", "Ok");
            else
            {
                var b = new Button
                {
                    Content = "Скачать",
                    Style = (Style)FindResource("Outline"),
                    Padding = new Thickness(10, 4, 10, 4),
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = downloadTooltip
                };
                var url = d.Url;
                var ver = d.Version;
                b.Click += (_, _) => { Sh.Open(url); SetStatus($"Открыта загрузка драйвера {ver}. После загрузки запустите установщик"); };
                right = b;
            }
            right.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right);
            dp.Children.Add(right);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var verTb = new TextBlock
            {
                Text = d.Version,
                FontFamily = MonoFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = isInstalled ? B("Text") : B("Sub"),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(verTb, 0);
            head.Children.Add(verTb);
            var titleTb = new TextBlock
            {
                Text = d.Title,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleTb, 1);
            head.Children.Add(titleTb);
            sp.Children.Add(head);
            if (!string.IsNullOrWhiteSpace(d.Text))
            {
                sp.Children.Add(new TextBlock
                {
                    Text = Typo.Nbsp(d.Text),
                    FontSize = 11,
                    Foreground = B("Sub"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
            dp.Children.Add(sp);
            tile.Child = dp;
            grid.Children.Add(tile);
        }
        return grid;
    }

    private Border BuildGpuWarnStrip(string title, string text)
    {
        var warnColor = (B("Warn") as SolidColorBrush)?.Color ?? Colors.Gold;
        var strip = new Border
        {
            Background = AlphaBrush(warnColor, 18),
            BorderBrush = AlphaBrush(warnColor, 95),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var dp = new DockPanel();
        var ic = new TextBlock
        {
            Text = Glyph.Warn,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 14,
            Foreground = B("Warn"),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 10, 0)
        };
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B("Warn"), TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(new TextBlock { Text = Typo.Nbsp(text), FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        dp.Children.Add(sp);
        strip.Child = dp;
        return strip;
    }

    /// <summary>AMD: Windows Update ставит поверх Adrenalin свой старый драйвер (настройка no_driver_wu).</summary>
    private Border AmdLockRow()
    {
        var t = Catalog.All().First(x => x.Id == "no_driver_wu");
        bool on = t.IsApplied(_ctx);
        var cb = new CheckBox { Style = (Style)FindResource("Check"), IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var stateText = new TextBlock
        {
            Text = on ? "Защита включена" : "",
            FontSize = 12,
            Foreground = B("Ok"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Visibility = on ? Visibility.Visible : Visibility.Collapsed
        };
        var apply = new Button
        {
            Content = "Применить",
            Style = (Style)FindResource("Primary"),
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        void RefreshState()
        {
            bool dirty = (cb.IsChecked == true) != on;
            apply.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
            stateText.Visibility = !dirty && on ? Visibility.Visible : Visibility.Collapsed;
        }
        cb.Checked += (_, _) => RefreshState();
        cb.Unchecked += (_, _) => RefreshState();
        apply.Click += async (_, _) =>
        {
            bool want = cb.IsChecked == true; string? msg = null;
            if (!App.IsAdmin)
            {
                var job = want ? new ElevatedJob { Apply = new() { t.Id } } : new ElevatedJob { Revert = new() { t.Id } };
                var jr = await RunElevatedJobAsync(job, want ? "Отключаю установку драйверов через Центр обновления…" : "Включаю установку драйверов через Центр обновления…");
                if (jr == null) { cb.IsChecked = on; RefreshState(); return; }
                if (!jr.Ok || !string.IsNullOrWhiteSpace(jr.Message))
                {
                    Warn((want ? "Не получилось запретить:\n\n" : "Не получилось снять запрет:\n\n") + (jr.Message ?? "Не удалось выполнить действие."));
                    cb.IsChecked = on; RefreshState(); return;
                }
                on = want;
                RefreshState();
                SetStatus(want ? "Готово. Центр обновления Windows больше не будет устанавливать драйверы" : "Готово. Центр обновления Windows снова может устанавливать драйверы");
                return;
            }
            bool started = await Busy(want ? "Отключаю установку драйверов через Центр обновления…" : "Включаю установку драйверов через Центр обновления…", () =>
            {
                if (want) { using var backupSession = Backup.Session(); try { t.Apply(_ctx); } finally { Backup.Save(); } }
                else { var (ok, m) = Backup.RevertTweak(t, _ctx); if (!ok) msg = m; }
            });
            if (!started) return;
            if (msg != null) { Warn("Не получилось снять запрет:\n\n" + msg); cb.IsChecked = on; RefreshState(); return; }
            on = want;
            RefreshState();
            SetStatus(want ? "Готово. Центр обновления Windows больше не будет устанавливать драйверы" : "Готово. Центр обновления Windows снова может устанавливать драйверы");
        };

        var row = new Border { Padding = new Thickness(2, 2, 2, 8), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        var dp = new DockPanel();
        DockPanel.SetDock(cb, Dock.Left);
        DockPanel.SetDock(apply, Dock.Right);
        DockPanel.SetDock(stateText, Dock.Right);
        dp.Children.Add(cb);
        dp.Children.Add(apply);
        dp.Children.Add(stateText);

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = "Не обновлять драйверы через Центр обновления Windows", FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(new TextBlock
        {
            Text = Typo.Nbsp("Центр обновления Windows иногда устанавливает поверх AMD Adrenalin другую версию. После включения драйверы для устройств придётся обновлять вручную."),
            FontSize = 12,
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        });
        dp.Children.Add(sp);
        row.Child = dp;
        row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && (IsInside(fe, cb) || IsInside(fe, apply)))) cb.IsChecked = cb.IsChecked != true; };
        return row;
    }

    /// <summary>Компактная карточка устройства (материнская плата, руль, мышь/клавиатура/наушники) с иконкой.</summary>
    private Border BuildHardwareCard(string glyph, string title, string sub, string buttonText, string? url)
    {
        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var dp = new DockPanel();
        if (!string.IsNullOrEmpty(url))
        {
            var btn = new Button
            {
                Content = buttonText,
                Style = (Style)FindResource("Outline"),
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                ToolTip = url
            };
            var u = url;
            btn.Click += (_, _) => Sh.Open(u);
            DockPanel.SetDock(btn, Dock.Right);
            dp.Children.Add(btn);
        }
        var ic = DrvIconBadge(glyph, 34, 14, B("Accent"));
        ic.Margin = new Thickness(0, 0, 11, 0);
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        dp.Children.Add(sp);
        card.Child = dp;
        return card;
    }

    /// <summary>Адаптивная 2-колоночная строка (Звук слева 7*, Плата и периферия справа 5*); на узком экране переходит в 1 колонку.</summary>
    private static Grid BuildMiddleSplit(FrameworkElement left, FrameworkElement right)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 4) };
        var c0 = new ColumnDefinition { Width = new GridLength(7, GridUnitType.Star) };
        var cGap = new ColumnDefinition { Width = new GridLength(16) };
        var c1 = new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) };
        g.ColumnDefinitions.Add(c0);
        g.ColumnDefinitions.Add(cGap);
        g.ColumnDefinitions.Add(c1);
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetColumn(left, 0); Grid.SetRow(left, 0);
        Grid.SetColumn(right, 2); Grid.SetRow(right, 0);
        g.Children.Add(left);
        g.Children.Add(right);

        bool stacked = false;
        g.SizeChanged += (_, e) =>
        {
            bool wantStack = e.NewSize.Width < 760;
            if (wantStack == stacked) return;
            stacked = wantStack;
            if (stacked)
            {
                c0.Width = new GridLength(1, GridUnitType.Star);
                cGap.Width = new GridLength(0);
                c1.Width = new GridLength(0);
                Grid.SetColumn(right, 0); Grid.SetRow(right, 1);
                right.Margin = new Thickness(0, 16, 0, 0);
            }
            else
            {
                c0.Width = new GridLength(7, GridUnitType.Star);
                cGap.Width = new GridLength(16);
                c1.Width = new GridLength(5, GridUnitType.Star);
                Grid.SetColumn(right, 2); Grid.SetRow(right, 0);
                right.Margin = new Thickness(0);
            }
        };
        return g;
    }

    private void BuildOemPackagesTab(List<DriverInfo> third, ISet<string> activeInfs)
    {
        _drvOemCache = third;
        _drvOemStatuses = Drivers.AnalyzePackages(third, activeInfs);
        _drvOemSelected.IntersectWith(_drvOemStatuses.Select(s => s.Driver.Inf));
        _drvOemChecks.Clear();
        DrvOemMain.Children.Clear();

        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var searchWrap = new Grid { Width = 280, Height = 38, VerticalAlignment = VerticalAlignment.Center };
        var searchBox = new TextBox
        {
            Style = (Style)FindResource("SearchBox"),
            Text = _drvOemQuery,
            Padding = new Thickness(36, 0, 34, 0),
            ToolTip = "Поиск по устройству, классу, производителю или имени пакета (oem.inf)"
        };
        var searchIc = new TextBlock
        {
            Text = "\uE721",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 13,
            Foreground = B("Sub"),
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 1, 0, 0)
        };
        var searchHint = new TextBlock
        {
            Text = "Поиск по устройству",
            FontSize = 13,
            Foreground = B("Sub"),
            Opacity = 0.7,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(40, 0, 36, 0),
            Visibility = string.IsNullOrEmpty(_drvOemQuery) ? Visibility.Visible : Visibility.Collapsed
        };
        var clearBtn = new Button
        {
            Content = "\uE711",
            FontFamily = (FontFamily)FindResource("Icons"),
            Style = (Style)FindResource("Ghost"),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Очистить поиск",
            Visibility = string.IsNullOrEmpty(_drvOemQuery) ? Visibility.Collapsed : Visibility.Visible
        };
        clearBtn.Click += (_, _) => { searchBox.Text = ""; searchBox.Focus(); };
        searchBox.TextChanged += (_, _) =>
        {
            _drvOemQuery = searchBox.Text;
            var empty = string.IsNullOrEmpty(_drvOemQuery);
            searchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            clearBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            FilterOemRows();
        };
        searchWrap.Children.Add(searchBox);
        searchWrap.Children.Add(searchIc);
        searchWrap.Children.Add(searchHint);
        searchWrap.Children.Add(clearBtn);
        DockPanel.SetDock(searchWrap, Dock.Right);
        topBar.Children.Add(searchWrap);

        topBar.Children.Add(new TextBlock
        {
            Text = "Сторонние пакеты драйверов для опытных пользователей. Удаляйте только если драйвер мешает работе — перед удалением Merno создаст точку восстановления.",
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0)
        });
        DrvOemMain.Children.Add(topBar);

        var actionBar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        _drvOemSelInfo = new TextBlock
        {
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(_drvOemSelInfo, Dock.Right);
        actionBar.Children.Add(_drvOemSelInfo);

        var btns = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var selectOldBtn = new Button
        {
            Content = "Выбрать старые",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 12,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Отметить только устаревшие дубликаты, которые не используются устройствами"
        };
        selectOldBtn.Click += (_, _) =>
        {
            var old = Drivers.SelectSuperseded(_drvOemStatuses);
            _drvOemSelected.Clear();
            foreach (var s in old)
                _drvOemSelected.Add(s.Driver.Inf);
            SyncOemSelectionUi();
            if (old.Count == 0)
                SetStatus("Устаревших неиспользуемых дубликатов не найдено. Активные драйверы защищены.");
            else
                SetStatus($"Выбрано старых пакетов: {old.Count}");
        };
        btns.Children.Add(selectOldBtn);

        _drvOemBackupBtn = new Button
        {
            Content = "Сохранить копию",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 12,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Экспортировать выбранные пакеты oem.inf в безопасную локальную папку"
        };
        _drvOemBackupBtn.Click += (_, _) => EnqueueOrRun("Резервная копия драйверов", ExportSelectedOemAsync, "Резервная копия драйверов");
        btns.Children.Add(_drvOemBackupBtn);

        _drvOemDeleteSelBtn = new Button
        {
            Content = "Удалить выбранные",
            Style = (Style)FindResource("ActionRemove"),
            Padding = new Thickness(11, 5, 11, 5),
            FontSize = 12,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Удалить выбранные пакеты oem.inf после подтверждения"
        };
        _drvOemDeleteSelBtn.Click += (_, _) => EnqueueOrRun("Удаление выбранных драйверов", DeleteSelectedOemAsync, "Удаление драйверов");
        btns.Children.Add(_drvOemDeleteSelBtn);

        _drvOemClearSelBtn = new Button
        {
            Content = "Снять выбор",
            Style = (Style)FindResource("Ghost"),
            Padding = new Thickness(9, 5, 9, 5),
            FontSize = 12,
            Visibility = Visibility.Collapsed
        };
        _drvOemClearSelBtn.Click += (_, _) =>
        {
            _drvOemSelected.Clear();
            SyncOemSelectionUi();
        };
        btns.Children.Add(_drvOemClearSelBtn);

        actionBar.Children.Add(btns);
        DrvOemMain.Children.Add(actionBar);

        var surface = MakeGroupedSurface(out _drvOemList);
        DrvOemMain.Children.Add(surface);

        _drvOemEmpty = new TextBlock
        {
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            Margin = new Thickness(4, 12, 4, 0),
            Visibility = Visibility.Collapsed
        };
        DrvOemMain.Children.Add(_drvOemEmpty);

        BuildOemRowsOnce();
        SyncOemSelectionUi();
        FilterOemRows();
    }

    private void SyncOemSelectionUi()
    {
        foreach (var (inf, cb) in _drvOemChecks)
            cb.IsChecked = _drvOemSelected.Contains(inf);

        int sel = _drvOemSelected.Count;
        int oldCount = Drivers.SelectSuperseded(_drvOemStatuses).Count;
        if (_drvOemBackupBtn != null) SetOwn(_drvOemBackupBtn, sel > 0);
        if (_drvOemDeleteSelBtn != null) SetOwn(_drvOemDeleteSelBtn, sel > 0);
        if (_drvOemClearSelBtn != null) _drvOemClearSelBtn.Visibility = sel > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_drvOemSelInfo != null)
        {
            _drvOemSelInfo.Text = sel > 0
                ? $"Выбрано: {sel}"
                : (oldCount > 0 ? $"Устаревших: {oldCount}" : "Активные драйверы защищены");
        }
    }

    private string? PickSafeDriverBackupFolder()
    {
        var initial = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Куда сохранить резервную копию драйверов",
            InitialDirectory = string.IsNullOrWhiteSpace(initial) ? "" : initial
        };
        if (dlg.ShowDialog(this) != true) return null;
        var (valid, fullPath, error) = Drivers.ValidateBackupFolder(dlg.FolderName);
        if (!valid || string.IsNullOrEmpty(fullPath))
        {
            Warn(error ?? "Выберите обычную локальную папку без ссылок.");
            return null;
        }
        return fullPath;
    }

    private async Task ExportSelectedOemAsync()
    {
        var infs = _drvOemSelected.Where(Drivers.IsOemInf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (infs.Count == 0) { SetStatus("Сначала выберите хотя бы один пакет oem.inf."); return; }

        var folder = PickSafeDriverBackupFolder();
        if (folder == null) return;

        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(
                new ElevatedJob { ExportDrivers = infs, ExportDriversDir = folder },
                "Сохраняю резервную копию драйверов…",
                returnOnPartialFailure: true);
            if (jr == null) return;
            if (jr.DriversExported == infs.Count && jr.Ok)
                SetStatus($"Резервная копия сохранена ({jr.DriversExported}): {folder}");
            else if (jr.DriversExported > 0)
                Warn($"Сохранено пакетов: {jr.DriversExported} из {infs.Count}.\n\n{jr.Message}");
            else
                Warn(string.IsNullOrEmpty(jr.Message) ? "Не удалось сохранить резервную копию драйверов." : jr.Message);
            return;
        }

        int exported = 0;
        string? error = null;
        bool started = await Busy("Сохраняю резервную копию драйверов…", () =>
        {
            (exported, error) = Drivers.ExportPackages(infs, folder);
        });
        if (!started) return;
        if (error != null)
            Warn(exported > 0 ? $"Сохранено пакетов: {exported} из {infs.Count}.\n\n{error}" : error);
        else
            SetStatus($"Резервная копия сохранена ({exported}): {folder}");
    }

    private async Task DeleteSelectedOemAsync()
    {
        if (BlockedByWinInstall("Удалите драйверы")) return;
        var targets = _drvOemStatuses
            .Where(s => _drvOemSelected.Contains(s.Driver.Inf) && Drivers.IsOemInf(s.Driver.Inf))
            .ToList();
        if (targets.Count == 0) { SetStatus("Сначала выберите хотя бы один пакет oem.inf."); return; }

        int activeCount = targets.Count(t => t.IsActive);
        bool needsRp = RestorePointPolicy.ShouldCreate(RestorePointOperation.DriverRemove);
        string backupTip = "\n\nПеред удалением можно сохранить копию кнопкой «Сохранить копию».";
        if (activeCount > 0)
        {
            string msg = $"Удалить выбранные пакеты драйверов ({targets.Count})?\n\n" +
                         $"Активных драйверов среди выбранных: {activeCount}. Может пропасть изображение, звук или сеть, пока Windows не поставит замену." +
                         backupTip +
                         (needsRp ? "\n\n" + RestorePointPolicy.ConfirmNotice : "");
            if (!ConfirmActiveDriverDelete(msg, "Удалить активные драйверы?", "Удалить"))
                return;
        }
        else if (!MernoDialog(
                $"Удалить выбранные пакеты драйверов ({targets.Count})?" +
                backupTip +
                (needsRp ? "\n\n" + RestorePointPolicy.ConfirmNotice : ""),
                "Удалить драйверы?", "Удалить", "Отмена", true, B("Bad")))
            return;

        var infs = targets.Select(t => t.Driver.Inf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(
                new ElevatedJob { RemoveDrivers = infs, RestorePoint = needsRp },
                "Удаляю выбранные драйверы…",
                returnOnPartialFailure: true);
            if (jr == null) return;
            if (jr.Removed > 0)
            {
                _drvOemSelected.Clear();
                _drvBuilt = false;
                await BuildDriversAsync();
                if (!string.IsNullOrEmpty(jr.Message))
                    Warn($"Удалено пакетов: {jr.Removed} из {infs.Count}.\n\n{jr.Message}");
                else
                    SetStatus($"Удалено драйверов: {jr.Removed}. Перезагрузите компьютер.");
            }
            else
            {
                Warn(string.IsNullOrEmpty(jr.Message) ? "Не удалось удалить выбранные драйверы." : jr.Message);
            }
            return;
        }

        if (needsRp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync();
            if (!proceed) return;
        }
        int removed = 0;
        var failed = new List<string>();
        bool started = await Busy("Удаляю выбранные драйверы…", () =>
        {
            foreach (var t in targets)
            {
                var err = Drivers.Remove(t.Driver);
                if (err == null) removed++;
                else failed.Add($"{t.Driver.Inf}: {err}");
            }
        });
        if (!started) return;
        if (removed > 0)
        {
            _drvOemSelected.Clear();
            _drvBuilt = false;
            await BuildDriversAsync();
        }
        if (failed.Count > 0)
            Warn($"Удалено пакетов: {removed} из {targets.Count}.\n\n{string.Join("\n", failed.Take(5))}");
        else
            SetStatus($"Удалено драйверов: {removed}. Перезагрузите компьютер.");
    }

    private bool ConfirmActiveDriverDelete(string message, string title, string okText)
    {
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };
        root.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)FindResource("H2"),
            FontSize = 18,
            Foreground = B("Bad")
        });
        root.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13.5,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 14)
        });
        var ack = new CheckBox
        {
            Style = (Style)FindResource("Check"),
            Margin = new Thickness(0, 0, 0, 16),
            Content = new TextBlock
            {
                Text = "Я понимаю, что после удаления может пропасть изображение, звук или сеть",
                FontSize = 13,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap
            }
        };
        root.Children.Add(ack);

        var ok = new Button
        {
            Content = okText,
            Style = (Style)FindResource("ActionRemove"),
            Padding = new Thickness(16, 7, 16, 7),
            IsEnabled = false,
            Margin = new Thickness(8, 0, 0, 0)
        };
        var cancel = new Button
        {
            Content = "Отмена",
            Style = (Style)FindResource("Ghost"),
            Padding = new Thickness(14, 7, 14, 7),
            IsCancel = true
        };
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        root.Children.Add(btns);

        var win = new Window
        {
            Title = title,
            Owner = this,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = B("Bg"),
            Foreground = B("Text"),
            FontFamily = FontFamily,
            ShowInTaskbar = false,
            Content = root
        };
        win.SourceInitialized += (_, _) => DarkTitleBar(win);
        ack.Checked += (_, _) => ok.IsEnabled = true;
        ack.Unchecked += (_, _) => ok.IsEnabled = false;
        ok.Click += (_, _) => win.DialogResult = true;
        return win.ShowDialog() == true;
    }

    private void BuildOemRowsOnce()
    {
        if (_drvOemList == null) return;
        _drvOemList.Children.Clear();
        _drvOemChecks.Clear();
        foreach (var status in _drvOemStatuses)
        {
            var drv = status.Driver;
            var row = new Border
            {
                Style = (Style)FindResource("RowStatic"),
                Padding = new Thickness(14, 8, 14, 8),
                Tag = $"{drv.Device} {drv.Class} {drv.Provider} {drv.Inf}"
            };
            var dp = new DockPanel();

            var cb = new CheckBox
            {
                Style = (Style)FindResource("Check"),
                IsChecked = _drvOemSelected.Contains(drv.Inf),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                ToolTip = status.IsActive
                    ? "Активный драйвер устройства. «Выбрать старые» его не отмечает."
                    : (status.IsSuperseded ? $"Устаревший дубликат (есть более новая версия: {status.SupersededByInf})" : "Отметить пакет")
            };
            cb.Checked += (_, _) => { _drvOemSelected.Add(drv.Inf); SyncOemSelectionUi(); };
            cb.Unchecked += (_, _) => { _drvOemSelected.Remove(drv.Inf); SyncOemSelectionUi(); };
            _drvOemChecks[drv.Inf] = cb;
            DockPanel.SetDock(cb, Dock.Left);
            dp.Children.Add(cb);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            if (!string.IsNullOrWhiteSpace(drv.Provider))
            {
                right.Children.Add(new TextBlock
                {
                    Text = drv.Provider,
                    FontSize = 12,
                    Foreground = B("Sub"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 14, 0)
                });
            }
            if (!string.IsNullOrWhiteSpace(drv.Version))
            {
                right.Children.Add(new TextBlock
                {
                    Text = drv.Version,
                    FontFamily = MonoFont,
                    FontSize = 11,
                    Foreground = B("Sub"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 14, 0)
                });
            }
            right.Children.Add(new TextBlock
            {
                Text = drv.Inf,
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = B("Text"),
                Opacity = 0.8,
                MinWidth = 68,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0)
            });

            var del = new Button
            {
                Content = "Удалить",
                Style = (Style)FindResource("ActionRemove"),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Удалить пакет {drv.Inf}"
            };
            del.Click += (_, _) => EnqueueOrRun($"Удаление драйвера {drv.Device}", async () =>
            {
                if (BlockedByWinInstall("Удалите драйвер")) return;
                bool needsRp = RestorePointPolicy.ShouldCreate(RestorePointOperation.DriverRemove);
                if (status.IsActive)
                {
                    string msg = $"Удалить активный драйвер «{drv.Device}» ({drv.Provider} {drv.Version})?\n\n" +
                                 "Может пропасть изображение, звук или сеть, пока устройство не вернётся к стандартному драйверу Windows." +
                                 (needsRp ? "\n\n" + RestorePointPolicy.ConfirmNotice : "");
                    if (!ConfirmActiveDriverDelete(msg, "Удалить активный драйвер?", "Удалить")) return;
                }
                else if (!MernoDialog($"Удалить драйвер «{drv.Device}» ({drv.Provider} {drv.Version})?\n\n" +
                                      "Устройство переключится на стандартный драйвер Windows и может работать хуже, пока вы снова не установите драйвер производителя." +
                                      (needsRp ? "\n\n" + RestorePointPolicy.ConfirmNotice : ""),
                                      "Удалить драйвер?", "Удалить", "Отмена", true, B("Bad"))) return;
                if (!App.IsAdmin)
                {
                    var jr = await RunElevatedJobAsync(new ElevatedJob { RemoveDrivers = new() { drv.Inf }, RestorePoint = needsRp }, "Удаляю драйвер…");
                    if (jr == null) return;
                    if (jr.Removed > 0)
                    {
                        _drvOemSelected.Remove(drv.Inf);
                        _drvBuilt = false;
                        await BuildDriversAsync();
                        SetStatus($"Драйвер «{drv.Device}» удалён. Перезагрузите компьютер.");
                    }
                    else Warn(string.IsNullOrEmpty(jr.Message) ? "Не удалось удалить драйвер." : jr.Message);
                    return;
                }
                if (needsRp)
                {
                    var (proceed, _) = await EnsureRestorePointAdminAsync();
                    if (!proceed) return;
                }
                string? error = null;
                bool started = await Busy("Удаляю драйвер…", () =>
                {
                    error = Drivers.Remove(drv);
                });
                if (!started) return;
                if (error != null) { Warn(error); return; }
                _drvOemSelected.Remove(drv.Inf);
                _drvBuilt = false;
                await BuildDriversAsync();
                SetStatus($"Драйвер «{drv.Device}» удалён. Перезагрузите компьютер.");
            }, "Удаление драйвера");
            right.Children.Add(del);
            DockPanel.SetDock(right, Dock.Right);
            dp.Children.Add(right);

            var deviceTb = new TextBlock
            {
                Text = drv.Device,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap,
                ToolTip = drv.Device,
                VerticalAlignment = VerticalAlignment.Center
            };
            var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(deviceTb);
            if (!string.IsNullOrWhiteSpace(drv.Class))
            {
                left.Children.Add(new Border
                {
                    Background = B("Surface2"),
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = drv.Class, FontSize = 11, Foreground = B("Sub") }
                });
            }
            if (status.IsSuperseded)
            {
                var chip = Chip("Старая версия", "Warn");
                chip.Margin = new Thickness(8, 0, 0, 0);
                chip.VerticalAlignment = VerticalAlignment.Center;
                chip.ToolTip = $"Есть более новая версия ({status.SupersededByInf})";
                left.Children.Add(chip);
            }
            else if (status.IsActive)
            {
                var chip = Chip("Активен", "Ok");
                chip.Margin = new Thickness(8, 0, 0, 0);
                chip.VerticalAlignment = VerticalAlignment.Center;
                chip.ToolTip = "Драйвер используется устройством. «Выбрать старые» его не трогает.";
                left.Children.Add(chip);
            }
            dp.Children.Add(left);
            row.Child = dp;
            _drvOemList.Children.Add(row);
        }
    }

    private void FilterOemRows()
    {
        if (_drvOemList == null) return;
        string q = (_drvOemQuery ?? "").Trim();
        int visible = 0;
        foreach (UIElement child in _drvOemList.Children)
        {
            if (child is not Border row || row.Tag is not string tag) continue;
            bool show = q.Length == 0 || tag.Contains(q, StringComparison.OrdinalIgnoreCase);
            row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) visible++;
        }
        if (_drvOemList.Parent is Border surface)
            surface.Visibility = visible > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_drvOemEmpty != null)
        {
            _drvOemEmpty.Text = $"По запросу «{q}» пакетов не найдено.";
            _drvOemEmpty.Visibility = visible == 0 && _drvOemCache.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (visible > 0)
            UpdateGroupDividers(_drvOemList);
    }

    private async Task BuildDriversAsync()
    {
        if (_drvSearching) return;
        WireDrvTabs();
        _drvBuilt = true; _drvSearching = true;
        int gen = ++_drvGen;
        try
        {
            SetOwn(BtnDrvRefresh, false);
            Note("Проверяю устройства…");
            DrvMain.Children.Clear();
            DrvOemMain.Children.Clear();
            // без сведений о компьютере Apps.Fits пропускает всё: ждём короткими шагами (до 3 с), не блокируя сетью
            for (int i = 0; i < 60 && _ctx.S == null; i++) await Task.Delay(50);

            bool laptop = _ctx.S?.Laptop == true;
            var drvApps = Apps.Load().Where(a => a.tab == "drivers" && (_ctx.S == null || Apps.Fits(a, _ctx.S))).ToList();

            // Все локальные опросы железа, звука и установленных программ — параллельно за один проход, без ожидания HTTP
            var pnpTask = Task.Run(() => Drivers.ProblemsAndGear());
            var drvListTask = Task.Run(() => { Drivers.EnsureLocalCaches(); return Drivers.InstalledOrNull(); });
            var boardTask = Task.Run(() => Drivers.Board(laptop));
            var soundTask = BuildSoundSectionAsync();
            var appsTask = drvApps.Count > 0
                ? Task.Run(() => (Wg: Apps.WingetAvailable(), Installed: Apps.Installed(drvApps)))
                : Task.FromResult((Wg: _wingetOk, Installed: new HashSet<string>(StringComparer.OrdinalIgnoreCase)));

            await Task.WhenAll(pnpTask, drvListTask, boardTask, soundTask, appsTask);

            var (problems, gear) = await pnpTask;
            var got = await drvListTask;
            bool listFailed = got == null;
            var installed = got ?? new List<DriverInfo>();
            var board = await boardTask;
            var soundBlock = await soundTask;
            var (wgOk, vi) = await appsTask;
            if (drvApps.Count > 0) _wingetOk = wgOk;

            // Подвкладка «Пакеты oem.inf» в опытном режиме: берём ВСЕ пакеты из DriverStore (pnputil /enum-drivers),
            // а активные oemNN.inf помечаем по полному списку Win32_PnPSignedDriver (все классы устройств), чтобы
            // не пометить активные драйверы NVMe/USB/чипсета как устаревшие.
            HashSet<string>? allActiveInfs = _settings.Advanced
                ? await Task.Run(() => Drivers.ActiveOemInfsOrNull())
                : null;
            if (_settings.Advanced && allActiveInfs == null)
                Log.Skip("Активные oem.inf через WMI не получены — используем резервный список драйверов.");
            var fallbackInfs = new HashSet<string>(
                installed.Where(d => Drivers.IsOemInf(d.Inf)).Select(d => d.Inf.Trim()),
                StringComparer.OrdinalIgnoreCase);
            var activeInfs = allActiveInfs ?? fallbackInfs;
            var third = _settings.Advanced && allActiveInfs != null
                ? (await Task.Run(() => Drivers.DriverStorePackagesOrNull()) ?? installed.Where(d => Drivers.IsOemInf(d.Inf)).ToList())
                : (_settings.Advanced ? installed.Where(d => Drivers.IsOemInf(d.Inf)).ToList() : new List<DriverInfo>());
            bool showOemTab = _settings.Advanced && third.Count > 0;
            DrvViewTabs.Visibility = showOemTab ? Visibility.Visible : Visibility.Collapsed;
            DockPanel.SetDock(DrvNoteBox, showOemTab ? Dock.Right : Dock.Left);
            if (showOemTab)
            {
                DrvViewOem.Content = $"Пакеты oem.inf ({third.Count})";
                BuildOemPackagesTab(third, activeInfs);
            }
            else
            {
                DrvViewMain.IsChecked = true;
                if (DrvTabDrv.IsChecked == true)
                {
                    DrvScroll.Visibility = Visibility.Visible;
                    DrvOemScroll.Visibility = Visibility.Collapsed;
                }
            }

            if (listFailed)
                DrvMain.Children.Add(DrvErrorRow("Не получилось получить список драйверов. Попробуйте ещё раз.", () => { _drvBuilt = false; return BuildDriversAsync(); }));

            // 0. Проблемные устройства — сразу наверху, если есть
            if (problems.Count > 0)
                DrvMain.Children.Add(BuildProblemsBanner(problems));

            // 1. Hero-витрина видеокарты (рисуется мгновенно из кэша/встроенной базы, сеть догружается в фоне)
            var gpus = installed.Where(d => d.Class == "Видеокарта").ToList();
            var gpuRefreshCallbacks = new List<Action>();
            if (gpus.Count > 0)
            {
                Border? firstGpuCard = null;
                foreach (var g in gpus)
                {
                    var card = BuildGpuHeroCard(g, gpus.Count == 1, out var refreshGpu);
                    gpuRefreshCallbacks.Add(refreshGpu);
                    firstGpuCard ??= card;
                    DrvMain.Children.Add(card);
                }
                if (firstGpuCard != null)
                {
                    // подсказка «драйвер старше года» и обучение подсвечивают именно эту панель
                    try { UnregisterName("DrvCardGpu"); } catch { }
                    try { RegisterName("DrvCardGpu", firstGpuCard); } catch { }
                }

                bool hasNvidia = gpus.Any(d =>
                    (d.Device ?? "").Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Drivers.GpuVendor(d.Device + " " + d.Provider, d.DeviceId).Vendor, "NVIDIA", StringComparison.OrdinalIgnoreCase));
                _ = Task.Run(() =>
                {
                    bool catChanged = Drivers.RefreshCatalogChanged();
                    bool nvChanged = hasNvidia && Drivers.RefreshNvidiaChanged();
                    return catChanged || nvChanged;
                }).ContinueWith(t =>
                {
                    if (t.Status != TaskStatus.RanToCompletion || !t.Result || gen != _drvGen) return;
                    foreach (var cb in gpuRefreshCallbacks) cb();
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }

            // 2. Средний этаж: Звук (слева) | Плата и периферия (справа)
            StackPanel? hwCol = null;
            if (board.Title != null || gear.Count > 0)
            {
                hwCol = new StackPanel();
                hwCol.Children.Add(DrvSectionHeader(laptop ? "Ноутбук и периферия" : "Плата и периферия", first: true));
                if (board.Title != null)
                {
                    hwCol.Children.Add(BuildHardwareCard(
                        Glyph.Chip,
                        board.Title,
                        "Драйверы чипсета, сети и встроенного звука на сайте производителя.",
                        "Драйверы",
                        board.Url));
                }
                foreach (var w in gear.Where(x => x.Wheel))
                {
                    hwCol.Children.Add(BuildHardwareCard(
                        "\uE7FC", // Gamepad / controller
                        w.App,
                        $"Руль {w.Brand} · драйвер обратной связи.",
                        "Скачать",
                        w.Url));
                }
                foreach (var gItem in gear.Where(x => !x.Wheel))
                {
                    hwCol.Children.Add(BuildHardwareCard(
                        "\uE962", // Mouse
                        gItem.App,
                        $"Устройство {gItem.Brand} · DPI, подсветка, кнопки.",
                        "Скачать",
                        gItem.Url));
                }
            }

            if (soundBlock != null && hwCol != null)
                DrvMain.Children.Add(BuildMiddleSplit(soundBlock, hwCol));
            else if (soundBlock != null)
                DrvMain.Children.Add(soundBlock);
            else if (hwCol != null)
                DrvMain.Children.Add(hwCol);

            // 3. Нижний этаж: Программы производителей (компактные плитки с фирменными иконками + floating dock)
            _drvGrp.Checks.Clear();
            if (drvApps.Count > 0)
            {
                var vendorApps = drvApps.Where(a => !a.tuning).ToList();
                if (vendorApps.Count > 0)
                {
                    _drvGrp.All = vendorApps;
                    _drvGrp.Installed = new HashSet<string>(vi, StringComparer.OrdinalIgnoreCase);
                    _drvGrp.Sel.IntersectWith(vendorApps.Select(a => a.name));
                    _drvGrp.Rebuild = () => { _drvBuilt = false; return BuildDriversAsync(); };

                    int installedCount = vendorApps.Count(a => vi.Contains(a.name));
                    DrvMain.Children.Add(DrvSectionHeader("Программы производителей", $"{installedCount} ИЗ {vendorApps.Count}"));

                    var grid = MakeShowcaseGrid();
                    int appCount = vendorApps.Count;
                    grid.Columns = Math.Min(grid.Columns, appCount);
                    grid.SizeChanged += (_, e) =>
                    {
                        int cols = e.NewSize.Width >= 1080 ? 3 : e.NewSize.Width >= 620 ? 2 : 1;
                        cols = Math.Min(cols, appCount);
                        if (grid.Columns != cols) grid.Columns = cols;
                    };
                    foreach (var a in vendorApps)
                    {
                        grid.Children.Add(AppRow(a, vi.Contains(a.name), "Сайт", showUninstall: true,
                            selectableSet: _drvGrp.Sel, register: cb => _drvGrp.Checks[a.name] = cb, grouped: true, card: true));
                    }
                    DrvMain.Children.Add(grid);
                }
                else
                {
                    _drvGrp.All = new();
                    _drvGrp.Sel.Clear();
                }
            }
            else
            {
                _drvGrp.All = new();
                _drvGrp.Sel.Clear();
            }
            UpdateGroupBar(_drvGrp);

            if (DrvMain.Children.Count == 0)
                DrvMain.Children.Add(DrvErrorRow("Отдельных драйверов от производителей не найдено. Доступные обновления драйверов можно проверить в разделе «Обновления Windows».", null));

            if (listFailed) Note("Список драйверов не получен", "bad");
            else if (problems.Count == 0)
            {
                Note("Ошибок устройств не обнаружено", "ok");
                _driversHealthSev = 0;
                RefreshHomeStatusFromCache();
            }
            else
            {
                Note($"Требуют внимания: {problems.Count}", "warn");
                _driversHealthSev = 2;
                RefreshHomeStatusFromCache();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Драйверы: " + ex.Message); Log.Skip(ex.ToString());
            Note("Не получилось проверить драйверы", "bad");
            DrvMain.Children.Clear();
            DrvMain.Children.Add(DrvErrorRow("Не получилось проверить драйверы. Попробуйте ещё раз.", () => { _drvBuilt = false; return BuildDriversAsync(); }));
        }
        finally { SetOwn(BtnDrvRefresh, true); _drvSearching = false; }
    }

    /// <summary>Строка вместо пустой страницы: что случилось и (если есть) «Повторить».</summary>
    private Border DrvErrorRow(string text, Func<Task>? retry)
    {
        var row = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var dp = new DockPanel();
        if (retry != null)
        {
            var btn = new Button { Content = "Повторить", Style = (Style)FindResource("Outline"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            btn.Click += (_, _) => Fire(retry, "Драйверы");
            DockPanel.SetDock(btn, Dock.Right);
            dp.Children.Add(btn);
        }
        dp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = B(retry != null ? "Warn" : "Sub") });
        row.Child = dp;
        return row;
    }

    // Shared helpers still used by MainWindow.WinUpdate.cs
    private (StackPanel Section, Border Panel, StackPanel Body) DrvSection(string title, string glyph, string? hint = null, string? countBadge = null)
    {
        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, hint != null ? 4 : 8) };
        if (!string.IsNullOrEmpty(glyph))
        {
            head.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                Foreground = B("Accent"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
        }
        head.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrEmpty(countBadge))
        {
            head.Children.Add(new TextBlock
            {
                Text = "· " + countBadge,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Accent"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        section.Children.Add(head);
        if (!string.IsNullOrEmpty(hint))
        {
            section.Children.Add(new TextBlock
            {
                Text = Typo.Nbsp(hint),
                Style = (Style)FindResource("SubText"),
                FontSize = 12,
                Margin = new Thickness(2, 0, 2, 10),
                MaxWidth = 680,
                HorizontalAlignment = HorizontalAlignment.Left
            });
        }
        var body = new StackPanel();
        var panel = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4, 2, 4, 2),
            Child = body
        };
        section.Children.Add(panel);
        return (section, panel, body);
    }

    private static void TrimLastDivider(Panel body)
    {
        for (int i = body.Children.Count - 1; i >= 0; i--)
        {
            if (body.Children[i] is Border b && b.Visibility == Visibility.Visible)
            {
                b.BorderThickness = new Thickness(0);
                break;
            }
            if (body.Children[i] is Panel nested && nested.Visibility == Visibility.Visible && nested.Children.Count > 0)
            {
                TrimLastDivider(nested);
                break;
            }
        }
    }

    private Border RailDivider() => new()
    {
        Height = 1,
        Background = B("Line"),
        Margin = new Thickness(0, 18, 0, 18)
    };
}
