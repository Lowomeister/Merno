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
    private int _builtSubNavHub;
    private bool _builtSubNavAdvanced;
    private readonly List<(Func<FrameworkElement, bool> IsActive, RadioButton Button)> _subNavButtons = new();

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

        bool isOverview = page == PageHome || page == PageFirstRun;
        bool isDisk = page == PageClean || page == PageSmartAudit;
        bool isApps = page == PageApps
            || (pageAppUpdates != null && page == pageAppUpdates)
            || page == PageRuntime
            || page == PageUninstall
            || page == PageStore;
        bool isSystem = page == PageSystem || page == PageStartup || page == PageDrivers || page == PageTweaks || page == PageMenu;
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
        QueueHubIndicatorUpdate(animate: _hubIndicatorPlaced && (isOverview || isApps || isDisk || isSystem || isTools));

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

        if (isOverview || (!isApps && !isDisk && !isSystem && !isTools))
        {
            HubSubNav.Visibility = Visibility.Collapsed;
            ResetSubNavIndicator();
            return;
        }

        HubSubNav.Visibility = Visibility.Visible;
        int wantHub = isApps ? 1 : isSystem ? 2 : isDisk ? 4 : 3;
        if (_builtSubNavHub == wantHub && _builtSubNavAdvanced == _settings.Advanced && _subNavButtons.Count > 0)
        {
            foreach (var (checkActive, btn) in _subNavButtons)
                btn.IsChecked = checkActive(page);
            if (isApps) ApplyHubUpdatesBadge();
            QueueSubNavIndicatorUpdate(animate: _subNavPillPlaced);
            return;
        }

        _builtSubNavHub = wantHub;
        _builtSubNavAdvanced = _settings.Advanced;
        _subNavButtons.Clear();
        HubSubNavList.Children.Clear();
        ResetSubNavIndicator();
        _hubUpdatesBadge = null;
        _hubUpdatesBadgeText = null;

        if (isApps)
        {
            AddSubNavItem("Установить", p => p == PageApps, page, () => ShowPage(PageApps));
            AddSubNavItem(
                "Обновления",
                p => pageAppUpdates != null && p == pageAppUpdates,
                page,
                () => ShowPage(FindName("PageAppUpdates") as FrameworkElement ?? PageApps),
                withUpdatesBadge: true);
            AddSubNavItem("Установленные", p => p == PageUninstall, page, () => ShowPage(PageUninstall));
            AddSubNavItem("Компоненты и DLL", p => p == PageRuntime, page, () => ShowPage(PageRuntime));
        }
        else if (isDisk)
        {
            AddSubNavItem("Очистка", p => p == PageClean, page, () => ShowPage(PageClean));
            AddSubNavItem("Умный аудит", p => p == PageSmartAudit, page, () => ShowPage(PageSmartAudit));
        }
        else if (isSystem)
        {
            AddSubNavItem("Мой компьютер", p => p == PageSystem, page, () => ShowPage(PageSystem));
            AddSubNavItem("Автозагрузка", p => p == PageStartup, page, () => ShowPage(PageStartup));
            AddSubNavItem("Драйверы", p => p == PageDrivers && DrvTabWin.IsChecked != true, page, () =>
            {
                DrvTabDrv.IsChecked = true;
                ShowPage(PageDrivers);
            });
            AddSubNavItem("Обновления Windows", p => p == PageDrivers && DrvTabWin.IsChecked == true, page, () =>
            {
                DrvTabWin.IsChecked = true;
                ShowPage(PageDrivers);
            });
            if (_settings.Advanced)
            {
                AddSubNavItem("Настройки Windows", p => p == PageTweaks, page, () => ShowPage(PageTweaks));
                AddSubNavItem("Контекстное меню", p => p == PageMenu, page, () => ShowPage(PageMenu));
            }
        }
        else if (isTools)
        {
            AddSubNavItem("Обслуживание", p => p == PageTools, page, () => ShowPage(PageTools));
            AddSubNavItem("Быстрый доступ", p => p == PageQuick, page, () => ShowPage(PageQuick));
            AddSubNavItem("Откат изменений", p => p == PageRollback, page, () => ShowPage(PageRollback));
            AddSubNavItem("Журнал", p => p == PageLog, page, () => ShowPage(PageLog));
        }

        QueueSubNavIndicatorUpdate(animate: false);
    }

    private void AddSubNavItem(string label, Func<FrameworkElement, bool> isActive, FrameworkElement currentPage, Action onSelect, bool withUpdatesBadge = false)
    {
        var rb = new RadioButton
        {
            Style = (Style)FindResource("SubNavBtn"),
            IsChecked = isActive(currentPage),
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
                TextWrapping = TextWrapping.Wrap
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
                TextWrapping = TextWrapping.Wrap
            };
        }

        rb.Click += (_, _) => onSelect();
        _subNavButtons.Add((isActive, rb));
        HubSubNavList.Children.Add(rb);
    }
}
