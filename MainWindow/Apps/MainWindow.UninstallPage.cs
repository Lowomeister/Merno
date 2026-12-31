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
    private List<LeftoverEntry> _unOrphans = new();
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
        _updLast = null;
        _updUiDirty = true;
        _updateCoordinator.InvalidateUpdatesCache();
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
            List<LeftoverEntry> orphans = new();
            HashSet<string>? appxNames = null;
            if (explicitRefresh) Uninstall.ClearSizeCache();   // кэш размеров на 10 минут сбрасываем только по «Обновить» / после удаления
            await Task.Run(() =>
            {
                apps = Uninstall.List(force: explicitRefresh || _unSeenMutation != Uninstall.MutationVersion) ?? new();
                try { orphans = Leftovers.ScanOrphanEntries(); }
                catch (Exception ex) { Log.Warn("Поиск осиротевших записей: " + ex.Message); }
                // Полный список нужен для честного статуса приложений Windows: Uninstall.List отбрасывает
                // неудаляемые и защищённые пакеты, а они всё равно установлены.
                var names = Apps.GetUserAppxPackages(explicitRefresh, out bool appxOk);
                if (appxOk) appxNames = names;
            });
            if (gen != _genUn) return;
            _unApps = apps;
            _unOrphans = orphans;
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
            TextWrapping = TextWrapping.Wrap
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
                        for (DependencyObject? el = orig; el != null && el != row; el = ParentOf(el))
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
                    string itemName = aName;
                    del.Click += (_, _) => EnqueueOrRunSnapshot(
                        $"Удаление {itemName}",
                        "uninstall:app",
                        item,
                        new[] { UninstallTargetId(item) },
                        UninstallInstalledAppAsync);
                    right.Children.Add(del);
                    if (item.AppxName == null)
                    {
                        var ctxMenu = row.ContextMenu ?? new ContextMenu();
                        var forcedItem = new MenuItem { Header = "Принудительное удаление…" };
                        forcedItem.Click += (_, _) => EnqueueOrRunSnapshot(
                            $"Принудительное удаление {itemName}",
                            "uninstall:forced",
                            item,
                            new[] { UninstallTargetId(item) },
                            RunForcedUninstallQueuedAsync);
                        ctxMenu.Items.Add(forcedItem);
                        row.ContextMenu = ctxMenu;
                    }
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
                    TextWrapping = TextWrapping.Wrap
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
                AttachInstalledAppContextMenu(row, a);
                _unRowByApp[a] = row;
                stack.Children.Add(row);
            }
            UpdateGroupDividers(stack);
            UnList.Children.Add(surface);
        }
        RenderOrphanEntriesSection(firstGroup);
        UpdateUnSelBar();
        FilterUninstall();   // повторно применить фильтр к новому списку
    }

    private void RenderOrphanEntriesSection(bool firstGroup)
    {
        if (_unOrphans.Count == 0) return;
        var head = UninstallGroupHeader("Осиротевшие записи", _unOrphans.Count, firstGroup);
        var surface = MakeGroupedFlowSurface(out var stack, _unViewColumns);
        _unGroups.Add((head, surface, stack));
        UnList.Children.Add(head);
        foreach (var entry in _unOrphans)
        {
            string entryName = string.IsNullOrWhiteSpace(entry.Name) ? (entry.Path ?? "Без названия") : entry.Name!;
            string hive = string.IsNullOrWhiteSpace(entry.Hive) ? "HKLM" : entry.Hive!.ToUpperInvariant();
            var row = new Border
            {
                Style = (Style)FindResource("Row"),
                Padding = new Thickness(14, 8, 14, 8),
                MinHeight = 44,
                Tag = entryName + " " + (entry.Publisher ?? "") + " " + hive + " осиротевшая"
            };
            var dp = new DockPanel();
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(right, Dock.Right);
            var rmBtn = new Button
            {
                Content = "Убрать",
                Style = (Style)FindResource("ActionRemove"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var captured = entry;
            rmBtn.Click += (_, _) => EnqueueOrRunSnapshot(
                $"Удаление записи {entryName}",
                "uninstall:orphan",
                captured,
                new[] { OrphanTargetId(captured) },
                RemoveOrphanEntryWithPreviewAsync);
            right.Children.Add(rmBtn);

            var nameTb = new TextBlock
            {
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                Foreground = B("Text"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Text = entryName
            };
            var titleBlock = new TitleLine(nameTb, Chip(hive, "Warn")) { VerticalAlignment = VerticalAlignment.Center };

            var tipLines = new List<string>
            {
                entryName,
                "Раздел реестра: " + hive + "\\" + entry.Path,
                "Файл удаления не найден. Запись можно убрать (резервная копия сохранится)."
            };
            if (!string.IsNullOrWhiteSpace(entry.UninstallString))
                tipLines.Add("Команда: " + entry.UninstallString);
            row.ToolTip = string.Join("\n", tipLines);

            var ico = CompactFileIcon(entryName, "");
            DockPanel.SetDock(ico, Dock.Left);
            dp.Children.Add(right);
            dp.Children.Add(ico);
            dp.Children.Add(titleBlock);
            row.Child = dp;
            stack.Children.Add(row);
        }
        UpdateGroupDividers(stack);
        UnList.Children.Add(surface);
    }

    private static string UninstallTargetId(InstalledApp app)
    {
        if (!string.IsNullOrWhiteSpace(app.AppxName)) return "appx:" + app.AppxName;
        if (!string.IsNullOrWhiteSpace(app.RegistryPath)) return $"reg:{app.RegistryHive}:{app.RegistryView}:{app.RegistryPath}";
        return UnKey(app);
    }

    private static string OrphanTargetId(LeftoverEntry entry) =>
        $"{(entry.Hive ?? "HKLM").Trim().ToUpperInvariant()}\\{(entry.Path ?? "").Trim()}";

    private Task<bool> IsInstalledAppStillPresentAsync(InstalledApp item) => Task.Run(() =>
    {
        if (item == null || item.System) return false;
        try
        {
            if (item.AppxName != null)
            {
                var appx = Apps.GetUserAppxPackages(force: true, out bool appxOk);
                if (!appxOk) return true;
                if (!string.IsNullOrWhiteSpace(item.Pkg))
                    return appx.Contains(item.Pkg);
                return appx.Any(p => Uninstall.AppxPackageMatches(p, item.Pkg, item.AppxName));
            }
            if (!string.IsNullOrWhiteSpace(item.RegistryPath))
            {
                using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(item.RegistryHive, item.RegistryView);
                using var key = root.OpenSubKey(item.RegistryPath);
                return key != null;
            }
            string keyId = UnKey(item);
            var current = Uninstall.List(force: true);
            return current.Any(x => string.Equals(UnKey(x), keyId, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return true;
        }
    });

    /// <summary>
    /// Unified single-app uninstall handler for both immediate and queued execution:
    /// checks Windows busy state, re-checks applicability, prompts confirmation, checks running processes, then executes.
    /// </summary>
    private async Task UninstallInstalledAppAsync(InstalledApp item)
    {
        if (item == null) return;
        string aName = string.IsNullOrEmpty(item.Name) ? "Без названия" : item.Name;

        if (BuiltinFor(item) is BuiltinApp bi)
        {
            if (BlockedByWinInstall("Удали программу")) return;
            if (!await IsInstalledAppStillPresentAsync(item))
            {
                SetStatus($"«{aName}» уже удалена", detectError: false);
                await BuildUninstallAsync(force: true);
                return;
            }
            await RemoveBuiltinAsync(new List<BuiltinApp> { bi });
            return;
        }

        await TaskQueue.ExecuteGuardedAsync(
            item,
            isApplicableAsync: IsInstalledAppStillPresentAsync,
            confirmAsync: req => Task.FromResult(Ask(
                $"Удалить «{aName}»?" + (req.AppxName == null
                    ? "\n\nГде возможно, Merno удалит программу без лишних окон. Если установщик запросит подтверждение, откроется его окно. Запущенные программы могут закрыться, несохранённые данные пропадут."
                    : "\n\nМногие приложения Windows позже можно вернуть в «Программы» → «Установленные»."),
                "Merno", MessageBoxImage.Warning, "Удалить")),
            executeAsync: async req =>
            {
                (bool Ok, string? Error) r = (false, null);
                if (!await Busy($"Удаляю {aName}…", () => r = Uninstall.Remove(req))) return;
                InvalidateProgramCaches();
                if (!r.Ok)
                {
                    Log.Warn($"Удаление «{aName}»: {r.Error}");
                    Warn(string.IsNullOrWhiteSpace(r.Error) ? "Не получилось удалить программу. Попробуй ещё раз." : r.Error!);
                }
                await BuildUninstallAsync(force: true);
                if (r.Ok && req.AppxName == null)
                    await OfferLeftoverScanAsync(aName, req.Publisher, req.Dir);
                else if (!r.Ok && req.AppxName == null)
                    await OfferForcedUninstallAfterFailureAsync(req, r.Error);
            },
            isBlockedByWindowsAsync: () => Task.FromResult(BlockedByWinInstall("Удали программу")),
            ensureProcessesClosedAsync: req => ConfirmCloseProcessesAsync(Uninstall.RunningFor(req), aName),
            onNotApplicableAsync: async _ =>
            {
                SetStatus($"«{aName}» уже удалена", detectError: false);
                await BuildUninstallAsync(force: true);
            });
    }

    private Task RunForcedUninstallQueuedAsync(InstalledApp item)
    {
        if (BlockedByWinInstall("Удали программу")) return Task.CompletedTask;
        return RunForcedUninstallAsync(item);
    }

    private async Task RemoveOrphanEntryWithPreviewAsync(LeftoverEntry entry)
    {
        if (entry == null || !Leftovers.IsAllowedUninstallKey(entry.Hive, entry.Path))
        {
            Warn("Недопустимый путь записи в реестре.");
            return;
        }
        string name = string.IsNullOrWhiteSpace(entry.Name) ? (entry.Path ?? "Запись") : entry.Name!;
        string hive = (entry.Hive ?? "HKLM").ToUpperInvariant();
        var details = new List<string>
        {
            $"Программа: {name}",
            $"Раздел: {hive}\\{entry.Path}"
        };
        if (!string.IsNullOrWhiteSpace(entry.UninstallString))
            details.Add($"Ненайденный файл: {entry.UninstallString}");
        details.Add("");
        details.Add("Перед удалением Merno сохранит резервную копию записи в «Откате». Убрать эту запись?");

        await TaskQueue.ExecuteGuardedAsync(
            entry,
            isApplicableAsync: req => Task.Run(() =>
                Leftovers.IsAllowedUninstallKey(req.Hive, req.Path) &&
                Leftovers.TryReadOrphanEntry(hive, req.Path!) != null),
            confirmAsync: _ => Task.FromResult(Ask(string.Join("\n", details), "Осиротевшая запись", MessageBoxImage.Warning, "Убрать", "Отмена")),
            executeAsync: async req =>
            {
                (bool Ok, string? Error) res = (false, null);
                if (!await Busy($"Убираю запись {name}…", () => res = Leftovers.RemoveOrphanEntry(req)))
                    return;
                if (!res.Ok)
                    Warn(res.Error ?? "Не удалось убрать запись.");
                else
                    SetStatus($"Осиротевшая запись «{name}» убрана");
                await BuildUninstallAsync(force: true);
            },
            isBlockedByWindowsAsync: () => Task.FromResult(BlockedByWinInstall("Убери запись")),
            onNotApplicableAsync: async _ =>
            {
                SetStatus($"Запись «{name}» уже убрана", detectError: false);
                await BuildUninstallAsync(force: true);
            });
    }

    private async Task OfferLeftoverScanAsync(string appName, string? publisher, string? installDir)
    {
        if (string.IsNullOrWhiteSpace(appName)) return;
        if (!Ask($"«{appName}» удалена.\n\nПроверить оставшиеся папки в AppData / ProgramData и безопасные ключи реестра? Ничего не удалится без твоего подтверждения.",
                 "Проверка остатков", MessageBoxImage.Question, "Проверить", "Не сейчас"))
            return;

        AppLeftoverScanResult? scan = null;
        if (!await Busy($"Ищу остатки {appName}…", () => scan = Leftovers.ScanForApp(appName, publisher, installDir)))
            return;
        if (scan == null || !scan.HasAnything)
        {
            SetStatus($"Остатков для «{appName}» не найдено");
            return;
        }

        var (confirmed, selectedDirs, selectedReg) = ShowLeftoversPreviewDialog(scan);
        if (!confirmed || (selectedDirs.Count == 0 && selectedReg.Count == 0)) return;

        int delDirs = 0, delReg = 0;
        List<string> errors = new();
        if (!await Busy($"Удаляю выбранные остатки {appName}…", () =>
        {
            (delDirs, delReg, errors) = Leftovers.CleanForApp(selectedDirs, selectedReg);
        }))
            return;

        if (errors.Count > 0)
            Warn("Часть остатков не удалось удалить:\n" + string.Join("\n", errors.Take(5)));
        else
            SetStatus($"Удалено папок: {delDirs}, ключей реестра: {delReg}");
    }

    private async Task OfferBatchLeftoverScanAsync(IEnumerable<(string Name, string? Publisher, string? Dir)> targets)
    {
        var list = targets
            .Where(t => !string.IsNullOrWhiteSpace(t.Name))
            .DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (list.Count == 0) return;
        if (list.Count == 1)
        {
            var t = list[0];
            await OfferLeftoverScanAsync(t.Name, t.Publisher, t.Dir);
            return;
        }
        if (!Ask($"Удалено программ: {list.Count}.\n\nПроверить оставшиеся папки в AppData / ProgramData и безопасные ключи реестра? Ничего не удалится без твоего подтверждения.",
                 "Проверка остатков", MessageBoxImage.Question, "Проверить", "Не сейчас"))
            return;

        var dirs = new List<string>();
        var regs = new List<LeftoverEntry>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenRegs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        if (!await Busy($"Ищу остатки удалённых программ ({list.Count})…", () =>
        {
            foreach (var t in list)
            {
                var s = Leftovers.ScanForApp(t.Name, t.Publisher, t.Dir);
                bool addedAnyDir = false;
                foreach (var d in s.Dirs) if (seenDirs.Add(d)) { dirs.Add(d); addedAnyDir = true; }
                foreach (var r in s.RegEntries) if (!string.IsNullOrEmpty(r.Path) && seenRegs.Add(r.Path)) regs.Add(r);
                if (addedAnyDir) totalBytes += s.TotalBytes;
            }
        }))
            return;

        if (dirs.Count == 0 && regs.Count == 0)
        {
            SetStatus("Остатков для удалённых программ не найдено");
            return;
        }

        var merged = new AppLeftoverScanResult
        {
            AppName = $"удалённые программы ({list.Count})",
            Dirs = dirs,
            RegEntries = regs,
            TotalBytes = totalBytes
        };
        var (confirmed, selectedDirs, selectedReg) = ShowLeftoversPreviewDialog(merged);
        if (!confirmed || (selectedDirs.Count == 0 && selectedReg.Count == 0)) return;

        int delDirs = 0, delReg = 0;
        List<string> errors = new();
        if (!await Busy("Удаляю выбранные остатки…", () =>
        {
            (delDirs, delReg, errors) = Leftovers.CleanForApp(selectedDirs, selectedReg);
        }))
            return;

        if (errors.Count > 0)
            Warn("Часть остатков не удалось удалить:\n" + string.Join("\n", errors.Take(5)));
        else
            SetStatus($"Удалено папок: {delDirs}, ключей реестра: {delReg}");
    }

    private (bool Confirmed, List<string> Dirs, List<LeftoverEntry> RegEntries) ShowLeftoversPreviewDialog(AppLeftoverScanResult scan)
    {
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        root.Children.Add(new TextBlock
        {
            Text = $"Остатки: {scan.AppName}",
            Style = (Style)FindResource("H2"),
            FontSize = 18,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        string summary = scan.TotalBytes > 0
            ? $"Найдено папок: {scan.Dirs.Count} ({Uninstall.Size(scan.TotalBytes)}), ключей реестра: {scan.RegEntries.Count}. Сними галочки с того, что нужно оставить."
            : $"Найдено папок: {scan.Dirs.Count}, ключей реестра: {scan.RegEntries.Count}. Сними галочки с того, что нужно оставить.";
        root.Children.Add(new TextBlock
        {
            Text = summary,
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var listPanel = new StackPanel();
        var dirChecks = new List<(string Path, CheckBox Check)>();
        var regChecks = new List<(LeftoverEntry Entry, CheckBox Check)>();

        if (scan.Dirs.Count > 0)
        {
            listPanel.Children.Add(new TextBlock
            {
                Text = "ПАПКИ",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                Margin = new Thickness(0, 2, 0, 6)
            });
            foreach (var d in scan.Dirs)
            {
                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = true,
                    Margin = new Thickness(0, 3, 0, 3),
                    Content = new TextBlock { Text = d, TextWrapping = TextWrapping.Wrap, Foreground = B("Text"), FontSize = 13 }
                };
                dirChecks.Add((d, cb));
                listPanel.Children.Add(cb);
            }
        }

        if (scan.RegEntries.Count > 0)
        {
            listPanel.Children.Add(new TextBlock
            {
                Text = "РЕЕСТР (резервная копия сохранится)",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                Margin = new Thickness(0, scan.Dirs.Count > 0 ? 12 : 2, 0, 6)
            });
            foreach (var re in scan.RegEntries)
            {
                var cb = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = true,
                    Margin = new Thickness(0, 3, 0, 3),
                    Content = new TextBlock { Text = $"{re.Hive}\\{re.Path}", TextWrapping = TextWrapping.Wrap, Foreground = B("Text"), FontSize = 13 }
                };
                regChecks.Add((re, cb));
                listPanel.Children.Add(cb);
            }
        }

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = listPanel
        });

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancelBtn = new Button { Content = "Отмена", Style = (Style)FindResource("Outline"), MinWidth = 96, IsCancel = true };
        var okBtn = new Button { Content = "Удалить выбранное", Style = (Style)FindResource("Primary"), MinWidth = 140, Margin = new Thickness(8, 0, 0, 0) };
        btns.Children.Add(cancelBtn);
        btns.Children.Add(okBtn);
        root.Children.Add(btns);

        var win = new Window
        {
            Title = "Проверка остатков",
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 560,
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
        okBtn.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => cancelBtn.Focus();

        bool ok = false;
        try { ok = win.ShowDialog() == true; }
        catch (Exception ex) { Log.Warn("Диалог остатков: " + ex.Message); return (false, new(), new()); }
        if (!ok) return (false, new(), new());

        return (true,
            dirChecks.Where(x => x.Check.IsChecked == true).Select(x => x.Path).ToList(),
            regChecks.Where(x => x.Check.IsChecked == true).Select(x => x.Entry).ToList());
    }

}
