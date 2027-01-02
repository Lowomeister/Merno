// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Сортировка списков и удаление встроенных приложений Windows («Программы» → «Удалить»)
public partial class MainWindow
{
    private static readonly string[] UnSortOpts = { "по имени", "по размеру", "по дате установки" };

    private void InitSorting()
    {
        InitSort(UnSort, UnSortOpts, () => _settings.SortUninstall, i => _settings.SortUninstall = i, RenderUninstall);
        int startSort = Math.Clamp(_settings.SortStartup, 0, 3);
        StartSortCat.IsChecked = startSort == 0;
        StartSortAz.IsChecked = startSort == 1;
        StartSortZa.IsChecked = startSort == 2;
        StartSortStatus.IsChecked = startSort == 3;
        int unSort = Math.Clamp(_settings.SortUninstall, 0, 2);
        UnSortName.IsChecked = unSort == 0;
        UnSortSize.IsChecked = unSort == 1;
        UnSortDate.IsChecked = unSort == 2;
        NarrowToolbar(UnToolbarSide, searchMin: 240);
        BuildUnSelBar();
        UnViewAll.Checked += (_, _) => RenderUninstall();
        UnViewBuiltin.Checked += (_, _) => RenderUninstall();
    }

    private void OnUnSortModeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton rb || rb.Tag is not string s || !int.TryParse(s, out int mode)) return;
        if (_settings.SortUninstall == mode) return;
        _settings.SortUninstall = mode;
        _settings.Save();
        RenderUninstall();
    }

    /// <summary>Кнопка «Сортировка: …» с тёмным выпадающим меню. Выбор запоминается в настройках Merno.</summary>
    private void InitSort(Button btn, string[] opts, Func<int> get, Action<int> set, Action resort)
    {
        int Cur() => Math.Clamp(get(), 0, opts.Length - 1);
        void Label()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 8, 0) });
            sp.Children.Add(new TextBlock { Text = "Сортировка: " + opts[Cur()], VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 11, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 2, 0, 0) });
            btn.Content = sp;
        }
        Label();
        btn.Click += (_, _) =>
        {
            var cm = new ContextMenu { PlacementTarget = btn, Placement = PlacementMode.Bottom };
            for (int i = 0; i < opts.Length; i++)
            {
                int k = i;
                var mi = new MenuItem { Header = opts[k] };
                if (k == Cur()) { mi.FontWeight = FontWeights.SemiBold; mi.Foreground = B("Accent"); }
                mi.Click += (_, _) =>
                {
                    if (k == Cur()) return;
                    set(k); _settings.Save(); Label();
                    try { resort(); } catch (Exception ex) { Log.Warn("Сортировка: " + ex.Message); Log.Skip(ex.ToString()); }
                };
                cm.Items.Add(mi);
            }
            cm.IsOpen = true;
        };
    }

    // ---------- встроенные и приложения Windows (объединённый список без дублей) ----------
    private readonly Dictionary<string, CheckBox> _winAppChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _winAppSel = new(StringComparer.OrdinalIgnoreCase);
    private List<WinAppEntry> _winAppEntries = new();
    private bool _winAppBatchGuard;
    private int _winAppsFilter; // 0 = Все, 1 = Установлены, 2 = Удалены
    private bool? _winStorePresent;
    private bool _winStoreChecking;
    private HashSet<string>? _installedAppxNames;

    private sealed class WinAppEntry
    {
        public string Name = "";
        public string Desc = "";
        public string Category = "Приложения Windows";
        public string? Danger;
        public BuiltinApp? Builtin;
        public AppItem? StoreApp;
        public bool Installed;
        public string SearchTag = "";
    }

    private static string WinAppKey(WinAppEntry entry)
    {
        if (entry.Builtin != null)
        {
            if (!string.IsNullOrWhiteSpace(entry.Builtin.TweakId))
                return "builtin:tweak:" + entry.Builtin.TweakId;
            if (entry.Builtin.Pkgs.Length > 0 && !string.IsNullOrWhiteSpace(entry.Builtin.Pkgs[0]))
                return "builtin:pkg:" + entry.Builtin.Pkgs[0];
            return "builtin:name:" + entry.Builtin.Name;
        }
        if (entry.StoreApp != null)
        {
            if (!string.IsNullOrWhiteSpace(entry.StoreApp.winget))
                return "store:winget:" + entry.StoreApp.winget;
            if (!string.IsNullOrWhiteSpace(entry.StoreApp.match))
                return "store:match:" + entry.StoreApp.match;
            return "store:name:" + entry.StoreApp.name;
        }
        return "entry:" + entry.Name;
    }

    private void UpdateBuiltinSelBar()
    {
        int n = _winAppSel.Count;
        if (UnSelDock != null)
        {
            UnSelDock.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            UnDockCount.Text = $"Отмечено: {n}";
            BtnUnDockRemove.Content = n > 0 ? $"Удалить ({n})" : "Удалить";
            SetOwn(BtnUnDockRemove, n > 0);
        }
    }

    private void ClearBuiltinSelection()
    {
        _winAppBatchGuard = true;
        try
        {
            _winAppSel.Clear();
            foreach (var cb in _winAppChecks.Values)
                cb.IsChecked = false;
        }
        finally { _winAppBatchGuard = false; }
        UpdateBuiltinSelBar();
    }

    private async Task BatchUninstallBuiltinAsync()
    {
        var entries = _winAppEntries.Count > 0 ? _winAppEntries : BuildUnifiedWindowsApps();
        var selectedKeys = entries
            .Where(e => e.Installed && (e.Builtin != null || e.StoreApp != null) && _winAppSel.Contains(WinAppKey(e)))
            .Select(WinAppKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (selectedKeys.Length == 0)
        {
            Info("Среди отмеченных нет приложений, которые можно удалить.");
            return;
        }
        await SubmitOrExecuteSnapshotAsync(
            $"Удаление приложений Windows ({selectedKeys.Length})",
            "builtin:batch",
            selectedKeys,
            selectedKeys,
            ExecuteBatchUninstallBuiltinAsync);
    }

    private async Task ExecuteBatchUninstallBuiltinAsync(string[] selectedKeys)
    {
        if (BlockedByWinInstall("Удали приложения")) return;
        var keySet = new HashSet<string>(selectedKeys, StringComparer.OrdinalIgnoreCase);
        var entries = BuildUnifiedWindowsApps();
        var todo = entries
            .Where(e => e.Installed && (e.Builtin != null || e.StoreApp != null) && keySet.Contains(WinAppKey(e)))
            .ToList();
        if (todo.Count == 0)
        {
            foreach (var k in keySet) _winAppSel.Remove(k);
            UpdateBuiltinSelBar();
            Info("Среди отмеченных нет приложений, которые можно удалить.");
            return;
        }

        var danger = todo.Where(e => e.Builtin?.Danger != null).ToList();
        bool needsRp = todo.Any(e => e.Builtin?.TweakId != null && TweakById(e.Builtin.TweakId)?.CanRevert == false)
            && RestorePointPolicy.ShouldCreate(RestorePointOperation.IrreversibleBuiltinRemove);
        string targetList = "\n\n" + string.Join("\n", todo.Select(e => "• " + e.Name));
        string text = (todo.Count == 1
                ? $"Удалить «{todo[0].Name}»?"
                : $"Удалить {todo.Count} {Plural(todo.Count, "приложение", "приложения", "приложений")}?") +
            "\n\nУдаление нельзя отменить в «Откате изменений». Многие приложения Windows позже можно вернуть из Microsoft Store." +
            (todo.Count > 1 ? targetList : "");
        bool confirmed = danger.Count > 0
            ? MernoDialog(
                text,
                "Удаление приложений",
                "Удалить",
                "Отмена",
                true,
                B("Bad"),
                string.Join("\n\n", danger.Select(e => $"{e.Name}: {e.Builtin!.Danger}")))
            : Ask(text, "Удаление приложений", MessageBoxImage.Warning, "Удалить");
        if (!confirmed) return;

        if (needsRp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync("Удаление встроенных приложений", askUser: true);
            if (!proceed) return;
        }

        var apps = _unApps.ToList();
        var failed = new List<string>();
        var failReasons = new List<string>();
        var stopped = new List<string>();
        var processedKeys = new List<string>();
        int i = 0;
        QueueStart("Удаление приложений", todo.Select(e => e.Name));
        var stop = QueueStopToken;
        foreach (var entry in todo)
        {
            if (stop.IsCancellationRequested || _qStop)
            {
                for (int j = i; j < todo.Count; j++)
                    stopped.Add(todo[j].Name);
                break;
            }
            i++;
            (bool Ok, string? Error) r = (false, null);
            var st = todo.Count > 1 ? $"Удаляю {entry.Name} ({i} из {todo.Count})…" : $"Удаляю {entry.Name}…";
            QueueSet(i - 1, QState.Now);
            bool ran = await Busy(st, () =>
            {
                if (entry.Builtin != null)
                    r = entry.Builtin.TweakId != null ? RemoveViaTweak(entry.Builtin.TweakId) : Uninstall.RemoveBuiltin(entry.Builtin, apps);
                else if (entry.StoreApp != null)
                    r = Apps.Uninstall(entry.StoreApp);
            });
            if (!ran) { QueueFinish(); return; }
            processedKeys.Add(WinAppKey(entry));
            QueueSet(i - 1, r.Ok ? QState.Done : QState.Fail, r.Error);
            if (!r.Ok)
            {
                failed.Add(entry.Name);
                if (!string.IsNullOrWhiteSpace(r.Error)) failReasons.Add($"{entry.Name}: {r.Error}");
                Log.Warn($"Удаление «{entry.Name}»: {r.Error}");
            }
        }
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        QueueFinish();
        foreach (var k in processedKeys) _winAppSel.Remove(k);
        InvalidateProgramCaches();
        Apps.InvalidateAppxCache();
        await BuildUninstallAsync(force: true);
        if (failed.Count > 0)
        {
            Warn(failReasons.Count > 0
                ? string.Join("\n", failReasons.Take(4))
                : "Не получилось удалить: " + string.Join(", ", failed) + ". Попробуй после перезагрузки.");
        }
        SetStatus(FormatBatchStatus(
            todo.Count == 1 ? $"«{todo[0].Name}» удалено" : $"Удалено приложений: {todo.Count}",
            todo.Count, failed, stopped));
    }

    private Tweak? TweakById(string id) => _tweaks.FirstOrDefault(t => t.Id == id);

    private bool BuiltinInstalled(BuiltinApp b)
    {
        if (b.TweakId == null) return Uninstall.BuiltinInstalled(b, _unApps, _installedAppxNames);
        // Edge и OneDrive — только в расширенном режиме; «применено» значит «уже удалено»
        if (!_settings.Advanced) return false;
        var t = TweakById(b.TweakId);
        try { return t != null && !t.IsApplied(_ctx); } catch { return false; }
    }

    private bool StoreAppInstalled(AppItem a) => Uninstall.StoreAppInstalled(a, _unApps, _installedAppxNames);

    private List<WinAppEntry> BuildUnifiedWindowsApps()
    {
        var entries = new List<WinAppEntry>();
        var storeApps = Apps.Load().Where(a => a.tab == "store").ToList();
        var usedBuiltins = new HashSet<BuiltinApp>();

        foreach (var sa in storeApps)
        {
            BuiltinApp? matchedBuiltin = Uninstall.Builtin.FirstOrDefault(b =>
                !usedBuiltins.Contains(b) && (
                    (!string.IsNullOrWhiteSpace(sa.match) && b.Pkgs.Any(p => p.Contains(sa.match, StringComparison.OrdinalIgnoreCase) || sa.match.Contains(p, StringComparison.OrdinalIgnoreCase))) ||
                    string.Equals(b.Name, sa.name, StringComparison.OrdinalIgnoreCase)));
            if (matchedBuiltin != null) usedBuiltins.Add(matchedBuiltin);

            bool installed = matchedBuiltin != null ? BuiltinInstalled(matchedBuiltin) : StoreAppInstalled(sa);
            string desc = !string.IsNullOrWhiteSpace(sa.desc) ? sa.desc : (matchedBuiltin?.Desc ?? "");
            string pkgs = matchedBuiltin != null ? string.Join(" ", matchedBuiltin.Pkgs) : (sa.match ?? "");
            entries.Add(new WinAppEntry
            {
                Name = sa.name ?? matchedBuiltin?.Name ?? "",
                Desc = desc,
                Category = string.IsNullOrWhiteSpace(sa.category) ? "Приложения Windows" : sa.category,
                Danger = matchedBuiltin?.Danger,
                Builtin = matchedBuiltin,
                StoreApp = sa,
                Installed = installed,
                SearchTag = $"{sa.name} {matchedBuiltin?.Name} {desc} {pkgs} {sa.category}"
            });
        }

        foreach (var b in Uninstall.Builtin)
        {
            if (usedBuiltins.Contains(b)) continue;
            if (b.TweakId != null && !_settings.Advanced) continue;
            bool installed = BuiltinInstalled(b);
            entries.Add(new WinAppEntry
            {
                Name = b.Name,
                Desc = b.Desc,
                Category = b.TweakId != null ? "Системные компоненты (для опытных)" : "Предустановленные приложения",
                Danger = b.Danger,
                Builtin = b,
                StoreApp = null,
                Installed = installed,
                SearchTag = $"{b.Name} {b.Desc} {string.Join(" ", b.Pkgs)}"
            });
        }

        return entries;
    }

    private void RenderBuiltin()
    {
        _winAppChecks.Clear();
        _unGroups.Clear();

        if (_winStorePresent == null && !_winStoreChecking)
        {
            _winStoreChecking = true;
            _ = Task.Run(() => Apps.StorePresent()).ContinueWith(t =>
            {
                _winStoreChecking = false;
                if (t.Status == TaskStatus.RanToCompletion)
                {
                    _winStorePresent = t.Result;
                    if (_winStorePresent == false && UnViewBuiltin.IsChecked == true)
                        RenderUninstall();
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        if (_winStorePresent == false)
        {
            var warn = new Border { Style = (Style)FindResource("RowStatic"), BorderThickness = new Thickness(2, 0, 0, 0), BorderBrush = B("Warn"), Margin = new Thickness(0, 0, 0, 12) };
            var wdp = new DockPanel();
            var restoreBtn = new Button { Content = "Восстановить Microsoft Store", Style = (Style)FindResource("Primary"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(restoreBtn, Dock.Right);
            restoreBtn.Click += (_, _) => EnqueueOrRun("Восстановление Microsoft Store", async () =>
            {
                if (BlockedByWinInstall("Восстановите Microsoft Store")) return;
                restoreBtn.IsEnabled = false; restoreBtn.Content = "Восстанавливаю…";
                bool ok = false;
                await Busy("Восстанавливаю Microsoft Store…", () => ok = Apps.InstallStore());
                if (ok) { _winStorePresent = true; await BuildUninstallAsync(force: true); }
                else { restoreBtn.IsEnabled = true; restoreBtn.Content = "Восстановить Microsoft Store"; Info("Не удалось восстановить Microsoft Store. Попробуй после перезагрузки."); }
            }, "Восстановление Microsoft Store");
            var wsp = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            wsp.Children.Add(new TextBlock { Text = "Microsoft Store не найден", FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Warn") });
            wsp.Children.Add(new TextBlock { Text = "Merno восстанавливает встроенные приложения через Microsoft Store. Сначала нужно восстановить магазин; это может занять несколько минут.", Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            wdp.Children.Add(restoreBtn); wdp.Children.Add(wsp);
            warn.Child = wdp;
            UnList.Children.Add(warn);
        }

        var allEntries = BuildUnifiedWindowsApps();
        _winAppEntries = allEntries;
        var installedKeys = allEntries.Where(e => e.Installed && (e.Builtin != null || e.StoreApp != null))
            .Select(WinAppKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _winAppSel.IntersectWith(installedKeys);
        int totalCnt = allEntries.Count;
        int instCnt = allEntries.Count(e => e.Installed);
        int remCnt = totalCnt - instCnt;

        var topBar = new DockPanel { Margin = new Thickness(0, 2, 0, 12), LastChildFill = false };
        var filterBox = new Border { Style = (Style)FindResource("SegBox"), VerticalAlignment = VerticalAlignment.Center };
        var filterPanel = new StackPanel { Orientation = Orientation.Horizontal };
        void AddFilter(string text, int mode)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Seg"), GroupName = "winAppsFilter", Content = text, IsChecked = _winAppsFilter == mode };
            rb.Checked += (_, _) => { if (_winAppsFilter != mode) { _winAppsFilter = mode; RenderUninstall(); } };
            filterPanel.Children.Add(rb);
        }
        AddFilter($"Все ({totalCnt})", 0);
        AddFilter($"Установлены ({instCnt})", 1);
        AddFilter($"Удалены ({remCnt})", 2);
        filterBox.Child = filterPanel;
        DockPanel.SetDock(filterBox, Dock.Left);
        topBar.Children.Add(filterBox);
        UnList.Children.Add(topBar);

        var filtered = _winAppsFilter switch
        {
            1 => allEntries.Where(e => e.Installed).ToList(),
            2 => allEntries.Where(e => !e.Installed).ToList(),
            _ => allEntries
        };

        if (filtered.Count == 0)
        {
            UnList.Children.Add(new TextBlock
            {
                Text = _winAppsFilter == 2 ? "Удалённых приложений Windows нет." : "В этой категории приложений нет.",
                Foreground = B("Sub"),
                Margin = new Thickness(2, 8, 0, 0)
            });
            UpdateBuiltinSelBar();
            return;
        }

        bool firstGroup = true;
        foreach (var grp in filtered.GroupBy(e => e.Category))
        {
            var head = UninstallGroupHeader(grp.Key, grp.Count(), firstGroup);
            firstGroup = false;
            var surface = MakeGroupedFlowSurface(out var stack, _unViewColumns);

            foreach (var entry in grp.OrderByDescending(x => x.Installed).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var item = entry;
                var row = new Border { Style = (Style)FindResource("RowStatic"), Tag = item.SearchTag };
                var dp = new DockPanel();

                if (item.Installed)
                {
                    var del = new Button { Content = "Удалить", Style = (Style)FindResource("ActionRemove"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                    del.Click += (_, _) => Fire(async () =>
                    {
                        if (item.Builtin != null) await RemoveBuiltinAsync(new List<BuiltinApp> { item.Builtin });
                        else if (item.StoreApp != null) await RemoveStoreAppAsync(item.StoreApp, item.Name);
                    }, "Приложения Windows");
                    DockPanel.SetDock(del, Dock.Right);
                    dp.Children.Add(del);

                    if (item.Builtin != null || item.StoreApp != null)
                    {
                        string key = WinAppKey(item);
                        var cb = new CheckBox
                        {
                            Style = (Style)FindResource("Check"),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 10, 0),
                            IsChecked = _winAppSel.Contains(key),
                            ToolTip = "Отметить для удаления нескольких приложений"
                        };
                        cb.Checked += (_, _) =>
                        {
                            _winAppSel.Add(key);
                            if (!_winAppBatchGuard) UpdateBuiltinSelBar();
                        };
                        cb.Unchecked += (_, _) =>
                        {
                            _winAppSel.Remove(key);
                            if (!_winAppBatchGuard) UpdateBuiltinSelBar();
                        };
                        DockPanel.SetDock(cb, Dock.Left);
                        dp.Children.Add(cb);
                        _winAppChecks[key] = cb;
                        AttachRowCheckboxToggle(row, cb);
                    }
                }
                else if (item.StoreApp != null && !string.IsNullOrWhiteSpace(item.StoreApp.winget))
                {
                    var ret = new Button { Content = "Вернуть", Style = (Style)FindResource("Outline"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                    ret.Click += (_, _) => EnqueueOrRun($"Возврат «{item.Name}»", async () =>
                    {
                        if (BlockedByWinInstall("Установи приложение")) return;
                        ret.IsEnabled = false; ret.Content = "Возвращаю…";
                        bool ok = false; string? msg = null;
                        await Busy($"Возвращаю «{item.Name}»…", () => (ok, msg) = Apps.Install(item.StoreApp));
                        if (ok) { InvalidateProgramCaches(); Apps.InvalidateAppxCache(); await BuildUninstallAsync(force: true); SetStatus($"«{item.Name}» возвращено"); }
                        else { ret.IsEnabled = true; ret.Content = "Вернуть"; if (!string.IsNullOrEmpty(msg)) Warn(msg); }
                    }, "Возврат приложения Windows");
                    DockPanel.SetDock(ret, Dock.Right);
                    dp.Children.Add(ret);
                }
                else if (item.Builtin is { RestoreWingetId: { } restoreId } && !string.IsNullOrWhiteSpace(restoreId))
                {
                    var ret = new Button { Content = "Вернуть", Style = (Style)FindResource("Outline"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                    ret.Click += (_, _) => Fire(() => RestoreBuiltinAsync(item.Builtin, ret), "Возврат приложения Windows");
                    DockPanel.SetDock(ret, Dock.Right);
                    dp.Children.Add(ret);
                }
                else if (item.StoreApp != null && !string.IsNullOrWhiteSpace(item.StoreApp.url))
                {
                    var openBtn = new Button { Content = "В Store", Style = (Style)FindResource("Outline"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                    openBtn.Click += (_, _) => Sh.Open(item.StoreApp.url);
                    DockPanel.SetDock(openBtn, Dock.Right);
                    dp.Children.Add(openBtn);
                }

                var ico = WindowsAppIcon(item);
                DockPanel.SetDock(ico, Dock.Left);
                dp.Children.Add(ico);

                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var nameTb = new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap };
                if (item.Danger != null)
                    sp.Children.Add(new TitleLine(nameTb, Chip("Для опытных", "Bad"), !item.Installed ? Chip("Удалено", "Sub") : null));
                else if (!item.Installed)
                    sp.Children.Add(new TitleLine(nameTb, Chip("Удалено", "Sub")));
                else
                    sp.Children.Add(new TitleLine(nameTb));

                if (!string.IsNullOrWhiteSpace(item.Desc))
                    sp.Children.Add(new TextBlock { Text = Typo.Nbsp(item.Desc) ?? "", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0), ToolTip = item.Desc });
                if (item.Danger != null)
                    sp.Children.Add(new TextBlock { Text = Typo.Nbsp(item.Danger), Foreground = B("Bad"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });

                dp.Children.Add(sp);
                row.Child = dp;
                stack.Children.Add(row);
            }

            UpdateGroupDividers(stack);
            UnList.Children.Add(head);
            UnList.Children.Add(surface);
            _unGroups.Add((head, surface, stack));
        }

        if (!string.IsNullOrWhiteSpace(UnFilter?.Text))
            FilterUninstall();
        UpdateBuiltinSelBar();
    }

    /// <summary>Значок строки «Приложений Windows»: у установленных берём логотип пакета (работает без сети),
    /// у удалённых приложений каталога — картинку из Microsoft Store, у Edge/OneDrive — официальный значок.</summary>
    private FrameworkElement WindowsAppIcon(WinAppEntry item)
    {
        string? localIcon = FindWindowsAppLocalIcon(item);
        if (!string.IsNullOrWhiteSpace(localIcon)) return CompactFileIcon(item.Name, localIcon);
        if (item.StoreApp != null) return AppIcon(item.StoreApp);
        if (item.Builtin is { } builtin && (!string.IsNullOrWhiteSpace(builtin.IconStoreId) || !string.IsNullOrWhiteSpace(builtin.IconUrl)))
        {
            bool store = !string.IsNullOrWhiteSpace(builtin.IconStoreId);
            return AppIcon(new AppItem
            {
                name = builtin.Name,
                winget = store ? builtin.IconStoreId : null,
                url = store ? "ms-windows-store://pdp/?ProductId=" + builtin.IconStoreId : builtin.IconUrl
            });
        }
        return CompactFileIcon(item.Name, "");
    }

    /// <summary>Логотип уже установленного пакета (Appx) или exe Edge/OneDrive из общего списка установленных программ.</summary>
    private string? FindWindowsAppLocalIcon(WinAppEntry item)
    {
        var packageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (item.Builtin != null)
            foreach (var pkg in item.Builtin.Pkgs) packageNames.Add(pkg);
        if (item.StoreApp?.match != null)
            foreach (var pkg in Uninstall.AppxNamesFromMatch(item.StoreApp.match)) packageNames.Add(pkg);
        if (packageNames.Count > 0)
        {
            foreach (var app in _unApps)
            {
                if (app.AppxName == null || string.IsNullOrWhiteSpace(app.Icon)) continue;
                if (packageNames.Any(pkg => Uninstall.AppxPackageMatches(pkg, app.Pkg, app.AppxName))) return app.Icon;
            }
        }
        // Edge и OneDrive устанавливаются как обычные программы и в списке Appx их нет.
        if (item.Builtin?.TweakId == "edge_remove")
        {
            var icon = _unApps.FirstOrDefault(a => a.AppxName == null &&
                string.Equals((a.Name ?? "").Trim(), "Microsoft Edge", StringComparison.OrdinalIgnoreCase))?.Icon;
            if (!string.IsNullOrWhiteSpace(icon)) return icon;
            foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
            {
                var exe = Path.Combine(Environment.GetFolderPath(folder), @"Microsoft\Edge\Application\msedge.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        if (item.Builtin?.TweakId == "onedrive")
        {
            var icon = _unApps.FirstOrDefault(a => a.AppxName == null &&
                (a.Name ?? "").Trim().StartsWith("Microsoft OneDrive", StringComparison.OrdinalIgnoreCase))?.Icon;
            if (!string.IsNullOrWhiteSpace(icon)) return icon;
            foreach (var folder in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                var root = Environment.GetFolderPath(folder);
                var exe = folder == Environment.SpecialFolder.LocalApplicationData
                    ? Path.Combine(root, @"Microsoft\OneDrive\OneDrive.exe")
                    : Path.Combine(root, @"Microsoft OneDrive\OneDrive.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        return null;
    }

    private async Task RemoveBuiltinAsync(List<BuiltinApp> items)
    {
        if (_busy) { EnqueueOrRun($"Удаление встроенных ({items.Count})", () => RemoveBuiltinAsync(items), "builtin:remove:" + string.Join(",", items.Select(x => x.Name))); return; }
        if (BlockedByWinInstall("Удали приложение")) return;
        if (items == null || items.Count == 0) return;
        var danger = items.Where(b => b.Danger != null).ToList();
        bool needsRp = items.Any(b => b.TweakId != null && TweakById(b.TweakId)?.CanRevert == false)
            && RestorePointPolicy.ShouldCreate(RestorePointOperation.IrreversibleBuiltinRemove);
        string text = (items.Count == 1 ? $"Удалить «{items[0].Name}»?" : "Удалить: " + string.Join(", ", items.Select(b => "«" + b.Name + "»")) + "?") +
                      "\n\nУдаление нельзя отменить в «Откате изменений». Некоторые приложения могут быть недоступны в Microsoft Store.";
        bool ok = danger.Count > 0
            ? MernoDialog(text, "Удаление приложений", "Удалить", "Отмена", true, B("Bad"), string.Join("\n\n", danger.Select(b => $"{b.Name}: {b.Danger}")))
            : Ask(text, "Удаление приложений", MessageBoxImage.Warning, "Удалить");
        if (!ok) return;
        if (needsRp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync("Удаление встроенных приложений", askUser: true);
            if (!proceed) return;
        }
        var apps = _unApps.ToList();
        var failed = new List<string>();
        int i = 0;
        QueueStart("Удаление приложений", items.Select(b => b.Name));
        foreach (var b in items)
        {
            i++;
            if (_qStop) break;
            (bool Ok, string? Error) r = (false, null);
            var st = items.Count > 1 ? $"Удаляю {b.Name} ({i} из {items.Count})…" : $"Удаляю {b.Name}…";
            QueueSet(i - 1, QState.Now);
            if (!await Busy(st, () => r = b.TweakId != null ? RemoveViaTweak(b.TweakId) : Uninstall.RemoveBuiltin(b, apps))) { QueueFinish(); return; }
            QueueSet(i - 1, r.Ok ? QState.Done : QState.Fail, r.Error);
            if (!r.Ok) { failed.Add(b.Name); Log.Warn($"Удаление «{b.Name}»: {r.Error}"); }
        }
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        QueueFinish();
        InvalidateProgramCaches();
        await BuildUninstallAsync();
        if (failed.Count > 0) Warn("Не получилось удалить: " + string.Join(", ", failed) + ". Попробуй после перезагрузки.");
        else SetStatus(items.Count == 1 ? $"«{items[0].Name}» удалено" : $"Удалено приложений: {items.Count}");
    }

    /// <summary>Удаляет приложение Windows из каталога Store, у которого нет своей записи в Builtin.
    /// Штатный путь Apps.Uninstall умеет и обычные, и защищённые пакеты (например, Калькулятор), не подменяя их встроенными.</summary>
    private async Task RemoveStoreAppAsync(AppItem app, string name)
    {
        if (_busy) { EnqueueOrRun($"Удаление «{name}»", () => RemoveStoreAppAsync(app, name), $"store:remove:{app.name}"); return; }
        if (BlockedByWinInstall("Удали приложение")) return;
        if (!Ask($"Удалить «{name}»?\n\nМногие приложения Windows позже можно вернуть в «Программы» → «Установленные».", "Удаление приложения", MessageBoxImage.Warning, "Удалить")) return;
        bool ok = false;
        string? message = null;
        await Busy($"Удаляю «{name}»…", () => (ok, message) = Apps.Uninstall(app));
        InvalidateProgramCaches();
        if (ok) Apps.InvalidateAppxCache();
        await BuildUninstallAsync(force: true);
        if (ok && !StoreAppInstalled(app)) SetStatus($"«{name}» удалено");
        else if (ok) Warn($"Windows сообщила об удалении, но «{name}» всё ещё установлено. Попробуй удалить его в «Параметры» → «Приложения».");
        else Warn(!string.IsNullOrEmpty(message) ? message : $"Не удалось удалить «{name}».");
    }

    /// <summary>Возвращает Edge или OneDrive после удаления: ставит официальный пакет winget и проверяет,
    /// что приложение действительно появилось. Раньше такие строки показывали «Удалено» без единой кнопки.</summary>
    private async Task RestoreBuiltinAsync(BuiltinApp builtin, Button ret)
    {
        if (_busy) { EnqueueOrRun($"Возврат «{builtin.Name}»", () => RestoreBuiltinAsync(builtin, ret), $"builtin:restore:{builtin.Name}"); return; }
        string? id = builtin.RestoreWingetId;
        if (string.IsNullOrWhiteSpace(id)) return;
        if (BlockedByWinInstall("Установи приложение")) return;
        ret.IsEnabled = false; ret.Content = "Возвращаю…";
        bool ok = false;
        string? message = null;
        await Busy($"Возвращаю «{builtin.Name}»…", () => (ok, message) = Apps.Install(new AppItem { name = builtin.Name, winget = id }));
        if (ok)
        {
            InvalidateProgramCaches();
            Apps.InvalidateAppxCache();
            await BuildUninstallAsync(force: true);
            if (BuiltinInstalled(builtin)) { SetStatus($"«{builtin.Name}» возвращено"); return; }
            ret.IsEnabled = true; ret.Content = "Вернуть";
            Warn($"«{builtin.Name}» установлено, но Windows пока не отображает его в списке. Перезагрузи компьютер и обновите список.");
            return;
        }
        ret.IsEnabled = true; ret.Content = "Вернуть";
        Warn(!string.IsNullOrEmpty(message) ? message : $"Не удалось вернуть «{builtin.Name}». Попробуй ещё раз.");
    }

    /// <summary>Строка из «Удалить», которую надо удалять как встроенное приложение: Edge (свой удалятель Microsoft блокирует),
    /// OneDrive и приложения Windows из списка Builtin. null — обычная программа.</summary>
    private static BuiltinApp? BuiltinFor(InstalledApp? a)
    {
        if (a == null) return null;
        if (a.AppxName == null)
        {
            string n = (a.Name ?? "").Trim();
            if (n.Equals("Microsoft Edge", StringComparison.OrdinalIgnoreCase)) return Uninstall.Builtin.FirstOrDefault(b => b.TweakId == "edge_remove");
            if (n.StartsWith("Microsoft OneDrive", StringComparison.OrdinalIgnoreCase)) return Uninstall.Builtin.FirstOrDefault(b => b.TweakId == "onedrive");
            return null;
        }
        return Uninstall.Builtin.FirstOrDefault(b => b.Pkgs.Any(p => string.Equals(p, a.Pkg, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Edge и OneDrive удаляются готовыми настройками из Tweaks.cs — без копии их логики.</summary>
    private (bool Ok, string? Error) RemoveViaTweak(string id)
    {
        var t = TweakById(id);
        if (t == null) return (false, "Не получилось удалить. Обновите Merno.");
        t.Apply(_ctx);
        return t.IsApplied(_ctx) ? (true, null) : (false, "Не получилось удалить. Попробуй после перезагрузки."
);
    }
}
