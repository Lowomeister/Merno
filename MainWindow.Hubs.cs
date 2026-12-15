// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;

namespace Merno;

// H2 5-Hub top navigation state machine and Concept 3 lightweight left HubSubNav.
public partial class MainWindow
{
    private bool _hubSync;
    private int _hubUpdatesCount;
    private Border? _hubUpdatesBadge;
    private TextBlock? _hubUpdatesBadgeText;
    private FrameworkElement? _lastHubPage;
    private bool? _lastHubAdvanced;

    private void InitHubs()
    {
        HubOverview.Checked += (_, _) =>
        {
            if (_hubSync) return;
            ShowPage(HomeStart());
        };
        HubOverview.Click += (_, _) =>
        {
            if (PageHome.Visibility != Visibility.Visible && PageFirstRun.Visibility != Visibility.Visible)
                ShowPage(HomeStart());
        };
        HubApps.Checked += (_, _) =>
        {
            if (_hubSync) return;
            ShowPage(PageApps);
        };
        HubDisk.Checked += (_, _) =>
        {
            if (_hubSync) return;
            ShowPage(PageClean);
        };
        HubSystem.Checked += (_, _) =>
        {
            if (_hubSync) return;
            ShowPage(PageStartup);
        };
        HubTools.Checked += (_, _) =>
        {
            if (_hubSync) return;
            ShowPage(PageTools);
        };

        // Keep HubSubNav active item synced when switching internal Drivers / Windows Update tabs
        DrvTabDrv.Checked += (_, _) => { if (PageDrivers.Visibility == Visibility.Visible) SyncHubState(PageDrivers); };
        DrvTabWin.Checked += (_, _) => { if (PageDrivers.Visibility == Visibility.Visible) SyncHubState(PageDrivers); };

        SyncHubState(PageHome);
    }

    /// <summary>Updates the live badge count on the "Обновления" sub-nav item in the Apps hub.</summary>
    partial void OnAppUpdatesCountChanged(int count) => SetHubUpdatesBadge(count);

    internal void SetHubUpdatesBadge(int count)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetHubUpdatesBadge(count));
            return;
        }
        _hubUpdatesCount = Math.Max(0, count);
        ApplyHubUpdatesBadge();
    }

    private void ApplyHubUpdatesBadge()
    {
        if (_hubUpdatesBadge == null || _hubUpdatesBadgeText == null) return;
        _hubUpdatesBadgeText.Text = _hubUpdatesCount.ToString();
        _hubUpdatesBadge.Visibility = _hubUpdatesCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHubResponsive(double width)
    {
        if (width <= 0) return;
        bool compact = width < 980;
        if (HubSubNav != null)
        {
            HubSubNav.Width = compact ? 184 : 220;
            HubSubNav.Padding = compact ? new Thickness(10, 18, 10, 18) : new Thickness(12, 20, 12, 20);
        }
        if (NavSearch != null)
        {
            NavSearch.MinWidth = 136;
            NavSearch.Width = compact ? 140 : 210;
        }
    }

    private void RefreshHubSubNavForMode()
    {
        if (_lastHubPage != null && _lastHubAdvanced != _settings.Advanced)
            SyncHubState(_lastHubPage);
    }

    private void SyncHubState(FrameworkElement page)
    {
        if (HubOverview == null || HubSubNav == null || HubSubNavList == null) return;
        _lastHubPage = page;
        _lastHubAdvanced = _settings.Advanced;

        var pageAppUpdates = FindName("PageAppUpdates") as FrameworkElement;

        bool isOverview = page == PageHome || page == PageSystem || page == PageFirstRun;
        bool isDisk = page == PageClean;
        bool isApps = page == PageApps
            || (pageAppUpdates != null && page == pageAppUpdates)
            || page == PageRuntime
            || page == PageUninstall
            || page == PageStore;
        bool isSystem = page == PageStartup || page == PageDrivers || page == PageTweaks || page == PageMenu;
        bool isTools = page == PageTools || page == PageQuick || page == PageRollback || page == PageLog;

        _hubSync = true;
        try
        {
            HubOverview.IsChecked = isOverview;
            HubApps.IsChecked = isApps;
            HubDisk.IsChecked = isDisk;
            HubSystem.IsChecked = isSystem;
            HubTools.IsChecked = isTools;
        }
        finally { _hubSync = false; }

        _navSync = true;
        try
        {
            foreach (var r in new System.Windows.Controls.Primitives.ToggleButton?[]
            {
                NavHome, NavClean, NavTools, NavContact, NavApps, NavDrivers, NavUpdates,
                NavRollback, NavLog, NavStartup, NavRuntime, NavStore, NavTweaks, NavMenu, NavQuick, NavSystem
            })
            {
                if (r != null) r.IsChecked = false;
            }
            NavSearch.IsChecked = page == PageSearch;
            NavHelp.IsChecked = page == PageHelp;
            NavSettings.IsChecked = page == PageSettings;
        }
        finally { _navSync = false; }

        HubSubNavList.Children.Clear();
        _hubUpdatesBadge = null;
        _hubUpdatesBadgeText = null;

        if (isOverview || isDisk || (!isApps && !isSystem && !isTools))
        {
            HubSubNav.Visibility = Visibility.Collapsed;
            return;
        }

        HubSubNav.Visibility = Visibility.Visible;

        if (isApps)
        {
            AddSubNavTitle("ПРОГРАММЫ");
            AddSubNavItem("Каталог", page == PageApps, () => ShowPage(PageApps));
            AddSubNavItem(
                "Обновления",
                pageAppUpdates != null && page == pageAppUpdates,
                () => ShowPage(FindName("PageAppUpdates") as FrameworkElement ?? PageApps),
                withUpdatesBadge: true);
            AddSubNavItem("Компоненты и DLL", page == PageRuntime, () => ShowPage(PageRuntime));
            AddSubNavItem("Установленные", page == PageUninstall, () => ShowPage(PageUninstall));
            AddSubNavItem("Microsoft Store", page == PageStore, () => ShowPage(PageStore));
        }
        else if (isSystem)
        {
            AddSubNavTitle("СИСТЕМА");
            AddSubNavItem("Автозагрузка", page == PageStartup, () => ShowPage(PageStartup));
            AddSubNavItem("Драйверы", page == PageDrivers && DrvTabWin.IsChecked != true, () =>
            {
                DrvTabDrv.IsChecked = true;
                ShowPage(PageDrivers);
            });
            AddSubNavItem("Обновления Windows", page == PageDrivers && DrvTabWin.IsChecked == true, () =>
            {
                DrvTabWin.IsChecked = true;
                ShowPage(PageDrivers);
            });
            if (_settings.Advanced)
            {
                AddSubNavItem("Настройки Windows", page == PageTweaks, () => ShowPage(PageTweaks));
                AddSubNavItem("Контекстное меню", page == PageMenu, () => ShowPage(PageMenu));
            }
        }
        else if (isTools)
        {
            AddSubNavTitle("ИНСТРУМЕНТЫ");
            AddSubNavItem("Восстановление", page == PageTools, () => ShowPage(PageTools));
            AddSubNavItem("Быстрый доступ", page == PageQuick, () => ShowPage(PageQuick));
            AddSubNavItem("Откат изменений", page == PageRollback, () => ShowPage(PageRollback));
            AddSubNavItem("Журнал", page == PageLog, () => ShowPage(PageLog));
        }
    }

    private void AddSubNavTitle(string text)
    {
        HubSubNavList.Children.Add(new TextBlock
        {
            Text = text,
            Style = (Style)FindResource("RailSecTitle"),
            Margin = new Thickness(12, 0, 0, 10)
        });
    }

    private void AddSubNavItem(string label, bool isActive, Action onSelect, bool withUpdatesBadge = false)
    {
        var rb = new RadioButton
        {
            Style = (Style)FindResource("SubNavBtn"),
            IsChecked = isActive,
            ToolTip = label
        };

        if (withUpdatesBadge)
        {
            var dp = new DockPanel { LastChildFill = true };
            var badgeText = new TextBlock
            {
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Accent"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var badge = new Border
            {
                Background = B("AccentSoft"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 1, 7, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = badgeText
            };
            DockPanel.SetDock(badge, Dock.Right);
            dp.Children.Add(badge);
            dp.Children.Add(new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            rb.Content = dp;
            _hubUpdatesBadge = badge;
            _hubUpdatesBadgeText = badgeText;
            ApplyHubUpdatesBadge();
        }
        else
        {
            rb.Content = new TextBlock
            {
                Text = label,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        rb.Click += (_, _) => onSelect();
        HubSubNavList.Children.Add(rb);
    }
}
