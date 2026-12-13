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

    private async Task BuildUninstallAsync()
    {
        int gen = ++_genUn;
        try
        {
        UnList.Children.Clear();
        UnList.Children.Add(new TextBlock { Text = "Собираю список установленного…", Foreground = B("Sub") });
        List<InstalledApp> apps = new();
        Uninstall.ClearSizeCache();   // размеры — заново при каждом открытии и «Обновить список»
        await Task.Run(() => apps = Uninstall.List() ?? new());
        if (gen != _genUn) return;
        _unApps = apps; _unLoaded = true;
        _searchInstalled = apps; _searchIndex = null;   // «Поиск» видит свежий список (удалили — пропало и из поиска)
        RenderUninstall();
        await MeasureUninstallAsync(gen);
        }
        catch (Exception ex)
        {
            Log.Warn("Удаление программ: " + ex.Message); Log.Skip(ex.ToString());
            if (gen == _genUn) ShowError(UnList, "Не получилось загрузить список программ.", BuildUninstallAsync);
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
        var tones = new[] { "#2F5D57", "#3B4F6B", "#5B4A6E", "#6B4F3A", "#3F5F3F", "#5E3F4A" };
        int h = 0; foreach (var c in name ?? "?") h = h * 31 + c;
        var letter = (name ?? "?").TrimStart('.', ' ').FirstOrDefault(char.IsLetterOrDigit);
        var box = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(5),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(tones[Math.Abs(h % tones.Length)])),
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
            _ = Task.Run(() => FileIcons.Get(spec)).ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion || t.Result == null) return;
                box.Background = Brushes.Transparent;
                var img = new Image { Source = t.Result, Width = 22, Height = 22 };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                box.Child = img;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        return box;
    }

    private FrameworkElement UninstallGroupHeader(string title, int count, bool first)
    {
        var dp = new DockPanel { Margin = new Thickness(2, first ? 2 : 18, 2, 8) };
        var cnt = new TextBlock
        {
            Text = count.ToString(),
            FontFamily = MonoFont,
            FontSize = 11.5,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(cnt, Dock.Right);
        dp.Children.Add(cnt);
        dp.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 11.5,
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
                if (_unSizeTb.TryGetValue(a, out var tb)) tb.Text = a.Size;
            }
        }
        if (changed && _settings.SortUninstall == 1) RenderUninstall();   // сортировка по размеру — пересортировать
    }

    /// <summary>Рисует уже собранный список (сортировка и переключатель вида — без повторного чтения реестра).</summary>
    private void RenderUninstall()
    {
        if (!_unLoaded) return;
        bool builtin = UnViewBuiltin.IsChecked == true;
        UnSort.Visibility = builtin ? Visibility.Collapsed : Visibility.Visible;
        UnList.Children.Clear(); _unSizeTb.Clear(); _unChecks.Clear(); _unGroups.Clear();
        UnSelCard.Visibility = builtin ? Visibility.Collapsed : Visibility.Visible;   // у встроенных своя панель «Удалить выбранные»
        if (builtin) { RenderBuiltin(); ApplyFilter(UnFilter, UnFilterHint, UnList); return; }
        _unSel.IntersectWith(_unApps.Where(x => !x.System).Select(UnKey));   // удалённое из выбора уходит
        // встроенные приложения из своего списка показываем только в своём разделе — без повторов
        var builtinPkgs = new HashSet<string>(Uninstall.Builtin.SelectMany(x => x.Pkgs), StringComparer.OrdinalIgnoreCase);
        var name = StringComparer.CurrentCultureIgnoreCase;
        bool firstGroup = true;
        foreach (var src in new[] { "Программа", "Приложение Windows" })
        {
            var all = _unApps.Where(x => x.Source == src && !(x.Pkg != null && builtinPkgs.Contains(x.Pkg))).ToList();
            if (all.Count == 0) continue;
            var grp = (_settings.SortUninstall switch
            {
                1 => all.OrderBy(x => x.System).ThenByDescending(x => x.Bytes).ThenBy(x => x.Name, name),
                2 => all.OrderBy(x => x.System).ThenByDescending(x => x.InstallDate ?? DateTime.MinValue).ThenBy(x => x.Name, name),
                _ => all.OrderBy(x => x.System).ThenBy(x => x.Name, name)
            }).ToList();
            var head = UninstallGroupHeader(src == "Программа" ? "Программы" : "Приложения Windows", grp.Count, firstGroup);
            firstGroup = false;
            var surface = MakeGroupedSurface(out var stack);
            _unGroups.Add((head, surface, stack));
            UnList.Children.Add(head);
            foreach (var a in grp)
            {
                string aName = string.IsNullOrEmpty(a.Name) ? "Без названия" : a.Name;
                var row = new Border
                {
                    Style = (Style)FindResource("GroupedRow"),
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
                        Style = (Style)FindResource("Ghost"),
                        Padding = new Thickness(10, 4, 10, 4),
                        FontSize = 12.5,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var item = a;
                    del.Click += (_, _) => Fire(async () =>
                    {
                        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
                        if (BlockedByWinInstall("Удалите программу")) return;
                        // Edge, OneDrive и приложения Windows — своим способом, с тем же предупреждением, что в «Приложениях Windows»
                        if (BuiltinFor(item) is BuiltinApp bi) { await RemoveBuiltinAsync(new List<BuiltinApp> { bi }); return; }
                        if (!Ask($"Удалить «{aName}»?" + (item.AppxName == null ? "\n\nСледуйте шагам в открывшемся окне удаления." : "\n\nВернуть его можно в «Программы» → «Приложения Windows»."),
                                 "Merno", MessageBoxImage.Warning, "Удалить")) return;
                        if (!await ConfirmCloseProcessesAsync(Uninstall.RunningFor(item), aName)) return;
                        if (!App.IsAdmin)
                        {
                            var jr = await RunElevatedJobAsync(new ElevatedJob { UninstallApps = new() { aName } }, $"Удаляю {aName} с правами администратора…");
                            if (jr == null) return;
                            if (!string.IsNullOrEmpty(jr.Message)) Warn(jr.Message);
                            await BuildUninstallAsync();
                            return;
                        }
                        (bool Ok, string? Error) r = (false, null);
                        if (!await Busy($"Удаляю {aName}…", () => r = Uninstall.Remove(item))) return;
                        if (!r.Ok) { Log.Warn($"Удаление «{aName}»: {r.Error}"); Warn("Не получилось удалить программу. Попробуйте ещё раз."); }
                        await BuildUninstallAsync();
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
                    FontSize = 13.5,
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

                var tipLines = new List<string> { aName };
                if (!string.IsNullOrWhiteSpace(a.Publisher)) tipLines.Add("Издатель: " + a.Publisher);
                if (!string.IsNullOrWhiteSpace(a.Version)) tipLines.Add("Версия: " + a.Version);
                if (a.InstallDate is DateTime dt) tipLines.Add("Установлено: " + dt.ToString("dd.MM.yyyy"));
                if (!string.IsNullOrWhiteSpace(a.Size)) tipLines.Add("Размер: " + a.Size);
                row.ToolTip = string.Join("\n", tipLines);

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
                stack.Children.Add(row);
            }
            UpdateGroupDividers(stack);
            UnList.Children.Add(surface);
        }
        UpdateUnSelBar();
        FilterUninstall();   // повторно применить фильтр к новому списку
    }

}
