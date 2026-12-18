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
    private readonly Dictionary<BuiltinApp, CheckBox> _builtinChecks = new();
    private int _winAppsFilter; // 0 = Все, 1 = Установлены, 2 = Удалены
    private bool? _winStorePresent;
    private bool _winStoreChecking;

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

    private Tweak? TweakById(string id) => _tweaks.FirstOrDefault(t => t.Id == id);

    private bool BuiltinInstalled(BuiltinApp b)
    {
        if (b.TweakId == null) return Uninstall.PackagesOf(b, _unApps).Count > 0;
        // Edge и OneDrive — только в расширенном режиме; «применено» значит «уже удалено»
        if (!_settings.Advanced) return false;
        var t = TweakById(b.TweakId);
        try { return t != null && !t.IsApplied(_ctx); } catch { return false; }
    }

    private bool StoreAppInstalled(AppItem a)
    {
        if (!string.IsNullOrWhiteSpace(a.match))
        {
            return _unApps.Any(u => u.AppxName != null &&
                ((u.Pkg ?? "").Contains(a.match, StringComparison.OrdinalIgnoreCase) ||
                 u.AppxName.Contains(a.match, StringComparison.OrdinalIgnoreCase)));
        }
        return _unApps.Any(u => string.Equals(u.Name, a.name, StringComparison.OrdinalIgnoreCase));
    }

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
        _builtinChecks.Clear();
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
            restoreBtn.Click += (_, _) => Fire(async () =>
            {
                if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
                if (BlockedByWinInstall("Восстановите Microsoft Store")) return;
                restoreBtn.IsEnabled = false; restoreBtn.Content = "Восстанавливаю…";
                bool ok = false;
                if (!App.IsAdmin)
                {
                    var jr = await RunElevatedJobAsync(new ElevatedJob { InstallStore = true }, "Восстанавливаю Microsoft Store…");
                    ok = jr != null && jr.Installed > 0;
                    if (jr != null && !ok && !string.IsNullOrEmpty(jr.Message)) Info(jr.Message);
                }
                else
                {
                    await Busy("Восстанавливаю Microsoft Store…", () => ok = Apps.InstallStore());
                }
                if (ok) { _winStorePresent = true; await BuildUninstallAsync(force: true); }
                else { restoreBtn.IsEnabled = true; restoreBtn.Content = "Восстановить Microsoft Store"; Info("Не удалось восстановить Microsoft Store. Попробуйте после перезагрузки."); }
            }, "Восстановление Microsoft Store");
            var wsp = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            wsp.Children.Add(new TextBlock { Text = "Microsoft Store не найден", FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Warn") });
            wsp.Children.Add(new TextBlock { Text = "Без магазина нельзя вернуть удалённые приложения Windows (выполнит wsreset -i).", Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 3, 0, 0) });
            wdp.Children.Add(restoreBtn); wdp.Children.Add(wsp);
            warn.Child = wdp;
            UnList.Children.Add(warn);
        }

        var allEntries = BuildUnifiedWindowsApps();
        int totalCnt = allEntries.Count;
        int instCnt = allEntries.Count(e => e.Installed);
        int remCnt = totalCnt - instCnt;

        var topBar = new DockPanel { Margin = new Thickness(0, 2, 0, 12) };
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

        var delSel = new Button { Content = "Удалить выбранные", Style = (Style)FindResource("Primary"), IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(delSel, Dock.Right);
        topBar.Children.Add(delSel);
        UnList.Children.Add(topBar);

        void Upd()
        {
            int n = _builtinChecks.Values.Count(c => c.IsChecked == true);
            delSel.IsEnabled = n > 0;
            delSel.Content = n > 0 ? $"Удалить выбранные ({n})" : "Удалить выбранные";
        }
        delSel.Click += (_, _) => Fire(() => RemoveBuiltinAsync(_builtinChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList()), "Приложения Windows");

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
                        if (item.Builtin != null)
                        {
                            await RemoveBuiltinAsync(new List<BuiltinApp> { item.Builtin });
                        }
                        else if (item.StoreApp != null)
                        {
                            var matched = _unApps.FirstOrDefault(u => u.AppxName != null && !string.IsNullOrWhiteSpace(item.StoreApp.match) &&
                                ((u.Pkg ?? "").Contains(item.StoreApp.match, StringComparison.OrdinalIgnoreCase) || u.AppxName.Contains(item.StoreApp.match, StringComparison.OrdinalIgnoreCase)));
                            if (matched != null)
                            {
                                var synthetic = new BuiltinApp { Name = item.Name, Desc = item.Desc, Pkgs = new[] { matched.Pkg ?? matched.AppxName! } };
                                await RemoveBuiltinAsync(new List<BuiltinApp> { synthetic });
                            }
                            else SetStatus("Приложение не найдено среди установленных");
                        }
                    }, "Приложения Windows");
                    DockPanel.SetDock(del, Dock.Right);
                    dp.Children.Add(del);

                    if (item.Builtin != null)
                    {
                        var cb = new CheckBox { Style = (Style)FindResource("Check"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                        cb.Checked += (_, _) => Upd(); cb.Unchecked += (_, _) => Upd();
                        DockPanel.SetDock(cb, Dock.Left);
                        dp.Children.Add(cb);
                        _builtinChecks[item.Builtin] = cb;
                    }
                }
                else if (item.StoreApp != null && !string.IsNullOrWhiteSpace(item.StoreApp.winget))
                {
                    var ret = new Button { Content = "Вернуть", Style = (Style)FindResource("Outline"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                    ret.Click += (_, _) => Fire(async () =>
                    {
                        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
                        if (BlockedByWinInstall("Установите приложение")) return;
                        ret.IsEnabled = false; ret.Content = "Возвращаю…";
                        bool ok = false; string? msg = null;
                        if (!App.IsAdmin)
                        {
                            var jr = await RunElevatedJobAsync(new ElevatedJob { InstallApps = new() { item.StoreApp.name } }, $"Возвращаю «{item.Name}»…");
                            ok = jr != null && jr.Installed > 0;
                            msg = jr?.Message;
                        }
                        else
                        {
                            await Busy($"Возвращаю «{item.Name}»…", () => (ok, msg) = Apps.Install(item.StoreApp));
                        }
                        if (ok) { Apps.InvalidateAppxCache(); await BuildUninstallAsync(force: true); SetStatus($"«{item.Name}» возвращено"); }
                        else { ret.IsEnabled = true; ret.Content = "Вернуть"; if (!string.IsNullOrEmpty(msg)) Warn(msg); }
                    }, "Возврат приложения Windows");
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

                string? pkgIcon = null;
                if (item.Builtin != null)
                {
                    pkgIcon = Uninstall.PackagesOf(item.Builtin, _unApps).Select(p => p.Icon).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                    if (string.IsNullOrWhiteSpace(pkgIcon))
                    {
                        if (item.Builtin.TweakId == "edge_remove" || item.Name.Contains("Edge", StringComparison.OrdinalIgnoreCase)) pkgIcon = "msedge.exe";
                        else if (item.Builtin.TweakId == "onedrive" || item.Name.Contains("OneDrive", StringComparison.OrdinalIgnoreCase)) pkgIcon = "OneDrive.exe";
                    }
                }
                var ico = CompactFileIcon(item.Name, pkgIcon ?? "");
                DockPanel.SetDock(ico, Dock.Left);
                dp.Children.Add(ico);

                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var nameTb = new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text"), TextTrimming = TextTrimming.CharacterEllipsis };
                if (item.Danger != null)
                    sp.Children.Add(new TitleLine(nameTb, Chip("Для опытных", "Bad")));
                else if (!item.Installed)
                    sp.Children.Add(new TitleLine(nameTb, Chip("Удалено", "Sub")));
                else
                    sp.Children.Add(new TitleLine(nameTb));

                if (!string.IsNullOrWhiteSpace(item.Desc))
                    sp.Children.Add(new ExpandText(Typo.Nbsp(item.Desc) ?? "") { Margin = new Thickness(0, 3, 0, 0) });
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
    }

    private async Task RemoveBuiltinAsync(List<BuiltinApp> items)
    {
        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
        if (BlockedByWinInstall("Удалите приложение")) return;
        if (items == null || items.Count == 0) return;
        var danger = items.Where(b => b.Danger != null).ToList();
        bool needsRp = items.Any(b => b.TweakId != null && TweakById(b.TweakId)?.CanRevert == false)
            && RestorePointPolicy.ShouldCreate(RestorePointOperation.IrreversibleBuiltinRemove);
        string text = (items.Count == 1 ? $"Удалить «{items[0].Name}»?" : "Удалить: " + string.Join(", ", items.Select(b => "«" + b.Name + "»")) + "?") +
                      "\n\nУдаление нельзя отменить в «Откате изменений». Некоторые приложения могут быть недоступны в Microsoft Store." +
                      (needsRp ? "\n\n" + RestorePointPolicy.ConfirmNotice : "");
        bool ok = danger.Count > 0
            ? MernoDialog(text, "Удаление приложений", "Удалить", "Отмена", true, B("Bad"), string.Join("\n\n", danger.Select(b => $"{b.Name}: {b.Danger}")))
            : Ask(text, "Удаление приложений", MessageBoxImage.Warning, "Удалить");
        if (!ok) return;
        if (!App.IsAdmin)
        {
            var job = Uninstall.BuildRemoveBuiltinJob(items, id => TweakById(id)?.CanRevert == false);
            job.RestorePoint = needsRp;
            var jr = await RunElevatedJobAsync(job, "Удаляю приложения с правами администратора…");
            if (jr == null) return;
            if (jr.Removed > 0 || jr.Applied > 0) Apps.InvalidateAppxCache();
            await BuildUninstallAsync();
            if (!string.IsNullOrEmpty(jr.Message)) Warn(jr.Message);
            else SetStatus(items.Count == 1 ? $"«{items[0].Name}» удалено" : $"Удалено приложений: {items.Count}");
            return;
        }
        // Edge и другое, чего не вернуть «Откатом», — сначала точка восстановления (как в «Настройках Windows»)
        if (needsRp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync();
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
        await BuildUninstallAsync();
        if (failed.Count > 0) Warn("Не получилось удалить: " + string.Join(", ", failed) + ". Попробуйте после перезагрузки.");
        else SetStatus(items.Count == 1 ? $"«{items[0].Name}» удалено" : $"Удалено приложений: {items.Count}");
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
        return t.IsApplied(_ctx) ? (true, null) : (false, "Не получилось удалить. Попробуйте после перезагрузки."
);
    }
}
