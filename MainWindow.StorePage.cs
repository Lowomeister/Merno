// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Страница «Приложения Windows».
public partial class MainWindow
{
    private readonly List<(FrameworkElement Header, Border Surface, StackPanel Stack)> _storeGroups = new();
    private bool _storeBuilt;
    private long _storeSeenMutation = -1;

    private void OnStoreFilterChanged(object sender, TextChangedEventArgs e) => FilterStore();

    private void FilterStore()
    {
        if (StoreFilter == null || StoreFilterHint == null) return;
        StoreFilterHint.Visibility = StoreFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        string q = StoreFilter.Text.Trim();
        foreach (var (head, surface, stack) in _storeGroups)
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

    // ---------- вернуть встроенные приложения ----------
    private Task BuildStoreAsync() => BuildStoreAsync(force: false);

    private async Task BuildStoreAsync(bool force)
    {
        if (!force && _storeBuilt && _storeSeenMutation == Uninstall.MutationVersion)
            return;

        int gen = ++_genStore;
        try
        {
        _storeBuilt = false;
        StoreList.Children.Clear();
        _storeGroups.Clear();
        StoreList.Children.Add(new TextBlock { Text = "Проверяю, какие приложения сейчас стоят…", Foreground = B("Sub") });
        var apps = Apps.Load().Where(a => a.tab == "store").ToList();
        HashSet<string> installed = new(); bool? store = true; bool wg = false, appxFailed = false;
        WingetSetup.State wgState = WingetSetup.State.Missing;
        await Task.Run(() =>
        {
            wgState = WingetSetup.Check();
            wg = wgState == WingetSetup.State.Ok;
            installed = Apps.Installed(apps, onAppxFailed: () => appxFailed = true);
            store = Apps.StorePresent();
        });
        if (gen != _genStore) return;
        _wingetOk = wg;
        StoreList.Children.Clear();
        _storeGroups.Clear();
        if (appxFailed)
        {
            // список приложений не получен: «нет на компьютере» писать нельзя, мы просто не знаем
            ShowError(StoreList, "Не удалось получить список приложений Windows. Это не значит, что их нет. Нажмите «Повторить».", () => BuildStoreAsync(force: true));
            if (!_wingetOk) StoreList.Children.Add(WingetBanner(wgState));
            return;
        }
        if (store == null)
            StoreList.Children.Add(new TextBlock { Text = "Не удалось проверить, установлен ли Microsoft Store. Попробуйте открыть страницу ещё раз.", Foreground = B("Warn"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        else if (store == false)
        {
            // без Магазина приложения не вернуть — сначала предлагаем поставить его
            // как плашка «Программы не ставятся автоматически»: жёлтая полоса слева
            var warn = new Border { Style = (Style)FindResource("RowStatic"), BorderThickness = new Thickness(2, 0, 0, 0), BorderBrush = B("Warn"), Margin = new Thickness(0, 0, 0, 12) };
            var dp = new DockPanel();
            var btn = new Button { Content = "Установить Microsoft Store", Style = (Style)FindResource(wg ? "Primary" : "Outline"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(btn, Dock.Right);
            btn.Click += (_, _) => EnqueueOrRun("Установка Microsoft Store", async () =>
            {
                if (BlockedByWinInstall("Установите Microsoft Store")) return;
                if (!App.IsAdmin)
                {
                    btn.IsEnabled = false; btn.Content = "Устанавливаю…";
                    var jr = await RunElevatedJobAsync(new ElevatedJob { InstallStore = true }, "Устанавливаю Microsoft Store с правами администратора…");
                    if (jr == null) { btn.IsEnabled = true; btn.Content = "Установить Microsoft Store"; return; }
                    if (jr.Installed > 0) await BuildStoreAsync(force: true);
                    else { btn.IsEnabled = true; btn.Content = "Установить Microsoft Store"; Info(string.IsNullOrEmpty(jr.Message) ? "Microsoft Store не установился." : jr.Message); }
                    return;
                }
                btn.IsEnabled = false; btn.Content = "Устанавливаю…";
                bool ok = false;
                if (!await Busy("Устанавливаю Microsoft Store…", () => ok = Apps.InstallStore())) { btn.IsEnabled = true; btn.Content = "Установить Microsoft Store"; return; }
                if (ok) await BuildStoreAsync(force: true);
                else { btn.IsEnabled = true; btn.Content = "Установить Microsoft Store";
                       Info("Microsoft Store не установился. Перезагрузите компьютер и попробуйте ещё раз."); }
            }, "Microsoft Store");
            var sp = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            sp.Children.Add(new TextBlock { Text = "Microsoft Store не найден", FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Warn"), TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = "Merno восстанавливает встроенные приложения через Microsoft Store. Сначала нужно установить магазин; это может занять несколько минут.", Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            dp.Children.Add(btn); dp.Children.Add(sp);
            warn.Child = dp;
            StoreList.Children.Add(warn);
        }
        if (!_wingetOk)
            StoreList.Children.Add(WingetBanner(wgState));   // нет или старый winget — Merno поставит его сам (MainWindow.Apps.cs)
        // галочки: вернуть или удалить несколько приложений разом (MainWindow.Batch.cs)
        _storeGrp.All = apps; _storeGrp.Installed = new HashSet<string>(installed, StringComparer.OrdinalIgnoreCase); _storeGrp.Rebuild = () => BuildStoreAsync(force: true);
        BuildGroupCard(StoreSelBar, _storeGrp);
        RenderStoreGroups();
        if (store == true)
        {
            _storeBuilt = true;
            _storeSeenMutation = Uninstall.MutationVersion;
        }
        }
        catch (Exception ex)
        {
            Log.Warn("Приложения Windows: " + ex.Message); Log.Skip(ex.ToString());
            if (gen == _genStore) ShowError(StoreList, "Не получилось проверить приложения Windows.", () => BuildStoreAsync(force: true));
        }
    }

    private void RenderStoreList()
    {
        foreach (var (head, surface, _) in _storeGroups)
        {
            StoreList.Children.Remove(head);
            StoreList.Children.Remove(surface);
        }
        _storeGroups.Clear();
        _storeGrp.Checks.Clear();
        RenderStoreGroups();
    }

    private void RenderStoreGroups()
    {
        var apps = _storeGrp.All;
        var installed = _storeGrp.Installed;
        var cmp = StringComparer.CurrentCultureIgnoreCase;

        if (_storeSortMode == 0)
        {
            bool firstCat = true;
            foreach (var grp in apps.GroupBy(a => a.category))
            {
                string cat = grp.Key ?? "";
                var head = GroupHeader(cat, grp.Count(), grp.Count(a => installed.Contains(a.name)), firstCat);
                firstCat = false;
                var surface = MakeGroupedFlowSurface(out var stack, _storeViewColumns);
                _storeGroups.Add((head, surface, stack));
                StoreList.Children.Add(head);
                foreach (var a in grp.OrderBy(a => installed.Contains(a.name)))
                {
                    var r = AppRow(a, installed.Contains(a.name), "В Microsoft Store", installLabel: "Вернуть", showUninstall: true,
                                   selectableSet: _storeGrp.Sel, register: cb => _storeGrp.Checks[a.name] = cb, grouped: true, compactSingleLine: true);
                    r.Tag = a.name + " " + a.desc;
                    stack.Children.Add(r);
                }
                UpdateGroupDividers(stack);
                StoreList.Children.Add(surface);
            }
        }
        else
        {
            IEnumerable<AppItem> ordered = _storeSortMode == 1
                ? apps.OrderBy(a => a.name, cmp)
                : apps.OrderBy(a => installed.Contains(a.name)).ThenBy(a => a.name, cmp);
            string title = _storeSortMode == 1 ? "Приложения Windows (А–Я)" : "Приложения Windows (сначала удалённые)";
            var head = GroupHeader(title, apps.Count, apps.Count(a => installed.Contains(a.name)), first: true);
            var surface = MakeGroupedFlowSurface(out var stack, _storeViewColumns);
            _storeGroups.Add((head, surface, stack));
            StoreList.Children.Add(head);
            foreach (var a in ordered)
            {
                var r = AppRow(a, installed.Contains(a.name), "В Microsoft Store", installLabel: "Вернуть", showUninstall: true,
                               selectableSet: _storeGrp.Sel, register: cb => _storeGrp.Checks[a.name] = cb, grouped: true, compactSingleLine: true);
                r.Tag = a.name + " " + a.desc;
                stack.Children.Add(r);
            }
            UpdateGroupDividers(stack);
            StoreList.Children.Add(surface);
        }
        FilterStore();
    }

}
