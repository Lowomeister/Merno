// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Merno.Core;
using Run = System.Windows.Documents.Run;

namespace Merno;

// «Настройки Windows» (для опытных): как в «Программах» — галочка показывает текущее состояние, а изменения применяются кнопкой «Применить»,
// справа карточка «Отмеченные» с кнопками «Включить» / «Выключить», наборы и разделы.
// Здесь же общие куски для страниц-списков: заголовок группы, ссылка «Разделы», строка с галочкой (SelRow).
public partial class MainWindow
{
    private readonly HashSet<string> _tweakSel = new();
    private bool _tweakBatchGuard;
    private readonly List<(string Cat, TextBlock Count, List<Tweak> Items)> _tweakCats = new();
    private readonly Dictionary<string, (Border Surface, StackPanel Stack)> _tweakCatSurfaces = new();

    /// <summary>Единый контейнер групповой таблицы (GroupedSurface): 1px рамка, скругление 8px, 1 колонка во всю ширину.</summary>
    private Border MakeGroupedSurface(out StackPanel stack, Thickness? margin = null)
    {
        stack = new StackPanel();
        return new Border
        {
            Style = (Style)FindResource("GroupedSurface"),
            Margin = margin ?? new Thickness(0, 0, 0, 14),
            Child = stack
        };
    }

    /// <summary>Расставляет 1px нижние разделители между видимыми строками таблицы; у последней видимой строки разделитель убирается.</summary>
    private static void UpdateGroupDividers(Panel stack)
    {
        Border? last = null;
        foreach (UIElement child in stack.Children)
        {
            if (child is Border b && b.Visibility == Visibility.Visible)
            {
                b.BorderThickness = new Thickness(0, 0, 0, 1);
                last = b;
            }
        }
        if (last != null) last.BorderThickness = new Thickness(0);
    }

    private void InitTweaks()
    {
        PRec.Click += (_, _) => SetPreset(Catalog.Preset("recommended", _tweaks));
        PGame.Click += (_, _) => SetPreset(Catalog.Preset("gaming", _tweaks));
        PMin.Click += (_, _) => SetPreset(Catalog.Preset("recommended", _tweaks));
        PSave.Click += (_, _) => ExportFirstRunPresetDialog();
        PLoad.Click += (_, _) => Fire(() => ImportFirstRunPresetDialogAsync(navigateToWizard: true), "Загрузка набора настроек");
        TweakMore.Click += (_, _) =>
        {
            var cm = TweakMore.ContextMenu;
            cm.PlacementTarget = TweakMore; cm.Placement = PlacementMode.Bottom; cm.IsOpen = true;
        };
        Search.TextChanged += (_, _) => FilterTweaks();
        foreach (var rb in new[] { TweakFilterAll, TweakFilterChanged, TweakFilterApplied, TweakFilterRisk }) rb.Checked += (_, _) => FilterTweaks();
        NarrowToolbar(TweakFilter, searchMin: 220);
        BtnApply.Click += (_, _) => Fire(ApplyTweaksAsync, "Применение настроек");
        BtnResetSel.Click += (_, _) =>
        {
            _tweakBatchGuard = true;
            try
            {
                foreach (var (id, cb) in _tweakChecks)
                    if (cb.IsEnabled) cb.IsChecked = TweakOn(id);
            }
            finally { _tweakBatchGuard = false; }
            UpdateCount();
        };
        TweakRollbackLink.Click += (_, _) => NavRollback.IsChecked = true;
        SetOwn(BtnApply, false);
        UpdatePresetButtons();
        InitTweaksPreview();
    }

    // ---------- общее для страниц-списков ----------

    /// <summary>Спокойный заголовок категории в верхнем регистре + моноширинный счётчик справа.</summary>
    private (StackPanel Head, TextBlock Count) ListHeader(string title, bool first)
    {
        var sp = new StackPanel { Margin = new Thickness(2, first ? 2 : 18, 2, 8) };
        var dp = new DockPanel();
        var cnt = new TextBlock
        {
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
            Text = (title ?? "").ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        sp.Children.Add(dp);
        return (sp, cnt);
    }

    /// <summary>
    /// Полоса «поиск + фильтр справа». Если поиску осталось меньше SearchMin, фильтр уходит под поиск:
    /// иначе в окне 860 px поле сжималось до «Найти настр». Решаем по ширине полосы, а не по месту поиска —
    /// иначе перенос освобождал бы место и полоса дёргалась.
    /// </summary>
    private static void NarrowToolbar(FrameworkElement filter, double searchMin = 220)
    {
        if (filter.Parent is not DockPanel bar) return;
        double height = bar.Height;
        int origIdx = bar.Children.IndexOf(filter);
        void Sync()
        {
            filter.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double otherRight = 0;
            for (int i = 0; i < bar.Children.Count - 1; i++)
            {
                if (bar.Children[i] is FrameworkElement sibling && sibling != filter && sibling.Visibility != Visibility.Collapsed
                    && DockPanel.GetDock(sibling) == Dock.Right)
                {
                    sibling.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    otherRight += sibling.DesiredSize.Width + sibling.Margin.Left + sibling.Margin.Right;
                }
            }
            bool narrow = bar.ActualWidth > 0 && bar.ActualWidth - otherRight - filter.DesiredSize.Width - 12 < searchMin;
            var dock = narrow ? Dock.Bottom : Dock.Right;
            if (DockPanel.GetDock(filter) == dock) return;
            // При переносе вниз ставим фильтр первым ребёнком DockPanel, чтобы он занял всю ширину,
            // а остальные правые кнопки остались выровнены по верхней строке с поиском.
            bar.Children.Remove(filter);
            bar.Children.Insert(narrow ? 0 : Math.Min(origIdx, bar.Children.Count), filter);
            DockPanel.SetDock(filter, dock);
            filter.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(10, 0, 0, 0);
            filter.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            // поиску — прежняя высота, полосе — сколько нужно на две строки
            if (bar.Children.Count > 0 && bar.Children[bar.Children.Count - 1] is FrameworkElement search) search.Height = narrow ? height : double.NaN;
            bar.Height = narrow ? double.NaN : height;
        }
        bar.SizeChanged += (_, _) => Sync();
        filter.SizeChanged += (_, _) => Sync();
    }

    /// <summary>
    /// Строка-плашка «значок · текст · элементы справа». Если тексту остаётся меньше textMin, элементы справа
    /// уходят под текст (значок слева остаётся, поэтому они встают ровно под описанием).
    /// </summary>
    private static void NarrowRow(FrameworkElement side, double textMin = 260)
    {
        if (side.Parent is not DockPanel row) return;
        var wide = side.Margin;
        void Sync()
        {
            side.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // только явно прижатые влево (значок): у текста Dock не задан, а по умолчанию он тоже «Left»
            double left = row.Children.OfType<FrameworkElement>().Where(c => c != side && c.ReadLocalValue(DockPanel.DockProperty) != DependencyProperty.UnsetValue
                                                                              && DockPanel.GetDock(c) == Dock.Left)
                                      .Sum(c => c.ActualWidth + c.Margin.Left + c.Margin.Right);
            bool narrow = row.ActualWidth > 0 && row.ActualWidth - left - side.DesiredSize.Width - wide.Left - wide.Right < textMin;
            var dock = narrow ? Dock.Bottom : Dock.Right;
            if (DockPanel.GetDock(side) == dock) return;
            DockPanel.SetDock(side, dock);
            side.Margin = narrow ? new Thickness(0, 10, 0, 0) : wide;
            side.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        }
        row.SizeChanged += (_, _) => Sync();
    }

    /// <summary>
    /// «Название · счётчик». Не влезает в строку — счётчик переносится вниз, а точка-разделитель прячется,
    /// чтобы вторая строка не начиналась с «·». Ширину считаем по размерам, а не по положению —
    /// иначе спрятанная точка снова дала бы место и строка дёргалась.
    /// </summary>
    private WrapPanel HeaderLine(TextBlock title, TextBlock cnt)
    {
        var dot = new TextBlock { Text = "  ·  ", FontSize = 12, Foreground = B("Sub"), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1) };
        var wp = new WrapPanel();
        wp.Children.Add(title); wp.Children.Add(dot); wp.Children.Add(cnt);
        void Sync()
        {
            if (wp.ActualWidth <= 0) return;
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            double minW = cnt.MinWidth;
            cnt.MinWidth = 0;   // естественная ширина счётчика, без растяжки
            title.Measure(inf); dot.Measure(inf); cnt.Measure(inf);
            double cntW = cnt.DesiredSize.Width;
            bool fits = title.DesiredSize.Width + dot.DesiredSize.Width + cntW <= wp.ActualWidth + 0.5;
            var v = fits && cntW >= 1 ? Visibility.Visible : Visibility.Collapsed;
            if (dot.Visibility != v) dot.Visibility = v;
            // не влезает — счётчик во всю ширину, чтобы точно встал на новую строку, а не прилип к названию без точки
            double want = fits ? 0 : wp.ActualWidth;
            cnt.MinWidth = Math.Abs(minW - want) < 0.5 ? minW : want;
        }
        wp.SizeChanged += (_, _) => Sync();
        cnt.SizeChanged += (_, _) => Sync();
        return wp;
    }

    /// <summary>Строка в блоке «Разделы»: название и число справа; щелчок прокручивает список к группе.</summary>
    private FrameworkElement SideJump(string title, FrameworkElement target, out TextBlock right)
    {
        var dp = new DockPanel();
        var n = new TextBlock { Foreground = B("Sub"), Opacity = 0.85, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(n, Dock.Right);
        dp.Children.Add(n);
        var label = new TextBlock { Text = title, FontSize = 13, Foreground = B("Text"), Opacity = 0.9, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        dp.Children.Add(label);
        var b = new Border { Child = dp, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(-10, 0, -10, 1), CornerRadius = new CornerRadius(6),
                             Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand };
        b.MouseEnter += (_, _) => { b.Background = B("CardHover"); label.Opacity = 1.0; };
        b.MouseLeave += (_, _) => { b.Background = Brushes.Transparent; label.Opacity = 0.9; };
        b.MouseLeftButtonUp += (_, _) =>
        {
            if (target.Parent is FrameworkElement list && list.Parent is ScrollViewer sv && target.IsVisible)
            {
                var p = target.TransformToAncestor(sv).Transform(new Point(0, 0));
                sv.ScrollToVerticalOffset(sv.VerticalOffset + p.Y - 4);
            }
            else target.BringIntoView();
        };
        right = n;
        return b;
    }

    /// <summary>Метка рядом с названием (для TitleLine: не сжимается, название ужимается раньше неё).</summary>
    private Border TagChip(string text, string brush, string? tip = null)
    {
        var c = Chip(text, brush);
        c.Margin = new Thickness(8, 0, 0, 0);
        c.ToolTip = tip;
        return c;
    }

    /// <summary>Короткая надпись рядом с названием: состояние («● Установлена»).</summary>
    private TextBlock TagText(string text, string brush = "Sub", double size = 12) =>
        new() { Text = text, FontSize = size, Foreground = B(brush), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };

    /// <summary>Метка «● Включено» у названия — как «● Установлена» у программ.</summary>
    private TextBlock OnTag(string text = "Включено")
    {
        var tb = TagText("");
        tb.Inlines.Add(new Run("●") { FontSize = 11, Foreground = B("Ok") });
        tb.Inlines.Add(new Run(" " + text));
        return tb;
    }

    /// <summary>Компактная 1-строчная строка списка с галочкой: [CheckBox] [опц. иконка] [левый контент] [правый бейдж/метка] [⋯].
    /// Щелчок по строке ставит/снимает галочку; подробное описание — в ToolTip.</summary>
    private Border CompactSelRow(
        CheckBox cb,
        UIElement leftContent,
        FrameworkElement? icon = null,
        UIElement? rightMeta = null,
        Button? more = null,
        double minHeight = 42,
        object? rowTip = null)
    {
        var row = new Border
        {
            Style = (Style)FindResource("Row"),
            Padding = new Thickness(14, 9, 14, 9),
            MinHeight = minHeight,
            ToolTip = rowTip,
            Focusable = true,
            FocusVisualStyle = (Style)FindResource("FocusRingInset")
        };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        cb.Style = (Style)FindResource("Check");
        cb.VerticalAlignment = VerticalAlignment.Center;
        cb.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(cb, 0);
        g.Children.Add(cb);

        if (icon != null)
        {
            Grid.SetColumn(icon, 1);
            g.Children.Add(icon);
        }

        if (leftContent is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(leftContent, 2);
        g.Children.Add(leftContent);

        if (rightMeta != null)
        {
            if (rightMeta is FrameworkElement rm)
            {
                rm.VerticalAlignment = VerticalAlignment.Center;
                rm.Margin = new Thickness(12, 0, 0, 0);
            }
            Grid.SetColumn(rightMeta, 3);
            g.Children.Add(rightMeta);
        }

        if (more != null)
        {
            Grid.SetColumn(more, 4);
            g.Children.Add(more);
        }

        row.Child = g;
        row.Cursor = cb.IsEnabled ? System.Windows.Input.Cursors.Hand : null;
        cb.IsEnabledChanged += (_, _) => row.Cursor = cb.IsEnabled ? System.Windows.Input.Cursors.Hand : null;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!cb.IsEnabled) return;
            if (e.OriginalSource is DependencyObject d && (IsInside(d, cb) || (more != null && IsInside(d, more)))) return;
            cb.IsChecked = cb.IsChecked != true;
        };
        row.KeyDown += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, row)) return;
            if (e.Key != System.Windows.Input.Key.Enter && e.Key != System.Windows.Input.Key.Space) return;
            if (!cb.IsEnabled) return;
            cb.IsChecked = cb.IsChecked != true;
            e.Handled = true;
        };
        return row;
    }

    /// <summary>Кнопка «⋯» с выпадающим меню.</summary>
    private Button MoreButton(ContextMenu menu)
    {
        var more = new Button { Content = "", FontFamily = (FontFamily)FindResource("Icons"), Style = (Style)FindResource("Ghost"), Padding = new Thickness(8, 5, 8, 5),
                                Margin = new Thickness(6, 0, -4, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Действия с настройкой" };
        more.ContextMenu = menu;
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.Placement = PlacementMode.Bottom; menu.IsOpen = true; };
        return more;
    }

    // ---------- список настроек ----------
    private async Task<TweakLoadData> CaptureTweakStateAsync(CancellationToken ct, bool waitForAppx)
    {
        if (waitForAppx && _appxInitTask != null)
            await _appxInitTask.WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        var s = _ctx.S;
        bool hasSystemInfo = s != null;
        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            bool chosen = false;
            // копии отката читаются с диска — не в потоке окна
            try { chosen = AdvicePolicy.TweaksChosen(Backup.List().Select(b => b.Data)); } catch { }
            var entries = new Dictionary<string, TweakEntryState>(_tweaks.Count, StringComparer.Ordinal);
            foreach (var t in _tweaks)
            {
                ct.ThrowIfCancellationRequested();
                bool ok = false, applied = false;
                try { ok = t.Applicable(s); applied = ok && t.IsApplied(_ctx); }
                catch (Exception ex) { Log.Skip($"{t.Name}: {ex.Message}"); }
                entries[t.Id] = new TweakEntryState(ok, applied);
            }
            return new TweakLoadData(entries, chosen, hasSystemInfo);
        }, ct);
    }

    private Task BuildTweaksAsync() => RefreshTweaksAsync(showStatusError: true);

    private async Task RefreshTweaksAsync(bool showStatusError)
    {
        if (_tweakCoordinator.IsDisposed) return;
        var outcome = await _tweakCoordinator.RefreshAsync(ct => CaptureTweakStateAsync(ct, waitForAppx: false));
        if (_tweakCoordinator.IsDisposed) return;
        if (outcome.IsReady) ApplyTweakSnapshot(outcome.Snapshot!, showStatusError);
        else if (outcome.Status == TweakLoadStatus.Failed && outcome.Error != null)
            ShowTweakLoadError(outcome.Error, showStatusError: showStatusError);
    }

    private Task BuildTweaksAsync(Dictionary<string, (bool ok, bool applied)>? precomputedState, bool precomputedChosen)
    {
        if (_tweakCoordinator.IsDisposed) return Task.CompletedTask;
        if (precomputedState == null) return RefreshTweaksAsync(showStatusError: true);
        var entries = new Dictionary<string, TweakEntryState>(precomputedState.Count, StringComparer.Ordinal);
        foreach (var (id, st) in precomputedState)
            entries[id] = new TweakEntryState(st.ok, st.applied);
        var outcome = _tweakCoordinator.PublishPrecomputed(entries, precomputedChosen, hasSystemInfo: _ctx.S != null);
        if (outcome.IsReady) ApplyTweakSnapshot(outcome.Snapshot!, showStatusError: PageTweaks.IsVisible);
        return Task.CompletedTask;
    }

    private void ApplyTweakSnapshot(TweakSnapshot snapshot, bool showStatusError)
    {
        if (_tweakCoordinator.IsDisposed || snapshot.Generation != _tweakCoordinator.Generation) return;
        var state = new Dictionary<string, (bool ok, bool applied)>(snapshot.Entries.Count, StringComparer.Ordinal);
        foreach (var (id, entry) in snapshot.Entries)
            state[id] = (entry.Applicable, entry.Applied);
        _state = state;
        if (_homeChecked)
        {
            // chosen — уже выбирал сам, остальное не навязываем
            _adviceTodo = snapshot.TweaksChosen ? new() : _tweaks.Where(t => t.Rec && state.TryGetValue(t.Id, out var value) && value.ok && !value.applied).Select(t => t.Id).ToList();
            var gameIds = Catalog.Preset("gaming", _tweaks).ToHashSet();
            _adviceGameTodo = snapshot.TweaksChosen ? new() : _tweaks.Where(t => gameIds.Contains(t.Id) && !t.Rec && t.Risk < 2 && t.CanRevert && state.TryGetValue(t.Id, out var value) && value.ok && !value.applied).Select(t => t.Id).ToList();
            RenderCheckAdvice();
        }
        if (_tweakRowsRequested)
        {
            try { RenderTweakRows(snapshot.Generation); }
            catch (Exception ex) { ShowTweakLoadError(ex, showStatusError: showStatusError || PageTweaks.IsVisible); }
        }
    }

    private bool _tweaksUiInitialized;
    private bool _tweakRowsRequested;
    private int _renderedTweaksGen;

    private void EnsureTweakRows()
    {
        if (!_tweaksUiInitialized)
        {
            _tweaksUiInitialized = true;
            InitTweaks();
        }
        _tweakRowsRequested = true;
        if (_tweakCoordinator.IsDisposed) return;
        var current = _tweakCoordinator.Current;
        if (current == null || !current.IsCompleteFor(TweakIds)) return;
        if (_renderedTweaksGen == current.Generation && _tweakChecks.Count == _tweaks.Count) return;
        try { RenderTweakRows(current.Generation); }
        catch (Exception ex) { ShowTweakLoadError(ex, showStatusError: true); }
    }

    private void ShowTweakLoadError(Exception ex, bool showStatusError = true)
    {
        Log.Warn("Список настроек: " + ex.Message);
        Log.Skip(ex.ToString());
        _renderedTweaksGen = 0;
        _tweakChecks.Clear(); _tweakRows.Clear(); _tweakRowBars.Clear(); _catHeaders.Clear(); _tweakCats.Clear(); _tweakCatSurfaces.Clear();
        if (_tweakCoordinator.IsDisposed || (!_tweakRowsRequested && !PageTweaks.IsVisible)) return;
        if (showStatusError)
            ShowError(TweakList, "Не получилось загрузить настройки.", () => RefreshTweaksAsync(showStatusError: true));
        else
            RenderTweakErrorPlaceholder("Не получилось загрузить настройки.");
    }

    private void RenderTweakErrorPlaceholder(string msg)
    {
        TweakList.Children.Clear();
        var row = new Border { Style = (Style)FindResource("Row") };
        var dp = new DockPanel();
        var btn = new Button { Content = "Повторить", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        btn.Click += (_, _) => Fire(() => RefreshTweaksAsync(showStatusError: true), "Повтор");
        DockPanel.SetDock(btn, Dock.Right);
        dp.Children.Add(btn);
        dp.Children.Add(new TextBlock { Text = msg, Foreground = B("Warn"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        row.Child = dp;
        TweakList.Children.Add(row);
    }

    private void RenderTweakRows(int snapshotGen)
    {
        var state = _state;
        TweakList.Children.Clear(); _tweakChecks.Clear(); _tweakRows.Clear(); _tweakRowBars.Clear(); _catHeaders.Clear(); _tweakCats.Clear(); _tweakCatSurfaces.Clear();
        bool first = true;
        foreach (var cat in Catalog.Categories)
        {
            var items = _tweaks.Where(t => t.Cat == cat).ToList();
            if (items.Count == 0) continue;
            var (head, cnt) = ListHeader(cat, first); first = false;
            TweakList.Children.Add(head); _catHeaders[cat] = head;
            _tweakCats.Add((cat, cnt, items));
            var surface = MakeGroupedSurface(out var stack);
            _tweakCatSurfaces[cat] = (surface, stack);
            foreach (var t in items)
            {
                var entry = state.TryGetValue(t.Id, out var st) ? st : (ok: false, applied: false);
                stack.Children.Add(TweakRow(t, entry.ok, entry.applied));
            }
            UpdateGroupDividers(stack);
            TweakList.Children.Add(surface);
        }
        FilterTweaks();
        UpdateCount();
        SyncTweakPreviewAfterBuild();
        _renderedTweaksGen = snapshotGen;
    }

    /// <summary>Компактная 1-строчная строка настройки: [CheckBox] Название слева, [Осторожно/Риск] + [⋯] справа, описание в ToolTip.</summary>
    private Border TweakRow(Tweak t, bool ok, bool applied)
    {
        var title = new TextBlock
        {
            Text = t.Name,
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap
        };
        UIElement left;
        if (!ok)
        {
            var notFit = TagText("не подходит", "Sub", 12);
            notFit.ToolTip = "Не подходит этому компьютеру: не действует в этой версии, редакции или с этими настройками Windows";
            left = new TitleLine(title, notFit);
        }
        else
        {
            left = title;
        }

        UIElement? rightTag = t.Risk switch
        {
            1 => Chip("Осторожно", "Warn"),
            2 => new Border
            {
                Child = Chip("Высокий риск", "Bad"),
                ToolTip = "Высокий риск: снижает защиту системы или может нарушить работу отдельных программ и игр"
            },
            _ => null
        };

        // галочка = состояние; изменения — кнопкой «Применить». Сделанное без отмены (удалённые приложения) снять нельзя
        bool keep = _tweakSel.Contains(t.Id);   // после перестройки списка ручной выбор сохраняется
        var cb = new CheckBox
        {
            IsEnabled = ok && (!applied || t.CanRevert),
            IsChecked = keep ? !applied : applied,
            ToolTip = applied && !t.CanRevert ? "Уже применено. Отменить кнопкой отката нельзя" : null
        };
        void Changed()
        {
            if (cb.IsChecked != applied) _tweakSel.Add(t.Id); else _tweakSel.Remove(t.Id);
            SyncTweakToFirstRun(t.Id, cb.IsChecked == true);
            if (_tweakBatchGuard) return;
            UpdateCount();
            OnTweakRowToggled(t.Id, cb.IsChecked == true);
        }
        cb.Checked += (_, _) => Changed();
        cb.Unchecked += (_, _) => Changed();

        var menu = new ContextMenu();
        string details = TweakDetails(t);
        if (details.Length > 0)
        {
            var mi = new MenuItem { Header = "Подробнее" };
            mi.Click += (_, _) => Info(details, t.Name);
            menu.Items.Add(mi);
        }
        var more = MoreButton(menu);
        if (menu.Items.Count == 0) more.Visibility = Visibility.Hidden;   // место остаётся — строки стоят ровно

        var tipParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(t.Desc)) tipParts.Add(Typo.Nbsp(t.Desc)!);
        if (t.Reboot) tipParts.Add("Нужна перезагрузка.");
        if (!ok) tipParts.Add("Не подходит этому компьютеру: не действует в этой версии или редакции Windows.");
        string? rowTip = tipParts.Count > 0 ? string.Join("\n\n", tipParts) : null;

        var row = CompactSelRow(cb, left, icon: null, rightMeta: rightTag, more: more, minHeight: 42, rowTip: rowTip);
        if (row.Child is Grid rowGrid)
        {
            var accentBar = new Border
            {
                Width = 3,
                Height = 20,
                CornerRadius = new CornerRadius(1.5),
                Background = B("Accent"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(-11, 0, 0, 0),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            Grid.SetColumn(accentBar, 0);
            rowGrid.Children.Add(accentBar);
            _tweakRowBars[t.Id] = accentBar;
        }
        row.MouseEnter += (_, _) => OnTweakRowMouseEnter(t.Id);
        row.MouseLeave += (_, _) => OnTweakRowMouseLeave(t.Id);
        row.GotKeyboardFocus += (_, _) => PinTweakPreview(t.Id, showAfter: cb.IsChecked == true);
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (cb.IsEnabled) return;
            if (e.OriginalSource is DependencyObject d && (IsInside(d, cb) || IsInside(d, more))) return;
            PinTweakPreview(t.Id, showAfter: applied);
        };
        row.KeyDown += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, row) || cb.IsEnabled) return;
            if (e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Space)
            {
                PinTweakPreview(t.Id, showAfter: applied);
                e.Handled = true;
            }
        };
        if (!ok) row.Opacity = 0.5;
        _tweakChecks[t.Id] = cb; _tweakRows[t.Id] = row;
        return row;
    }

    /// <summary>Текст для «Подробнее»: только то, чего нет в строке. Описание, «не подходит» и плашка «Осторожно»
    /// уже видны — их не повторяем. Пусто — кнопки «⋯» у строки нет.</summary>
    private static string TweakDetails(Tweak t) => string.Join("\n\n", new[] {
        t.Hint == t.Desc ? null : t.Hint,
        t.Reboot ? "Нужна перезагрузка." : null,
        t.Risk == 2 ? "Высокий риск: снижает защиту системы или может нарушить работу отдельных программ и игр. Включайте, только если понимаете последствия." : null,
        t.CanRevert ? null
            : t.Id == "edge_remove" ? "Отменить кнопкой отката нельзя: Microsoft Edge можно установить заново вручную с сайта Microsoft."
            : t.Id == "onedrive" ? "Отменить кнопкой отката нельзя: OneDrive можно установить заново вручную с сайта Microsoft."
            : "Отменить кнопкой отката нельзя: часть удалённых приложений можно вернуть вручную через «Программы» → «Приложения Windows»."
    }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(Typo.Nbsp));

    /// <summary>Карточка «Изменения», счётчики разделов, фильтров и наборов.</summary>
    private void UpdateCount()
    {
        var (on, off) = Pending();
        int n = on.Count + off.Count;
        TweakCount.Text = n == 0
            ? "Галочка показывает состояние настройки. Отметь нужное и примени."
            : string.Join(" · ", new[]
            {
                on.Count > 0 ? $"включить: {on.Count}" : null,
                off.Count > 0 ? $"выключить: {off.Count}" : null
            }.Where(x => x != null));
        TweakRebootNote.Visibility = on.Concat(off).Any(t => t.Reboot) ? Visibility.Visible : Visibility.Collapsed;
        TweakOptions.Visibility = on.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnApply.Content = n > 0 ? $"Применить ({n})" : "Применить";
        BtnApply.Visibility = Visibility.Visible;
        SetOwn(BtnApply, n > 0);
        BtnResetSel.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (_, cnt, items) in _tweakCats)
        {
            int applied = items.Count(t => _state.TryGetValue(t.Id, out var st) && st.applied);
            int sel = items.Count(t => _tweakSel.Contains(t.Id));
            cnt.Inlines.Clear();
            cnt.Inlines.Add(new Run($"{applied} ИЗ {items.Count}"));
            if (sel > 0) cnt.Inlines.Add(new Run($"  ·  ИЗМЕНЕНО {sel}") { Foreground = B("Accent") });
        }
        TweakFilterAll.Content = $"Все · {_tweakRows.Count}";
        TweakFilterChanged.Content = n > 0 ? $"Изменено · {n}" : "Изменено";
        int modifiedCount = _tweaks.Count(t => _tweakRows.ContainsKey(t.Id) && IsTweakModified(t.Id));
        TweakFilterApplied.Content = modifiedCount > 0 ? $"Только изменённые · {modifiedCount}" : "Только изменённые";
        TweakFilterRisk.Content = $"Осторожно · {_tweaks.Count(t => t.Risk >= 1 && _tweakRows.ContainsKey(t.Id))}";
        if (n == 0 && TweakFilterChanged.IsChecked == true) TweakFilterAll.IsChecked = true;
        UpdatePresetButtons();
        RefreshTweakPreviewMeta();
    }

    private bool TweakOn(string id) => _state.TryGetValue(id, out var st) && st.applied;

    private bool IsTweakModified(string id) =>
        TweakDrift.IsModified(id, TweakOn(id), _tweakSel.Contains(id), _settings.AppliedTweakIds);

    /// <summary>Кнопки наборов: название, пояснение и сколько набор ещё отметит.</summary>
    private void UpdatePresetButtons()
    {
        var namesById = new Dictionary<string, string>(_tweaks.Count, StringComparer.Ordinal);
        foreach (var t in _tweaks) namesById[t.Id] = t.Name;

        foreach (var (b, name, desc, id) in new[] {
            (PRec, "Обычный", "16 рекомендованных настроек, которые можно вернуть", "recommended"),
            (PGame, "Игровой", "Обычный + игровой режим и оптимизация оконных игр", "gaming") })
        {
            int? add = null; bool allOn = false;
            IReadOnlyList<string> toAddNames = Array.Empty<string>();
            if (_tweakChecks.Count > 0)
            {
                var ids = Catalog.Preset(id, _tweaks).Where(x => _tweakChecks.TryGetValue(x, out var cb) && cb.IsEnabled && !TweakOn(x)).ToList();
                allOn = ids.Count == 0;
                var toAddIds = ids.Where(x => !_tweakSel.Contains(x)).ToList();
                add = toAddIds.Count;
                toAddNames = toAddIds.Select(x => namesById.TryGetValue(x, out var n) ? n : x).ToList();
            }
            var dp = new DockPanel();
            if (add != null)
            {
                var right = new TextBlock { Text = add > 0 ? $"+{add}" : "✓", Foreground = add > 0 ? B("Accent") : B("Ok"), FontWeight = FontWeights.SemiBold,
                                            FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                DockPanel.SetDock(right, Dock.Right);
                dp.Children.Add(right);
            }
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text") });
            sp.Children.Add(new TextBlock { Text = allOn ? "Уже всё включено" : add == 0 ? "Уже отмечено" : desc, FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
            dp.Children.Add(sp);
            b.Content = dp;
            b.IsEnabled = add != 0;
            b.ToolTip = FormatPresetTooltip(toAddNames);
        }
    }

    /// <summary>Текст подсказки для кнопки набора: сколько настроек добавит и какие именно.</summary>
    internal static string? FormatPresetTooltip(IReadOnlyList<string> toAddNames)
    {
        if (toAddNames == null || toAddNames.Count == 0) return null;
        var names = toAddNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (names.Count == 0) return null;

        const int maxShown = 6;
        var lines = new List<string>(Math.Min(names.Count, maxShown) + 2)
        {
            $"Отметит ещё {names.Count} {Plural(names.Count, "настройку", "настройки", "настроек")}:"
        };
        int shown = Math.Min(names.Count, maxShown);
        for (int i = 0; i < shown; i++)
            lines.Add("• " + names[i]);
        if (names.Count > maxShown)
            lines.Add($"… и ещё {names.Count - maxShown}");
        return string.Join("\n", lines);
    }

    /// <summary>Отмеченное: что включить (сейчас выключено) и что выключить (сейчас включено и можно отменить).</summary>
    private (List<Tweak> On, List<Tweak> Off) Pending()
    {
        var on = new List<Tweak>(); var off = new List<Tweak>();
        foreach (var t in _tweaks)
        {
            if (!_tweakSel.Contains(t.Id) || !_tweakChecks.TryGetValue(t.Id, out var cb) || !cb.IsEnabled) continue;
            if (!TweakOn(t.Id)) on.Add(t);
            else if (t.CanRevert) off.Add(t);
        }
        return (on, off);
    }

    /// <summary>«Например: «А», «Б». » — первые два названия для текста совета.</summary>
    private string TweakExamples(IEnumerable<string> ids)
    {
        var names = ids.Select(id => _tweaks.FirstOrDefault(t => t.Id == id)?.Name).Where(n => !string.IsNullOrEmpty(n)).Take(2).ToList();
        return names.Count == 0 ? "" : "Например: " + string.Join(", ", names.Select(n => "«" + n + "»")) + ". ";
    }

    /// <summary>
    /// «Где исправить» у советов о настройках: открыть «Настройки Windows», отметить именно эти пункты
    /// и показать только их — останется нажать «Применить». Страница — для опытных, поэтому сначала спрашиваем.
    /// </summary>
    private void OpenTweakAdvice(IReadOnlyCollection<string> ids)
    {
        if (!_settings.Advanced)
        {
            if (!ConfirmAdvanced()) return;
            SetAdvancedMode(true);
        }
        foreach (var id in ids) if (!TweakOn(id)) _tweakSel.Add(id);   // если строки ещё не построены — галочки встанут при построении
        SetPreset(ids);
        ShowPageByName("PageTweaks");
        UpdateCount();
        TweakFilterChanged.IsChecked = true;
        FilterTweaks();
        var first = ids.Select(id => _tweakRows.TryGetValue(id, out var r) ? r : null).FirstOrDefault(r => r != null && r.Visibility == Visibility.Visible);
        if (first != null) Highlight(first, "Отмеченные настройки ещё не включены. Проверь их и нажми «Применить».");
        else SetStatus("Отмечено в «Настройках Windows». Проверь и нажми «Применить».");
    }

    /// <summary>Набор отмечает свои выключенные настройки; уже отмеченное не снимается.</summary>
    private void SetPreset(IEnumerable<string> ids)
    {
        _tweakBatchGuard = true;
        try
        {
            foreach (var id in ids)
            {
                if (_tweakChecks.TryGetValue(id, out var cb))
                {
                    if (cb.IsEnabled && !TweakOn(id)) cb.IsChecked = true;
                }
                else if (_state.TryGetValue(id, out var st) && st.ok && !st.applied)
                {
                    _tweakSel.Add(id);
                }
            }
        }
        finally { _tweakBatchGuard = false; }
        if (_tweakChecks.Count > 0) UpdateCount();
    }

    /// <summary>Поиск + фильтр «Все / Изменено / Только изменённые / Осторожно». Пустые разделы прячутся вместе со ссылкой в «Разделах».</summary>
    private void FilterTweaks()
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        string q = Search.Text.Trim();
        int mode = TweakFilterChanged.IsChecked == true ? 1
            : TweakFilterApplied.IsChecked == true ? 2
            : TweakFilterRisk.IsChecked == true ? 3
            : 0;
        foreach (var t in _tweaks)
        {
            if (!_tweakRows.TryGetValue(t.Id, out var row)) continue;
            bool vis = q.Length == 0 || t.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (t.Desc ?? "").Contains(q, StringComparison.OrdinalIgnoreCase);
            if (mode == 1) vis &= _tweakSel.Contains(t.Id);
            if (mode == 2) vis &= IsTweakModified(t.Id);
            if (mode == 3) vis &= t.Risk >= 1;
            row.Visibility = vis ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var (cat, h) in _catHeaders)
        {
            bool any = _tweaks.Any(t => t.Cat == cat && _tweakRows.TryGetValue(t.Id, out var r) && r.Visibility == Visibility.Visible);
            h.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (_tweakCatSurfaces.TryGetValue(cat, out var grp))
            {
                grp.Surface.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                if (any) UpdateGroupDividers(grp.Stack);
            }
        }
        SyncTweakPreviewAfterFilter();
    }

    private void SavePreset()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Файл настроек Merno (*.json)|*.json", FileName = "Свой набор настроек.json" };
        if (dlg.ShowDialog(this) != true) return;
        var ids = _tweakChecks.Where(x => x.Value.IsChecked == true).Select(x => x.Key).ToArray();
        try
        {
            File.WriteAllText(dlg.FileName, UI.TweaksPlanner.SerializePreset(ids, App.Version));
            Log.Ok("Набор настроек сохранён: " + System.IO.Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex) { Log.Warn("Сохранение набора настроек: " + ex.Message); Warn("Не получилось сохранить файл. Выбери другую папку."); }
    }

    private void LoadPreset()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Файл настроек Merno (*.json)|*.json" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var ids = UI.TweaksPlanner.ParsePreset(File.ReadAllText(dlg.FileName));
            SetPreset(ids);
            Log.Ok("Набор настроек загружен: " + System.IO.Path.GetFileName(dlg.FileName));
        }
        catch (Exception ex) { Log.Warn("Загрузка набора настроек: " + ex.Message); Warn("Не удалось прочитать файл. Убедись, что это файл настроек Merno."); }
    }

    internal static bool NeedsAppxRefresh(IEnumerable<Tweak> sel, IEnumerable<Tweak>? undo = null) =>
        (undo == null ? sel : sel.Concat(undo)).Any(t => t.Id is "widgets" or "xbox_bar");

    internal static (string? DialogMessage, string StatusText, bool ShouldAskReboot) SummarizeApplyResult(
        int selectedCount,
        int appliedCount,
        int revertedCount,
        IReadOnlyList<string> failedApply,
        IReadOnlyList<string> failedRevert,
        bool anyReboot)
    {
        var allFailed = failedRevert.Concat(failedApply).ToList();
        int totalSuccess = appliedCount + revertedCount;
        bool hasFailure = allFailed.Count > 0 || (selectedCount > 0 && appliedCount == 0);

        string? dialogMessage = null;
        if (allFailed.Count > 0)
        {
            string header = (failedApply.Count > 0, failedRevert.Count > 0) switch
            {
                (true, true) => "Не всё получилось изменить:\n\n",
                (true, false) => "Не всё получилось включить:\n\n",
                _ => "Не всё получилось выключить:\n\n"
            };
            dialogMessage = header + string.Join("\n", allFailed);
        }
        else if (selectedCount > 0 && appliedCount == 0)
        {
            dialogMessage = "Не удалось применить выбранные настройки.";
        }

        string statusText = hasFailure
            ? (totalSuccess > 0
                ? $"Не удалось изменить часть настроек (выполнено: {totalSuccess}, ошибок: {allFailed.Count})."
                : "Не удалось применить выбранные настройки.")
            : (totalSuccess > 0
                ? $"Готово. Выполнено: {totalSuccess}." + (anyReboot ? " Часть изменений заработает после перезагрузки." : "")
                : "Изменений нет.");

        return (dialogMessage, statusText, anyReboot || totalSuccess > 3);
    }

    /// <summary>Перепроверяет только изменённые настройки вместо повторного прохода по всему каталогу.</summary>
    private async Task RefreshTweaksSubsetAsync(IEnumerable<Tweak> changedTweaks)
    {
        if (_tweakCoordinator.IsDisposed) return;
        var changedList = changedTweaks?.DistinctBy(t => t.Id).ToList() ?? new List<Tweak>();
        var subsetIds = changedList.Select(t => t.Id).ToArray();
        var s = _ctx.S;
        var outcome = await _tweakCoordinator.RefreshSubsetAsync(
            TweakIds,
            subsetIds,
            ct => Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                bool chosen = false;
                try { chosen = AdvicePolicy.TweaksChosen(Backup.List().Select(b => b.Data)); } catch { }
                var updates = new Dictionary<string, TweakEntryState>(changedList.Count, StringComparer.Ordinal);
                foreach (var t in changedList)
                {
                    ct.ThrowIfCancellationRequested();
                    bool ok = false, applied = false;
                    try { ok = t.Applicable(s); applied = ok && t.IsApplied(_ctx); }
                    catch (Exception ex) { Log.Skip($"{t.Name}: {ex.Message}"); }
                    updates[t.Id] = new TweakEntryState(ok, applied);
                }
                return new TweakSubsetData(updates, chosen);
            }, ct),
            ct => CaptureTweakStateAsync(ct, waitForAppx: false));
        if (_tweakCoordinator.IsDisposed) return;
        if (outcome.IsReady) ApplyTweakSnapshot(outcome.Snapshot!, showStatusError: true);
        else if (outcome.Status == TweakLoadStatus.Failed && outcome.Error != null)
            ShowTweakLoadError(outcome.Error, showStatusError: true);
    }

    /// <summary>«Применить»: включить новые галочки, выключить снятые.</summary>
    private async Task ApplyTweaksAsync()
    {
        if (_busy) return;
        var (sel, undo) = Pending();
        if (sel.Count + undo.Count == 0) { SetStatus("Изменений нет"); return; }
        var irreversible = sel.Where(t => !t.CanRevert).ToList();
        if (irreversible.Count > 0 && !Ask("Эти действия нельзя отменить кнопкой отката:\n\n" + string.Join("\n", irreversible.Select(t => "• " + t.Name)) + "\n\nПродолжить?", "Merno", MessageBoxImage.Warning, "Применить без отката")) return;
        var risky = sel.Where(t => t.Risk == 2).ToList();
        if (risky.Count > 0 && !Ask("У этих настроек высокий риск, они снижают защиту системы или могут сломать работу отдельных программ и игр:\n\n" + string.Join("\n", risky.Select(r => "• " + r.Name)) + "\n\nВключить выбранные настройки?", "Merno", MessageBoxImage.Warning, "Включить с риском")) return;
        // второе подтверждение для самых опасных (отключение запроса UAC): красное окно, по умолчанию — «Отмена»
        foreach (var t in sel)
        {
            if (t.Confirm is not string confirm) continue;
            string confirmBtn = t.Id == "uac_quiet" ? "Отключить запрос прав" : "Отключить защиту";
            if (!MernoDialog("Точно включить «" + t.Name + "»?", "Точно?", confirmBtn, "Отмена", true, B("Bad"), confirm)) return;
        }
        // точка восстановления — если среди изменений есть «Осторожно»/«Риск» или необратимое действие:
        // обычные настройки и так откатываются из копии Merno, а точка — это минута ожидания и место на диске
        bool rp = TweakRP.IsChecked == true && RestorePointPolicy.ShouldCreate(RestorePointOperation.Tweaks, sel), rep = TweakReport.IsChecked == true;
        if (rp && !Ask($"Применить выбранные настройки ({sel.Count + undo.Count})?\n\n{RestorePointPolicy.ConfirmNotice}", "Настройки Windows", MessageBoxImage.Question, "Применить")) return;
        if (rp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync(askUser: false);
            if (!proceed) return;
        }
        var applied = new List<Tweak>(); var reverted = new List<string>();
        var failedApply = new List<string>(); var failedRevert = new List<string>();
        // полоска внизу: сначала то, что выключается, потом то, что включается
        QueueStart("Настройки Windows", undo.Select(t => "Выключить: " + t.Name).Concat(sel.Select(t => t.Name)));
        bool started = await Busy("Применяю изменения…", () =>
        {
            int qi = 0;
            foreach (var t in undo)
            {
                QueueSet(qi, QState.Now);
                var (ok, msg) = Backup.RevertTweak(t, _ctx);
                QueueSet(qi++, ok ? QState.Done : QState.Fail, msg);
                if (ok) reverted.Add(t.Name); else failedRevert.Add($"{t.Name}: {msg}");
            }
            if (sel.Count > 0)
            {
                Log.Head($"Включение: {sel.Count} {Plural(sel.Count, "настройка", "настройки", "настроек")}");
                using var backupSession = Backup.Session();
                foreach (var t in sel)
                {
                    QueueSet(qi, QState.Now);
                    try { t.Apply(_ctx); applied.Add(t); Log.Ok(t.Name); QueueSet(qi, QState.Done); }
                    catch (Exception ex)
                    {
                        string reason = ForPerson(ex, "Не получилось включить");
                        Log.Warn($"{t.Name}: {ex.Message}");
                        QueueSet(qi, QState.Fail, reason);
                        failedApply.Add($"{t.Name}: {reason}");
                    }
                    qi++;
                }
                Backup.Save();
                _ctx.RefreshAppx(force: NeedsAppxRefresh(sel, undo));
                if (rep && _ctx.S != null) _lastReport = Report.Write(_ctx.S, applied, 0);
            }
            Log.Head(failedApply.Count + failedRevert.Count > 0 ? "Завершено с ошибками" : "Готово");
        });
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        QueueFinish();
        if (!started) return;
        foreach (var t in sel.Concat(undo)) _tweakSel.Remove(t.Id);
        var failedRevertSet = failedRevert.Select(x => x.Split(':')[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var revertedIds = undo.Where(t => !failedRevertSet.Contains(t.Name)).Select(t => t.Id).ToList();
        if (applied.Count > 0 || revertedIds.Count > 0)
        {
            TweakDrift.RecordTweakChanges(
                _settings,
                applied.Select(t => t.Id),
                revertedIds,
                TweakDrift.BuildSnapshot(_ctx.S));
            _settings.Save();
            RemoveRestoredFromDrift(applied.Select(t => t.Id));
        }
        // список перестраивается на месте: прокрутка и фильтр остаются
        double offset = TweakScroll.VerticalOffset;
        await RefreshTweaksSubsetAsync(sel.Concat(undo));
        if (_tweakCoordinator.IsDisposed) return;
        _ = Dispatcher.BeginInvoke(() => TweakScroll.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);
        UpdatePlan();
        MarkStartupDirty();
        var summary = SummarizeApplyResult(sel.Count, applied.Count, reverted.Count, failedApply, failedRevert, applied.Any(t => t.Reboot));
        if (summary.DialogMessage != null) Warn(summary.DialogMessage);
        SetStatus(summary.StatusText);
        if (summary.ShouldAskReboot) AskReboot();
    }
}
