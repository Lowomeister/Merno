// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

public partial class MainWindow
{
    // ───────── ШАГ 1: ОПТИМИЗАЦИЯ ─────────
    private void BuildStep1ModeCards(StackPanel host)
    {
        host.Children.Add(new TextBlock { Text = "РЕЖИМ ОПТИМИЗАЦИИ", Style = (Style)FindResource("RailSecTitle"), Margin = new Thickness(0, 0, 0, 8) });
        var modesGrid = new UniformGrid { Columns = _frCompactModes ? 1 : 3, Margin = new Thickness(0, 0, _frCompactModes ? 0 : -10, 8) };
        var defs = new (string Id, string Name, string Badge, string Desc)[]
        {
            ("rec", "Обычный", "По умолчанию", "Отключает часть телеметрии, рекламных блоков и фоновых задач. Подойдёт большинству."),
            ("gaming", "Игровой", "Для игр", "Добавляет настройки для игр и питания. Прирост кадров не гарантируется."),
            ("custom", "Свой набор", "Вручную", "Выбери пункты с нуля, сохрани в файл или загрузи готовый набор.")
        };

        for (int i = 0; i < defs.Length; i++)
        {
            var d = defs[i];
            bool active = _frMode == d.Id;
            int count = FrModeTweaks(d.Id).Count;

            var card = new Border
            {
                Background = active ? B("AccentSoft") : B("Panel"),
                BorderBrush = active ? B("Accent") : B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 13, 14, 13),
                Margin = new Thickness(0, 0, _frCompactModes ? 0 : 10, 8),
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = true
            };
            var sp = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var chip = new Border
            {
                Background = active ? B("AccentSoft") : B("Bg"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = d.Badge, FontSize = 11, Foreground = active ? B("Accent") : B("Sub"), FontWeight = FontWeights.Medium }
            };
            DockPanel.SetDock(chip, Dock.Right);
            top.Children.Add(chip);
            top.Children.Add(new TextBlock { Text = d.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(top);

            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(d.Desc), Style = (Style)FindResource("SubText"), FontSize = 12, LineHeight = 18 });

            var modePlan = active
                ? BuildFirstRunPlan()
                : d.Id == "custom"
                    ? FirstRunPlan.Build(
                        Array.Empty<Tweak>(),
                        Array.Empty<Tweak>(),
                        Array.Empty<Tweak>(),
                        Array.Empty<AppItem>(),
                        Array.Empty<AppItem>(),
                        restorePointRequested: false,
                        installDrivers: false,
                        muteGpuSound: false,
                        installWindowsUpdates: false,
                        skippedSteps: null)
                    : FirstRunPlan.Build(
                        FrModeTweaks(d.Id),
                        FrSelectedLookItems(),
                        FrSelectedDebloatItems(),
                        FrSelectedRuntimeItems(),
                        FrDefaultAppItemsForMode(d.Id),
                        restorePointRequested: _frRestorePoint,
                        installDrivers: _frDriversWu,
                        muteGpuSound: _frHasGpuSoundOption && _frMuteGpuSound,
                        installWindowsUpdates: _frWinUpdates,
                        skippedSteps: _frSkipped);
            var modeOverview = modePlan.BuildOverview(_frSkipped);
            var modeSummary = d.Id == "custom" && !active
                ? "Старт с нуля · свой набор или импорт из файла"
                : $"1. Оптимизация: {modeOverview[0].ItemCount} · 2. Внешний вид и очистка: {modeOverview[1].ItemCount} · 3. Компоненты и программы: {modeOverview[2].ItemCount} · 4. Драйверы и обновления: {modeOverview[3].ItemCount}";
            sp.Children.Add(new TextBlock
            {
                Text = modeSummary,
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = active ? B("Accent") : B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0)
            });
            card.Child = sp;

            card.MouseEnter += (_, _) => { if (!active) card.Background = B("CardHover"); };
            card.MouseLeave += (_, _) => { if (!active) card.Background = B("Panel"); };
            card.MouseLeftButtonUp += (_, _) =>
            {
                FrAutoUnskip(0);
                if (_frMode != d.Id)
                {
                    bool wasCustom = _frMode == "custom";
                    _frMode = d.Id;
                    _frPresetSkippedIrreversible.Clear();
                    if (d.Id == "custom")
                    {
                        ApplyFirstRunEmptyCustomMode();
                        _frTweaksExpanded = true;
                    }
                    else if (wasCustom)
                    {
                        ApplyFirstRunDefaultsForStandardMode();
                    }
                    else
                    {
                        _frDisabledModeTweaks.Clear();
                        ApplyFirstRunModeApps(d.Id);
                    }
                }
                RenderFirstRunAll();
            };
            modesGrid.Children.Add(card);
        }
        host.Children.Add(modesGrid);

        if (_frMode == "custom")
        {
            var customBar = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var cdp = new DockPanel();
            var cBtns = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(cBtns, Dock.Right);

            var loadBtn = new Button { Content = "Загрузить из файла", Style = (Style)FindResource("Outline"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
            loadBtn.Click += (_, _) => Fire(() => ImportFirstRunPresetDialogAsync(navigateToWizard: false), "Загрузка набора настроек");
            var saveBtn = new Button { Content = "Сохранить в файл", Style = (Style)FindResource("Ghost"), Padding = new Thickness(12, 5, 12, 5) };
            saveBtn.Click += (_, _) => ExportFirstRunPresetDialog();

            cBtns.Children.Add(loadBtn);
            cBtns.Children.Add(saveBtn);
            cdp.Children.Add(cBtns);
            cdp.Children.Add(new TextBlock
            {
                Text = "Свой набор: отметь нужные пункты на четырёх этапах с нуля или загрузи сохранённый файл настроек Merno.",
                FontSize = 12,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            });
            customBar.Child = cdp;
            host.Children.Add(customBar);
        }
    }

    private void BuildStep1Optimize(StackPanel host)
    {
        // Раскрывашка списка твиков режима с галочками
        var allModeTweaks = FrModeTweaks();
        var activeCount = FrActiveModeTweaks().Count;
        string modeLabel = _frMode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };

        var expBox = new Border
        {
            Style = (Style)FindResource("GroupedSurface"),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var expStack = new StackPanel();
        var expHead = new Border { Padding = new Thickness(14, 11, 14, 11), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        var expDp = new DockPanel();
        var toggleTb = new TextBlock
        {
            Text = _frTweaksExpanded ? "Свернуть ▲" : "Показать и настроить ▼",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = B("Accent"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(toggleTb, Dock.Right);
        expDp.Children.Add(toggleTb);

        var leftHead = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftHead.Children.Add(new TextBlock { Text = $"Что войдёт в режим «{modeLabel}»", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
        leftHead.Children.Add(new TextBlock { Text = $"Выбрано {activeCount} из {allModeTweaks.Count}", FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(10, 1, 0, 0) });
        expDp.Children.Add(leftHead);
        expHead.Child = expDp;
        expHead.MouseLeftButtonUp += (_, _) => { _frTweaksExpanded = !_frTweaksExpanded; RenderStepBody(); };
        expStack.Children.Add(expHead);

        if (_frTweaksExpanded)
        {
            var listWrap = new StackPanel();
            foreach (var t in allModeTweaks)
            {
                var tweak = t;
                var row = new Border
                {
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(14, 9, 14, 9),
                    Cursor = Cursors.Hand,
                    Background = Brushes.Transparent
                };
                var dp = new DockPanel();
                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = !_frDisabledModeTweaks.Contains(tweak.Id),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 12, 0)
                };
                cb.Checked += (_, _) => { FrAutoUnskip(0); _frDisabledModeTweaks.Remove(tweak.Id); RenderPlanSide(); RenderStepper(); };
                cb.Unchecked += (_, _) => { FrAutoUnskip(0); _frDisabledModeTweaks.Add(tweak.Id); RenderPlanSide(); RenderStepper(); };
                row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && IsInside(fe, cb))) cb.IsChecked = cb.IsChecked != true; };
                DockPanel.SetDock(cb, Dock.Left);
                dp.Children.Add(cb);

                var tsp = new StackPanel();
                tsp.Children.Add(new TextBlock { Text = tweak.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrWhiteSpace(tweak.Desc))
                    tsp.Children.Add(new TextBlock { Text = Typo.Nbsp(tweak.Desc), Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
                dp.Children.Add(tsp);
                row.Child = dp;
                listWrap.Children.Add(row);
            }
            expStack.Children.Add(listWrap);
        }

        expBox.Child = expStack;
        host.Children.Add(expBox);

        // Точка восстановления
        host.Children.Add(FrPlateCheck(
            "Создать точку восстановления перед важными изменениями",
            "Сработает, если в плане есть драйверы или системные правки. Обычные настройки и так откатываются в Merno.",
            _frRestorePoint,
            on => { FrAutoUnskip(0); _frRestorePoint = on; RenderPlanSide(); RenderStepper(); }));
    }

    // ───────── ШАГ 2: ВНЕШНИЙ ВИД И ОЧИСТКА ─────────
    private void BuildStep2LookAndDebloat(StackPanel host)
    {
        host.Children.Add(FrGroupHeader("Внешний вид и удобство", null));
        var lookTodo = _frLookTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id)).ToList();
        if (lookTodo.Count == 0)
        {
            host.Children.Add(new TextBlock { Text = "Все настройки внешнего вида уже применены.", Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 0, 0, 14) });
        }
        else
        {
            foreach (var t in lookTodo)
            {
                var tw = t;
                host.Children.Add(FrPlateCheck(tw.Name, tw.Desc, _frSelectedLook.Contains(tw.Id), on =>
                {
                    FrAutoUnskip(1);
                    if (on) _frSelectedLook.Add(tw.Id); else _frSelectedLook.Remove(tw.Id);
                    RenderPlanSide(); RenderStepper();
                }));
            }
        }

        host.Children.Add(FrGroupHeader("Встроенные приложения Windows", "Удаление нельзя отменить в «Откате изменений»", warn: true, topMargin: 14));
        if (_frPresetSkippedIrreversible.Count > 0)
        {
            var note = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Warn"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 10)
            };
            note.Child = new TextBlock
            {
                Text = Typo.Nbsp("Из загруженного файла не отмечены автоматически необратимые действия: " +
                                 string.Join(", ", _frPresetSkippedIrreversible) +
                                 ". Если они нужны, отметь их вручную ниже."),
                FontSize = 12,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap
            };
            host.Children.Add(note);
        }
        var debTodo = _frDebloatTweaks.Where(t => !_frAppliedTweaks.Contains(t.Id)).ToList();
        if (debTodo.Count == 0)
        {
            host.Children.Add(new TextBlock { Text = "Встроенные приложения из списка уже удалены.", Style = (Style)FindResource("SubText") });
        }
        else
        {
            foreach (var t in debTodo)
            {
                var tw = t;
                host.Children.Add(FrPlateCheck(tw.Name, tw.Desc, _frSelectedDebloat.Contains(tw.Id), on =>
                {
                    FrAutoUnskip(1);
                    if (on) _frSelectedDebloat.Add(tw.Id); else _frSelectedDebloat.Remove(tw.Id);
                    RenderPlanSide(); RenderStepper();
                }));
            }
        }
    }

    // ───────── ШАГ 3: КОМПОНЕНТЫ И ПРОГРАММЫ ─────────
    private void BuildStep3RuntimeAndApps(StackPanel host)
    {
        // 1. Блок «Базовые компоненты»
        int rtMissing = _frBaseRuntimes.Count(r => !_frInstalledApps.Contains(r.name));
        int rtSelected = FrSelectedRuntimeItems().Count;

        var rtBox = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 12),
            SnapsToDevicePixels = true
        };
        var rtStack = new StackPanel();
        var rtTop = new DockPanel { Margin = new Thickness(14, 11, 14, 11) };

        var rtToggle = new Button
        {
            Content = _frRuntimesExpanded ? "Свернуть" : "Состав",
            Style = (Style)FindResource("Link"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        rtToggle.Click += (_, _) => { _frRuntimesExpanded = !_frRuntimesExpanded; RenderStepBody(); };
        DockPanel.SetDock(rtToggle, Dock.Right);
        rtTop.Children.Add(rtToggle);

        var rtCb = new CheckBox
        {
            Style = (Style)FindResource("Check"),
            IsChecked = _frInstallRuntimes && rtMissing > 0,
            IsEnabled = rtMissing > 0,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        rtCb.Checked += (_, _) =>
        {
            FrAutoUnskip(2);
            _frInstallRuntimes = true;
            if (_frSelectedRuntimes.Count == 0)
                foreach (var r in _frBaseRuntimes.Where(x => !_frInstalledApps.Contains(x.name))) _frSelectedRuntimes.Add(r.name);
            RenderFirstRunAll();
        };
        rtCb.Unchecked += (_, _) =>
        {
            FrAutoUnskip(2);
            _frInstallRuntimes = false;
            RenderFirstRunAll();
        };
        DockPanel.SetDock(rtCb, Dock.Left);
        rtTop.Children.Add(rtCb);

        var rtText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var rtTitle = new TextBlock { Text = "Базовые компоненты (Visual C++, DirectX, .NET, WebView2)", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap };
        rtText.Children.Add(rtMissing == 0
            ? new TitleLine(rtTitle, Chip("Уже стоят", "Ok"))
            : new TitleLine(rtTitle, Chip("Рекомендуем", "Accent")));
        rtText.Children.Add(new TextBlock
        {
            Text = rtMissing == 0
                ? "Все базовые компоненты уже установлены на этом компьютере."
                : $"Чтобы игры и программы запускались без ошибок отсутствующих DLL (выбрано {rtSelected} из {rtMissing}).",
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0)
        });
        rtTop.Children.Add(rtText);
        rtStack.Children.Add(rtTop);

        if (_frRuntimesExpanded)
        {
            foreach (var rt in _frBaseRuntimes)
            {
                var item = rt;
                bool inst = _frInstalledApps.Contains(item.name);
                var row = new Border
                {
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(14, 8, 14, 8),
                    Background = B("Bg")
                };
                var dp = new DockPanel();
                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = !inst && _frInstallRuntimes && _frSelectedRuntimes.Contains(item.name),
                    IsEnabled = !inst,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                cb.Checked += (_, _) =>
                {
                    FrAutoUnskip(2);
                    _frInstallRuntimes = true;
                    _frSelectedRuntimes.Add(item.name);
                    RenderFirstRunAll();
                };
                cb.Unchecked += (_, _) =>
                {
                    FrAutoUnskip(2);
                    _frSelectedRuntimes.Remove(item.name);
                    if (_frSelectedRuntimes.Count == 0) _frInstallRuntimes = false;
                    RenderFirstRunAll();
                };
                DockPanel.SetDock(cb, Dock.Left);
                dp.Children.Add(cb);
                var sp = new StackPanel();
                var nm = new TextBlock { Text = item.name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = inst ? B("Sub") : B("Text") };
                sp.Children.Add(inst ? new TitleLine(nm, Chip("Установлен", "Ok")) : new TitleLine(nm));
                if (!string.IsNullOrWhiteSpace(item.desc))
                    sp.Children.Add(new TextBlock { Text = Typo.Nbsp(FirstPhrase(item.desc)), Style = (Style)FindResource("SubText"), FontSize = 12 });
                dp.Children.Add(sp);
                row.Child = dp;
                rtStack.Children.Add(row);
            }
        }
        rtBox.Child = rtStack;
        host.Children.Add(rtBox);

        if (!_frWingetOk)
            host.Children.Add(WingetBanner());

        // 2. Строка поиска по каталогу Merno + «Найти в winget»
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var wgBtn = new Button
        {
            Content = _frWingetSearching ? "Ищу…" : "Найти в winget",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(13, 7, 13, 7),
            Margin = new Thickness(8, 0, 0, 0),
            IsEnabled = !_frWingetSearching && _frSearchQuery.Trim().Length >= 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(wgBtn, Dock.Right);
        searchRow.Children.Add(wgBtn);

        var searchGrid = new Grid { Height = 38 };

        var searchBox = new TextBox
        {
            Style = (Style)FindResource("SearchBox"),
            Text = _frSearchQuery,
            Padding = new Thickness(36, 0, 34, 0),
            ToolTip = "Например: PotPlayer, Brave, OBS"
        };

        var searchIco = new TextBlock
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
            Text = "Поиск программы или winget",
            Foreground = B("Sub"),
            Opacity = 0.7,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(40, 0, 36, 0),
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Visible : Visibility.Collapsed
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
            ToolTip = "Очистить поиск (Esc)",
            Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Collapsed : Visibility.Visible
        };

        searchGrid.Children.Add(searchBox);
        searchGrid.Children.Add(searchIco);
        searchGrid.Children.Add(searchHint);
        searchGrid.Children.Add(clearBtn);
        searchRow.Children.Add(searchGrid);
        host.Children.Add(searchRow);

        var appsBody = new StackPanel();
        host.Children.Add(appsBody);

        void RefreshAppsArea()
        {
            appsBody.Children.Clear();
            string q = _frSearchQuery.Trim();
            bool isSearching = q.Length > 0;

            // Блок «Выбрано из поиска» (когда поиск очищен или всегда сверху)
            if (_frSearchPickedApps.Count > 0)
            {
                appsBody.Children.Add(FrGroupHeader($"Выбрано из поиска · {_frSearchPickedApps.Count}", null, accent: true, topMargin: 0));
                var pickedGrid = new UniformGrid { Columns = _frCompactApps ? 1 : 2, Margin = new Thickness(0, 0, 0, 10) };
                foreach (var item in _frSearchPickedApps.Values.ToList())
                {
                    var key = item.winget ?? item.name;
                    pickedGrid.Children.Add(FrAppTile(item, isSelected: true, isInstalled: false, highlight: true, badgeText: "winget", onToggle: on =>
                    {
                        FrAutoUnskip(2);
                        if (!on) _frSearchPickedApps.Remove(key);
                        RefreshAppsArea(); RenderPlanSide(); RenderStepper();
                    }));
                }
                appsBody.Children.Add(pickedGrid);
            }

            if (isSearching)
            {
                // Локальные совпадения из всего каталога (35 программ)
                var localMatches = _frAllMainApps
                    .Where(a => (a.name?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
                                || (a.desc?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)
                                || (a.category?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false))
                    .ToList();

                if (localMatches.Count > 0)
                {
                    appsBody.Children.Add(FrGroupHeader($"В каталоге Merno · {localMatches.Count}", null, topMargin: 2));
                    var g = new UniformGrid { Columns = _frCompactApps ? 1 : 2, Margin = new Thickness(0, 0, 0, 10) };
                    foreach (var a in localMatches)
                    {
                        var app = a;
                        bool inst = _frInstalledApps.Contains(app.name);
                        bool sel = !inst && _frSelectedCatalogApps.Contains(app.name);
                        g.Children.Add(FrAppTile(app, sel, inst, highlight: false, badgeText: app.category, onToggle: on =>
                        {
                            FrAutoUnskip(2);
                            if (on) _frSelectedCatalogApps.Add(app.name); else _frSelectedCatalogApps.Remove(app.name);
                            RenderPlanSide(); RenderStepper();
                        }));
                    }
                    appsBody.Children.Add(g);
                }

                // Результаты из winget (дедупликация по winget Id с локальными совпадениями)
                var localWingetIds = new HashSet<string>(
                    localMatches.Where(a => !string.IsNullOrWhiteSpace(a.winget)).Select(a => a.winget!),
                    StringComparer.OrdinalIgnoreCase);
                var dedupWinget = _frWingetResults
                    .Where(a => !Apps.IsYandex(a.name ?? "") && !Apps.IsYandex(a.winget ?? "")
                                && (string.IsNullOrWhiteSpace(a.winget) || !localWingetIds.Contains(a.winget!)))
                    .GroupBy(a => a.winget ?? a.name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();

                if (_frWingetSearching)
                {
                    appsBody.Children.Add(FrGroupHeader("Результаты из winget", null, topMargin: 2));
                    var spinRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 2, 0, 8) };
                    spinRow.Children.Add(new ProgressBar { IsIndeterminate = true, Width = 54, Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
                    spinRow.Children.Add(new TextBlock { Text = $"Ищу «{q}» в winget…", Style = (Style)FindResource("SubText"), VerticalAlignment = VerticalAlignment.Center });
                    appsBody.Children.Add(spinRow);
                }
                else if (!string.IsNullOrEmpty(_frWingetSearchNote))
                {
                    appsBody.Children.Add(FrGroupHeader("Результаты из winget", null, topMargin: 2));
                    appsBody.Children.Add(new TextBlock { Text = _frWingetSearchNote, Style = (Style)FindResource("SubText"), Margin = new Thickness(2, 2, 0, 8) });
                }
                else if (dedupWinget.Count > 0)
                {
                    appsBody.Children.Add(FrGroupHeader($"Результаты из winget · {dedupWinget.Count}", null, topMargin: 2));
                    var wgGrid = new UniformGrid { Columns = _frCompactApps ? 1 : 2, Margin = new Thickness(0, 0, 0, 8) };
                    foreach (var a in dedupWinget.Take(10))
                    {
                        var app = a;
                        var key = app.winget ?? app.name;
                        bool sel = _frSearchPickedApps.ContainsKey(key);
                        wgGrid.Children.Add(FrAppTile(app, sel, isInstalled: false, highlight: sel, badgeText: "winget", onToggle: on =>
                        {
                            FrAutoUnskip(2);
                            if (on) _frSearchPickedApps[key] = app; else _frSearchPickedApps.Remove(key);
                            RefreshAppsArea(); RenderPlanSide(); RenderStepper();
                        }));
                    }
                    appsBody.Children.Add(wgGrid);
                }
                else if (localMatches.Count == 0 && q.Length < 2)
                {
                    appsBody.Children.Add(new TextBlock
                    {
                        Text = "Введи минимум 2 символа для поиска в winget.",
                        Style = (Style)FindResource("SubText"),
                        Margin = new Thickness(2, 4, 0, 8)
                    });
                }
                return;
            }

            // Популярные программы (14 штук: базовые + стандарты профилей)
            int popSel = _frPopularApps.Count(a => !_frInstalledApps.Contains(a.name) && _frSelectedCatalogApps.Contains(a.name));
            var headDp = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);
            var btnPop = new Button { Content = "Отметить стандарт профиля", Style = (Style)FindResource("Link"), FontSize = 12, Margin = new Thickness(0, 0, 14, 0) };
            btnPop.Click += (_, _) =>
            {
                FrAutoUnskip(2);
                var presetNames = new HashSet<string>(
                    _frMode == "custom" ? FrOrdinaryAppNames : FrDefaultAppNamesForMode(_frMode),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var a in _frPopularApps.Where(x => !_frInstalledApps.Contains(x.name)))
                    if (presetNames.Contains(a.name))
                        _frSelectedCatalogApps.Add(a.name);
                RefreshAppsArea(); RenderPlanSide(); RenderStepper();
            };
            var btnClear = new Button { Content = "Снять все", Style = (Style)FindResource("Link"), Foreground = B("Sub"), FontSize = 12 };
            btnClear.Click += (_, _) =>
            {
                FrAutoUnskip(2);
                _frSelectedCatalogApps.Clear();
                _frSearchPickedApps.Clear();
                RefreshAppsArea(); RenderPlanSide(); RenderStepper();
            };
            actions.Children.Add(btnPop);
            actions.Children.Add(btnClear);
            headDp.Children.Add(actions);
            headDp.Children.Add(new TextBlock
            {
                Text = $"ПОПУЛЯРНЫЕ ПРОГРАММЫ · ВЫБРАНО {popSel}",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            });
            appsBody.Children.Add(headDp);

            var grid = new UniformGrid { Columns = _frCompactApps ? 1 : 2 };
            foreach (var a in _frPopularApps)
            {
                var app = a;
                bool inst = _frInstalledApps.Contains(app.name);
                bool sel = !inst && _frSelectedCatalogApps.Contains(app.name);
                grid.Children.Add(FrAppTile(app, sel, inst, highlight: false, badgeText: ShortAppCat(app.category), onToggle: on =>
                {
                    FrAutoUnskip(2);
                    if (on) _frSelectedCatalogApps.Add(app.name); else _frSelectedCatalogApps.Remove(app.name);
                    RefreshAppsArea(); RenderPlanSide(); RenderStepper();
                }));
            }
            appsBody.Children.Add(grid);

            var moreLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 10, 0, 0) };
            moreLine.Children.Add(new TextBlock { Text = "Нужны другие программы? Полный каталог в разделе ", Style = (Style)FindResource("SubText"), FontSize = 12 });
            var moreLink = new Button { Content = "«Программы»", Style = (Style)FindResource("Link"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            moreLink.Click += (_, _) => ShowPageByName("PageApps");
            moreLine.Children.Add(moreLink);
            appsBody.Children.Add(moreLine);
        }

        async Task RunWingetSearchAsync(CancellationToken ct = default)
        {
            string q = _frSearchQuery.Trim();
            if (q.Length < 2 || ct.IsCancellationRequested) return;
            if (Apps.IsYandex(q))
            {
                _frWingetResults.Clear();
                _frWingetSearchNote = "Ничего не найдено.";
                RefreshAppsArea();
                return;
            }
            if (!_frWingetOk)
            {
                _frWingetResults.Clear();
                _frWingetSearchNote = "Установщик winget ещё не стоит: Merno поставит его при запуске мастера, а пока можно выбрать программы из каталога.";
                RefreshAppsArea();
                return;
            }
            int sgen = ++_frWingetSearchGen;
            _frWingetSearching = true;
            _frWingetSearchNote = null;
            wgBtn.Content = "Ищу…";
            wgBtn.IsEnabled = false;
            RefreshAppsArea();
            try
            {
                var found = await Task.Run(() => Apps.Search(q) ?? new List<AppItem>(), ct);
                if (ct.IsCancellationRequested || sgen != _frWingetSearchGen) return;
                _frWingetResults = found
                    .Where(a => !Apps.IsYandex(a.name ?? "") && !Apps.IsYandex(a.winget ?? ""))
                    .GroupBy(a => a.winget ?? a.name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .ToList();
                if (_frWingetResults.Count == 0) _frWingetSearchNote = $"В winget по запросу «{q}» ничего не нашлось.";
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                if (sgen != _frWingetSearchGen) return;
                Log.Warn("Поиск в мастере: " + ex.Message);
                _frWingetSearchNote = "Не удалось выполнить поиск в winget. Попробуй ещё раз.";
            }
            finally
            {
                if (sgen == _frWingetSearchGen)
                {
                    _frWingetSearching = false;
                    wgBtn.Content = "Найти в winget";
                    wgBtn.IsEnabled = _frSearchQuery.Trim().Length >= 2;
                    RefreshAppsArea();
                }
            }
        }

        async void ScheduleWingetDebounce()
        {
            _frWingetDebounceCts?.Cancel();
            _frWingetDebounceCts?.Dispose();
            _frWingetDebounceCts = null;
            string q = _frSearchQuery.Trim();
            if (q.Length < 2) return;
            var cts = new CancellationTokenSource();
            _frWingetDebounceCts = cts;
            try
            {
                await Task.Delay(450, cts.Token);
                if (!cts.Token.IsCancellationRequested)
                    await RunWingetSearchAsync(cts.Token);
            }
            catch (OperationCanceledException) { }
        }

        searchBox.TextChanged += (_, _) =>
        {
            _frSearchQuery = searchBox.Text;
            searchHint.Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Visible : Visibility.Collapsed;
            clearBtn.Visibility = string.IsNullOrEmpty(_frSearchQuery) ? Visibility.Collapsed : Visibility.Visible;
            wgBtn.IsEnabled = !_frWingetSearching && _frSearchQuery.Trim().Length >= 2;
            _frWingetResults.Clear();
            _frWingetSearchNote = null;
            RefreshAppsArea();
            ScheduleWingetDebounce();
        };
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _frSearchQuery.Trim().Length >= 2)
            {
                e.Handled = true;
                _frWingetDebounceCts?.Cancel();
                _ = RunWingetSearchAsync();
            }
            else if (e.Key == Key.Escape && !string.IsNullOrEmpty(_frSearchQuery)) { searchBox.Text = ""; e.Handled = true; }
        };
        clearBtn.Click += (_, _) => { _frWingetDebounceCts?.Cancel(); searchBox.Text = ""; searchBox.Focus(); };
        wgBtn.Click += (_, _) => { _frWingetDebounceCts?.Cancel(); _ = RunWingetSearchAsync(); };

        RefreshAppsArea();
    }

    private static string ShortAppCat(string? cat) => cat switch
    {
        "Браузеры и общение" => "Интернет",
        "Игры и медиа" or "Игры и лаунчеры" => "Игры",
        "Полезные утилиты" => "Утилиты",
        "Железо и диагностика" => "Железо",
        "Сеть и приватность" => "Сеть",
        "Для разработчиков" => "Разработка",
        _ => cat ?? ""
    };

    private Border FrAppTile(AppItem a, bool isSelected, bool isInstalled, bool highlight, string? badgeText, Action<bool> onToggle)
    {
        var row = new Border
        {
            Background = highlight ? B("AccentSoft") : B("Panel"),
            BorderBrush = highlight ? B("Accent") : B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 8, 11, 8),
            Margin = new Thickness(0, 0, 8, 8),
            Cursor = isInstalled ? Cursors.Arrow : Cursors.Hand,
            Opacity = isInstalled ? 0.72 : 1.0,
            ToolTip = string.IsNullOrEmpty(a.desc) ? a.winget : Typo.Nbsp(a.desc),
            SnapsToDevicePixels = true
        };
        var dp = new DockPanel();
        var cb = new CheckBox
        {
            Style = (Style)FindResource("Check"),
            IsChecked = isSelected,
            IsEnabled = !isInstalled,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        cb.Checked += (_, _) => onToggle(true);
        cb.Unchecked += (_, _) => onToggle(false);
        if (!isInstalled)
        {
            row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && IsInside(fe, cb))) cb.IsChecked = cb.IsChecked != true; };
            row.MouseEnter += (_, _) => { if (!highlight) row.Background = B("CardHover"); };
            row.MouseLeave += (_, _) => { if (!highlight) row.Background = B("Panel"); };
        }
        DockPanel.SetDock(cb, Dock.Left);
        dp.Children.Add(cb);

        var icon = AppIcon(a, size: 26);
        if (icon is FrameworkElement feIcon) feIcon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(icon, Dock.Left);
        dp.Children.Add(icon);

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel();
        if (isInstalled)
        {
            var instChip = Chip("Установлена", "Ok");
            DockPanel.SetDock(instChip, Dock.Right);
            top.Children.Add(instChip);
        }
        else if (!string.IsNullOrWhiteSpace(badgeText))
        {
            var catTb = new TextBlock { Text = badgeText, FontSize = 11, Foreground = B("Sub"), Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(catTb, Dock.Right);
            top.Children.Add(catTb);
        }
        top.Children.Add(new TextBlock { Text = a.name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
        sp.Children.Add(top);

        string sub = !string.IsNullOrWhiteSpace(a.desc) ? FirstPhrase(a.desc) : (a.winget ?? "");
        if (sub.Length > 0)
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), Style = (Style)FindResource("SubText"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
        dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    // ───────── ШАГ 4: ДРАЙВЕРЫ И ОБНОВЛЕНИЯ ─────────
    private void BuildStep4DriversAndUpdates(StackPanel host)
    {
        host.Children.Add(FrPlateCheck(
            "Установить обновления Windows",
            "Найдёт и установит доступные обновления Windows. Может занять 15–30 минут и потребовать перезагрузки.",
            _frWinUpdates,
            on => { FrAutoUnskip(3); _frWinUpdates = on; RenderPlanSide(); RenderStepper(); },
            badgeText: "Ориентир: 15–30 мин · перезагрузка",
            badgeTone: "Warn"));

        host.Children.Add(FrPlateCheck(
            "Проверить и установить драйверы через Windows Update",
            "Проверит и установит доступные драйверы, которые Windows предлагает для устройств. Время зависит от числа обновлений.",
            _frDriversWu,
            on => { FrAutoUnskip(3); _frDriversWu = on; RenderPlanSide(); RenderStepper(); }));

        if (_frHasGpuSoundOption)
        {
            host.Children.Add(FrPlateCheck(
                "Отключить звук через монитор или телевизор (HDMI/DisplayPort)",
                "Отключит аудиовыход видеокарты после установки драйверов. Если звук идёт через встроенные динамики монитора или телевизора, он пропадёт. Вернуть можно в «Драйверы» → «Звук».",
                _frMuteGpuSound,
                on => { FrAutoUnskip(3); _frMuteGpuSound = on; RenderPlanSide(); RenderStepper(); }));
        }

        // Быстрые переходы (вне очереди)
        var fastMons = _frMonitors.Where(m => m.CanFaster).ToList();
        string gpuName = (_ctx.S?.Gpu ?? "").Trim();
        if (gpuName.Length > 0 || fastMons.Count > 0)
        {
            host.Children.Add(FrGroupHeader("Сделать отдельно (быстрые переходы)", null, topMargin: 12));

            if (gpuName.Length > 0)
            {
                var openDrv = new Button { Content = "Открыть «Драйверы»", Style = (Style)FindResource("Outline"), Padding = new Thickness(12, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center };
                openDrv.Click += (_, _) => ShowPageByName("PageDrivers");
                host.Children.Add(FrHintActionCard(
                    $"Видеокарта: {gpuName}",
                    "Драйвер видеокарты лучше обновлять со страницы производителя. Рекомендуемые Merno версии есть в разделе «Драйверы».",
                    openDrv, warn: false));
            }

            foreach (var m in fastMons)
            {
                var openMon = new Button { Content = "Открыть «Монитор»", Style = (Style)FindResource("Outline"), Padding = new Thickness(12, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center };
                openMon.Click += (_, _) => ShowPageByName("Monitor");
                host.Children.Add(FrHintActionCard(
                    $"{m.Name}: сейчас {m.Now}\u00A0Гц, доступно до {m.Max}\u00A0Гц",
                    "После переустановки Windows часто сбрасывает герцовку. Меняется отдельно, чтобы сразу проверить картинку.",
                    openMon, warn: true));
            }
        }
    }

    private void RenderPlanOverview()
    {
        if (_frOverviewHost == null) return;
        _frOverviewHost.Children.Clear();

        var plan = BuildFirstRunPlan();
        var overview = plan.BuildOverview(_frSkipped);
        string modeName = _frMode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };
        int totalActions = plan.TotalActionCount;

        var surface = new Border { Style = (Style)FindResource("GroupedSurface") };
        var stack = new StackPanel();

        var head = new Border
        {
            Padding = new Thickness(14, 11, 14, 11),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent
        };
        var headDp = new DockPanel();
        var toggleTb = new TextBlock
        {
            Text = _frOverviewExpanded ? "Свернуть ▲" : "Показать все 4 этапа ▼",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = B("Accent"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(toggleTb, Dock.Right);
        headDp.Children.Add(toggleTb);

        var leftHead = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftHead.Children.Add(new TextBlock
        {
            Text = "Общий план настройки",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            VerticalAlignment = VerticalAlignment.Center
        });
        leftHead.Children.Add(new Border
        {
            Background = B("AccentSoft"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"Режим: {modeName}",
                FontSize = 11,
                FontWeight = FontWeights.Medium,
                Foreground = B("Accent")
            }
        });
        leftHead.Children.Add(new TextBlock
        {
            Text = totalActions > 0 ? $"Действий: {totalActions}" : "Ничего не выбрано",
            FontSize = 12,
            Foreground = B("Sub"),
            Margin = new Thickness(10, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        headDp.Children.Add(leftHead);
        head.Child = headDp;
        head.MouseLeftButtonUp += (_, _) =>
        {
            _frOverviewExpanded = !_frOverviewExpanded;
            RenderPlanOverview();
        };
        stack.Children.Add(head);

        if (_frOverviewExpanded)
        {
            for (int i = 0; i < overview.Count; i++)
            {
                var stage = overview[i];
                bool isCurrent = stage.StepIndex == _frStep;
                var row = new Border
                {
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(14, 10, 14, 10),
                    Background = isCurrent ? B("Surface2") : Brushes.Transparent,
                    Opacity = stage.IsSkipped ? 0.6 : 1.0
                };

                var rowSp = new StackPanel();
                var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

                if (stage.IsSkipped)
                {
                    var skippedChip = Chip("Пропущен", "Sub");
                    DockPanel.SetDock(skippedChip, Dock.Right);
                    top.Children.Add(skippedChip);
                }
                else if (isCurrent)
                {
                    var curChip = Chip("Текущий этап", "Accent");
                    DockPanel.SetDock(curChip, Dock.Right);
                    top.Children.Add(curChip);
                }
                else
                {
                    int target = stage.StepIndex;
                    var goBtn = new Button
                    {
                        Content = "Настроить →",
                        Style = (Style)FindResource("Ghost"),
                        Padding = new Thickness(8, 2, 8, 2),
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    goBtn.Click += (_, _) => FrGoStep(target);
                    DockPanel.SetDock(goBtn, Dock.Right);
                    top.Children.Add(goBtn);
                }

                top.Children.Add(new TextBlock
                {
                    Text = stage.Title,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = isCurrent ? B("Accent") : B("Text"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                rowSp.Children.Add(top);

                if (stage.IsSkipped)
                {
                    rowSp.Children.Add(new TextBlock
                    {
                        Text = "Этап пропущен, действия не выполнятся.",
                        FontSize = 12,
                        Foreground = B("Sub")
                    });
                }
                else if (stage.Groups.Count == 0)
                {
                    rowSp.Children.Add(new TextBlock
                    {
                        Text = "Действий не запланировано.",
                        FontSize = 12,
                        Foreground = B("Sub")
                    });
                }
                else
                {
                    foreach (var group in stage.Groups)
                    {
                        string tone = group.Kind switch
                        {
                            FirstRunActionKind.Remove => "Warn",
                            FirstRunActionKind.Install => "Ok",
                            FirstRunActionKind.Safety => "Sub",
                            _ => "Accent"
                        };

                        var gSp = new StackPanel { Margin = new Thickness(0, 5, 0, 2) };
                        var gHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                        var badge = Chip($"{group.Label} · {group.Items.Count}", tone);
                        badge.VerticalAlignment = VerticalAlignment.Center;
                        gHead.Children.Add(badge);
                        gSp.Children.Add(gHead);

                        int itemCols = _frCompactModes || group.Items.Count == 1 ? 1 : 2;
                        var itemsGrid = new UniformGrid { Columns = itemCols, Margin = new Thickness(2, 0, 0, 0) };
                        foreach (var itemName in group.Items)
                        {
                            var itemRow = new DockPanel { Margin = new Thickness(0, 1, 14, 1) };
                            var dot = new TextBlock
                            {
                                Text = "•",
                                FontSize = 12,
                                Foreground = B("Accent"),
                                Margin = new Thickness(0, 0, 6, 0),
                                VerticalAlignment = VerticalAlignment.Top
                            };
                            DockPanel.SetDock(dot, Dock.Left);
                            itemRow.Children.Add(dot);
                            itemRow.Children.Add(new TextBlock
                            {
                                Text = itemName,
                                FontSize = 12,
                                Foreground = B("Text"),
                                TextWrapping = TextWrapping.Wrap
                            });
                            itemsGrid.Children.Add(itemRow);
                        }
                        gSp.Children.Add(itemsGrid);
                        rowSp.Children.Add(gSp);
                    }
                }

                row.Child = rowSp;
                stack.Children.Add(row);
            }
        }

        surface.Child = stack;
        _frOverviewHost.Children.Add(surface);
    }

    private static string FormatPlanPreview(IReadOnlyList<string> items, int maxItems = 3)
    {
        if (items.Count == 0) return "";
        if (items.Count <= maxItems) return string.Join(", ", items);
        return $"{string.Join(", ", items.Take(maxItems))} и ещё {items.Count - maxItems}";
    }

    private void UpdateWizardFooter()
    {
        var plan = BuildFirstRunPlan();
        int stages = plan.StageCount;
        int totalActions = plan.TotalActionCount;

        if (_frStartWizardBtn != null)
            _frStartWizardBtn.IsEnabled = stages > 0;

        if (_frWizardMetaTb == null) return;

        if (stages == 0)
        {
            _frWizardMetaTb.Text = "Выбери хотя бы один пункт на любом этапе, чтобы запустить настройку.";
            return;
        }

        var parts = new List<string> { $"В плане: {totalActions} действ. ({stages} этап.)" };
        if (plan.NeedsReboot) parts.Add("потребуется перезагрузка");
        if (plan.HasIrreversibleChanges) parts.Add("удаление встроенных приложений нельзя откатить");
        if (plan.InstallWindowsUpdates) parts.Add("обновления Windows могут занять 15–30 мин");
        parts.Add("настройки Windows можно вернуть позже в «Инструменты» → «Откат изменений»");
        _frWizardMetaTb.Text = Typo.Nbsp(string.Join(" · ", parts) + ".");
    }

}
