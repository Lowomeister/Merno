// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Страница «Удалить программы».
public partial class MainWindow
{
    private List<InstalledApp> _unApps = new();
    private bool _unLoaded;
    private bool _unNavHooked, _unNavigatingIn;
    private long _unSeenMutation = -1;
    private readonly Dictionary<InstalledApp, Border> _unRowByApp = new();
    private readonly List<(string Src, FrameworkElement Header, Border Surface, StackPanel Stack)> _unSourceGroups = new();

    private void EnsureUninstallNavHook()
    {
        if (_unNavHooked) return;
        _unNavHooked = true;
        PageUninstall.IsVisibleChanged += (_, _) =>
        {
            if (PageUninstall.IsVisible) _unNavigatingIn = true;
        };
    }

    private Task BuildUninstallAsync() => BuildUninstallAsync(force: false);

    /// <summary>После установки/удаления приложений другие вкладки «Программ» не должны показывать старый статус.</summary>
    private void InvalidateProgramCaches()
    {
        _appsBuilt = false;
        _runtimeBuilt = false;
        _storeBuilt = false;
    }

    private async Task BuildUninstallAsync(bool force)
    {
        EnsureUninstallNavHook();
        bool navVisit = _unNavigatingIn;
        _unNavigatingIn = false;

        // Повторный переход на вкладку без установок/удалений — мгновенно показываем уже собранный список.
        // Кнопка «Обновить» и вызовы после удаления приходят при уже открытой странице (navVisit == false) или с force == true.
        if (!force && navVisit && _unLoaded && _unSeenMutation == Uninstall.MutationVersion && UnList.Children.Count > 0)
            return;

        bool explicitRefresh = force || (_unLoaded && !navVisit);
        int gen = ++_genUn;
        try
        {
            UnList.Children.Clear();
            _unRowByApp.Clear();
            _unSourceGroups.Clear();
            UnList.Children.Add(new TextBlock { Text = "Собираю список установленного…", Foreground = B("Sub") });
            List<InstalledApp> apps = new();
            HashSet<string>? appxNames = null;
            if (explicitRefresh) Uninstall.ClearSizeCache();   // кэш размеров на 10 минут сбрасываем только по «Обновить» / после удаления
            await Task.Run(() =>
            {
                apps = Uninstall.List(force: explicitRefresh || _unSeenMutation != Uninstall.MutationVersion) ?? new();
                // Полный список нужен для честного статуса приложений Windows: Uninstall.List отбрасывает
                // неудаляемые и защищённые пакеты, а они всё равно установлены.
                var names = Apps.GetUserAppxPackages(explicitRefresh, out bool appxOk);
                if (appxOk) appxNames = names;
            });
            if (gen != _genUn) return;
            _unApps = apps;
            _installedAppxNames = appxNames;
            _unLoaded = true;
            _unSeenMutation = Uninstall.MutationVersion;
            _searchInstalled = apps; _searchIndex = null;   // «Поиск» видит свежий список (удалили — пропало и из поиска)
            RenderUninstall();
            await MeasureUninstallAsync(gen);
        }
        catch (Exception ex)
        {
            Log.Warn("Удаление программ: " + ex.Message); Log.Skip(ex.ToString());
            if (gen == _genUn) ShowError(UnList, "Не получилось загрузить список программ.", () => BuildUninstallAsync(force: true));
        }
    }

    private readonly Dictionary<InstalledApp, TextBlock> _unSizeTb = new();
    private readonly List<(FrameworkElement Header, Border Surface, StackPanel Stack)> _unGroups = new();

    private void OnUnFilterChanged(object sender, TextChangedEventArgs e) => FilterUninstall();

    private void FilterUninstall()
    {
        if (UnFilter == null || UnFilterHint == null) return;
        UnFilterHint.Visibility = UnFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_unGroups.Count == 0) return;
        string q = UnFilter.Text.Trim();
        foreach (var (head, surface, stack) in _unGroups)
        {
            int vis = 0;
            foreach (UIElement child in stack.Children)
            {
                if (child is not Border row || row.Tag is not string tag) continue;
                bool show = q.Length == 0 || tag.Contains(q, StringComparison.CurrentCultureIgnoreCase);
                row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show) vis++;
            }
            head.Visibility = vis > 0 ? Visibility.Visible : Visibility.Collapsed;
            surface.Visibility = vis > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (vis > 0) UpdateGroupDividers(stack);
        }
    }

    private FrameworkElement CompactFileIcon(string name, string spec)
    {
        var tones = new[] { "AccentSoft", "Surface2", "Panel" };
        int h = 0; foreach (var c in name ?? "?") h = h * 31 + c;
        var letter = (name ?? "?").TrimStart('.', ' ').FirstOrDefault(char.IsLetterOrDigit);
        var box = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = B(tones[Math.Abs(h % tones.Length)]),
            Child = new TextBlock
            {
                Text = char.ToUpper(letter == default ? '?' : letter).ToString(),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Foreground = B("Text"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        if (!string.IsNullOrWhiteSpace(spec))
        {
            if (FileIcons.TryGetCached(spec, out var cached))
            {
                if (cached != null)
                {
                    box.Background = Brushes.Transparent;
                    var img = new Image { Source = cached, Width = 22, Height = 22 };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    box.Child = img;
                }
            }
            else
            {
                _ = FileIcons.GetAsync(spec).ContinueWith(t =>
                {
                    if (t.Status != TaskStatus.RanToCompletion || t.Result == null) return;
                    box.Background = Brushes.Transparent;
                    var img = new Image { Source = t.Result, Width = 22, Height = 22 };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    box.Child = img;
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
        }
        return box;
    }

    private FrameworkElement UninstallGroupHeader(string title, int count, bool first)
    {
        var dp = new DockPanel { Margin = new Thickness(2, first ? 2 : 18, 2, 8) };
        var cnt = new TextBlock
        {
            Text = count.ToString(),
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(cnt, Dock.Right);
        dp.Children.Add(cnt);
        dp.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        return dp;
    }

    /// <summary>Настоящий размер программ: считаем их папки в фоне и поправляем цифры, если в реестре меньше правды.
    /// Папку, которую делят несколько программ (общая папка производителя), не считаем — непонятно, чья она.</summary>
    private async Task MeasureUninstallAsync(int gen)
    {
        var apps = _unApps.Where(a => a.AppxName == null && a.Dir != null).ToList();
        var shared = apps.Select(a => a.Dir).OfType<string>().GroupBy(d => d, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // папка, внутри которой лежит папка другой программы из списка (Steam → steamapps\common\<игра>,
        // Ubisoft → games\<игра>), тоже не наша: иначе Steam «весит» все игры, которые и так стоят отдельными строками
        var dirs = apps.Select(a => a.Dir).OfType<string>().Select(d => d.TrimEnd('\\') + "\\").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var d in dirs)
            if (dirs.Any(o => o.Length > d.Length && o.StartsWith(d, StringComparison.OrdinalIgnoreCase))) shared.Add(d.TrimEnd('\\'));
        bool changed = false;
        foreach (var a in apps)
        {
            if (a.Dir is not string dir || shared.Contains(dir)) continue;
            if (gen != _genUn) return;   // список уже перечитали
            long real = await Task.Run(() => Uninstall.DirBytes(dir));
            if (gen != _genUn) return;
            if (real > a.Bytes * 1.1 && real > 1L << 20)
            {
                a.Bytes = real; a.Size = Uninstall.Size(real); changed = true;
                if (_unSizeTb.TryGetValue(a, out var tb))
                {
                    tb.Text = a.Size;
                    if (_unRowByApp.TryGetValue(a, out var row))
                        row.ToolTip = BuildUninstallRowTooltip(a);
                }
            }
        }
        if (changed && _settings.SortUninstall == 1) ResortUninstallInPlace();   // сортировка по размеру — переставить строки без пересборки
    }

    private static string BuildUninstallRowTooltip(InstalledApp a)
    {
        string aName = string.IsNullOrEmpty(a.Name) ? "Без названия" : a.Name;
        var tipLines = new List<string> { aName };
        if (!string.IsNullOrWhiteSpace(a.Publisher)) tipLines.Add("Издатель: " + a.Publisher);
        if (!string.IsNullOrWhiteSpace(a.Version)) tipLines.Add("Версия: " + a.Version);
        if (a.InstallDate is DateTime dt) tipLines.Add("Установлено: " + dt.ToString("dd.MM.yyyy"));
        if (!string.IsNullOrWhiteSpace(a.Size)) tipLines.Add("Размер: " + a.Size);
        return string.Join("\n", tipLines);
    }

    private List<InstalledApp> SortUninstallGroup(List<InstalledApp> all)
    {
        var cmp = StringComparer.CurrentCultureIgnoreCase;
        return (_settings.SortUninstall switch
        {
            1 => all.OrderBy(x => x.System).ThenByDescending(x => x.Bytes).ThenBy(x => x.Name, cmp),
            2 => all.OrderBy(x => x.System).ThenByDescending(x => x.InstallDate ?? DateTime.MinValue).ThenBy(x => x.Name, cmp),
            _ => all.OrderBy(x => x.System).ThenBy(x => x.Name, cmp)
        }).ToList();
    }

    /// <summary>Переставляет уже созданные строки по новой сортировке без пересоздания визуального дерева и значков.</summary>
    private bool ResortUninstallInPlace()
    {
        if (!_unLoaded || UnViewBuiltin.IsChecked == true || _unSourceGroups.Count == 0 || _unRowByApp.Count == 0)
            return false;

        var builtinPkgs = new HashSet<string>(Uninstall.Builtin.SelectMany(x => x.Pkgs), StringComparer.OrdinalIgnoreCase);
        foreach (var (src, _, _, stack) in _unSourceGroups)
        {
            var all = _unApps.Where(x => x.Source == src && !(x.Pkg != null && builtinPkgs.Contains(x.Pkg))).ToList();
            if (all.Any(a => !_unRowByApp.ContainsKey(a)) || all.Count != stack.Children.Count)
                return false;
        }

        foreach (var (src, _, _, stack) in _unSourceGroups)
        {
            var sorted = SortUninstallGroup(_unApps.Where(x => x.Source == src && !(x.Pkg != null && builtinPkgs.Contains(x.Pkg))).ToList());
            stack.Children.Clear();
            foreach (var a in sorted)
                stack.Children.Add(_unRowByApp[a]);
            UpdateGroupDividers(stack);
        }
        FilterUninstall();
        return true;
    }

    /// <summary>Рисует уже собранный список (сортировка и переключатель вида — без повторного чтения реестра).</summary>
    private void RenderUninstall()
    {
        if (!_unLoaded) return;
        bool builtin = UnViewBuiltin.IsChecked == true;
        UnSortBox.Visibility = builtin ? Visibility.Collapsed : Visibility.Visible;
        UnSelCard.Visibility = builtin ? Visibility.Collapsed : Visibility.Visible;   // у встроенных своя панель «Удалить выбранные»
        if (!builtin && ResortUninstallInPlace())
        {
            UpdateUnSelBar();
            return;
        }
        UnList.Children.Clear(); _unSizeTb.Clear(); _unChecks.Clear(); _unGroups.Clear(); _unRowByApp.Clear(); _unSourceGroups.Clear();
        if (builtin) { RenderBuiltin(); ApplyFilter(UnFilter, UnFilterHint, UnList); return; }
        _unSel.IntersectWith(_unApps.Where(x => !x.System).Select(UnKey));   // удалённое из выбора уходит
        // встроенные приложения из своего списка показываем только в своём разделе — без повторов
        var builtinPkgs = new HashSet<string>(Uninstall.Builtin.SelectMany(x => x.Pkgs), StringComparer.OrdinalIgnoreCase);
        bool firstGroup = true;
        foreach (var src in new[] { "Программа", "Приложение Windows" })
        {
            var all = _unApps.Where(x => x.Source == src && !(x.Pkg != null && builtinPkgs.Contains(x.Pkg))).ToList();
            if (all.Count == 0) continue;
            var grp = SortUninstallGroup(all);
            var head = UninstallGroupHeader(src == "Программа" ? "Программы" : "Приложения Windows", grp.Count, firstGroup);
            firstGroup = false;
            var surface = MakeGroupedFlowSurface(out var stack, _unViewColumns);
            _unGroups.Add((head, surface, stack));
            _unSourceGroups.Add((src, head, surface, stack));
            UnList.Children.Add(head);
            foreach (var a in grp)
            {
                string aName = string.IsNullOrEmpty(a.Name) ? "Без названия" : a.Name;
                var row = new Border
                {
                    Style = (Style)FindResource(a.System ? "RowStatic" : "Row"),
                    Padding = new Thickness(14, 8, 14, 8),
                    MinHeight = 44,
                    Tag = aName + " " + (a.Publisher ?? "")
                };
                var dp = new DockPanel();
                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                DockPanel.SetDock(right, Dock.Right);

                // размер: сначала из реестра, потом уточняется подсчётом папки (MeasureUninstallAsync)
                var sizeTb = new TextBlock
                {
                    Text = a.Size,
                    FontFamily = MonoFont,
                    FontSize = 12,
                    Foreground = B("Sub"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, a.System ? 0 : 12, 0)
                };
                right.Children.Add(sizeTb);
                _unSizeTb[a] = sizeTb;

                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };
                DockPanel.SetDock(cb, Dock.Left);
                if (!a.System)
                {
                    var key = UnKey(a);
                    cb.IsChecked = _unSel.Contains(key);
                    cb.ToolTip = "Отметить для удаления нескольких программ";
                    cb.Checked += (_, _) => { _unSel.Add(key); UpdateUnSelBar(); };
                    cb.Unchecked += (_, _) => { _unSel.Remove(key); UpdateUnSelBar(); };
                    _unChecks[key] = cb;
                    row.MouseLeftButtonUp += (_, e) =>
                    {   // щелчок по пустому месту строки переключает галочку; кнопки остаются рабочими
                        if (e.OriginalSource is not DependencyObject orig) return;
                        for (DependencyObject el = orig; el != null && el != row; el = VisualTreeHelper.GetParent(el))
                            if (el is System.Windows.Controls.Primitives.ButtonBase) return;
                        cb.IsChecked = cb.IsChecked != true;
                    };
                    var del = new Button
                    {
                        Content = "Удалить",
                        Style = (Style)FindResource("ActionRemove"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var item = a;
                    del.Click += (_, _) => Fire(async () =>
                    {
                        if (_busy) { SetStatus("Дождитесь завершения текущей операции"); return; }
                        if (BlockedByWinInstall("Удалите программу")) return;
                        // Edge, OneDrive и приложения Windows — своим способом, с тем же предупреждением, что в «Приложениях Windows»
                        if (BuiltinFor(item) is BuiltinApp bi) { await RemoveBuiltinAsync(new List<BuiltinApp> { bi }); return; }
                        if (!Ask($"Удалить «{aName}»?" + (item.AppxName == null ? "\n\nГде возможно, Merno удалит программу без лишних окон. Если установщик запросит подтверждение, откроется его окно. Запущенные программы могут быть закрыты, а несохранённые данные — потеряны." : "\n\nМногие приложения Windows позже можно вернуть в «Программы» → «Установленные»."),
                                 "Merno", MessageBoxImage.Warning, "Удалить")) return;
                        if (!await ConfirmCloseProcessesAsync(Uninstall.RunningFor(item), aName)) return;
                        if (!App.IsAdmin)
                        {
                            var jr = await RunElevatedJobAsync(Uninstall.BuildUninstallJob(new[] { aName }), $"Удаляю {aName} с правами администратора…", returnOnPartialFailure: true);
                            if (jr == null) return;
                            InvalidateProgramCaches();
                            if (!string.IsNullOrEmpty(jr.Message)) Warn(jr.Message);
                            else Apps.InvalidateAppxCache();
                            await BuildUninstallAsync(force: true);
                            return;
                        }
                        (bool Ok, string? Error) r = (false, null);
                        if (!await Busy($"Удаляю {aName}…", () => r = Uninstall.Remove(item))) return;
                        InvalidateProgramCaches();
                        if (!r.Ok)
                        {
                            Log.Warn($"Удаление «{aName}»: {r.Error}");
                            Warn(string.IsNullOrWhiteSpace(r.Error) ? "Не получилось удалить программу. Попробуйте ещё раз." : r.Error!);
                        }
                        await BuildUninstallAsync(force: true);
                    }, "Удаление программы");
                    right.Children.Add(del);
                }
                else
                {
                    cb.Visibility = Visibility.Hidden;
                }

                // одна компактная строка: Название · Издатель · версия (подробности — в ToolTip)
                var nameTb = new TextBlock
                {
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 14,
                    Foreground = a.System ? B("Sub") : B("Text"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap
                };
                nameTb.Inlines.Add(new System.Windows.Documents.Run(aName));
                var inlineMeta = string.Join(" · ", new[]
                {
                    a.Publisher,
                    !string.IsNullOrEmpty(a.Version) && a.Version.Length <= 12 ? a.Version : null
                }.Where(x => !string.IsNullOrWhiteSpace(x)));
                if (inlineMeta.Length > 0)
                {
                    nameTb.Inlines.Add(new System.Windows.Documents.Run("  ·  " + inlineMeta)
                    {
                        FontWeight = FontWeights.Normal,
                        FontSize = 12,
                        Foreground = B("Sub")
                    });
                }

                row.ToolTip = BuildUninstallRowTooltip(a);

                FrameworkElement titleBlock = a.System
                    ? new TitleLine(nameTb, Chip("Системное", "Warn")) { VerticalAlignment = VerticalAlignment.Center }
                    : nameTb;

                var ico = CompactFileIcon(aName, a.Icon ?? "");
                DockPanel.SetDock(ico, Dock.Left);
                dp.Children.Add(right);
                dp.Children.Add(cb);
                dp.Children.Add(ico);
                dp.Children.Add(titleBlock);
                row.Child = dp;
                _unRowByApp[a] = row;
                stack.Children.Add(row);
            }
            UpdateGroupDividers(stack);
            UnList.Children.Add(surface);
        }
        UpdateUnSelBar();
        FilterUninstall();   // повторно применить фильтр к новому списку
    }

}
