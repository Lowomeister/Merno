// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Merno.Core;
using Merno.UI;

namespace Merno;

// Интерактивный предпросмотр «До ↔ После» и раскладка 2-колоночной рабочей зоны для «Настроек Windows» (PageTweaks).
public partial class MainWindow
{
    private bool? _tweakWorkbenchStacked;
    private string? _previewTweakId;
    private string? _hoverCandidateId;
    private bool _previewAfter = true;
    private bool _previewModeGuard;
    private DispatcherTimer? _previewHoverTimer;
    private Action<bool, bool>? _currentSceneApplyState;
    private TextBlock? _stageFooterCaption;
    private Border? _stageFooterBadge;
    private TextBlock? _stageFooterBadgeText;
    private TweakPreviewSpec? _currentPreviewSpec;
    private readonly Dictionary<string, Border> _tweakRowBars = new(StringComparer.Ordinal);
    private readonly Dictionary<(Color Color, byte Alpha), SolidColorBrush> _previewTintCache = new();

    private static readonly IEasingFunction PreviewEase = new CubicEase { EasingMode = EasingMode.EaseOut };

    private void InitTweaksPreview()
    {
        PageTweaks.SideHidden = true;
        TweakWorkbenchGrid.SizeChanged += (_, e) => ApplyTweaksWorkbenchLayout(e.NewSize.Width);
        PageTweaks.ModeChanged += _ => ApplyTweaksWorkbenchLayout(TweakWorkbenchGrid.ActualWidth);
        PageTweaks.IsVisibleChanged += (_, _) =>
        {
            if (!PageTweaks.IsVisible)
            {
                CancelTweakHoverTimer();
            }
            else
            {
                ApplyTweaksWorkbenchLayout(TweakWorkbenchGrid.ActualWidth);
            }
        };
        Closed += (_, _) =>
        {
            CancelTweakHoverTimer();
        };

        TweakPreviewBtnBefore.Checked += (_, _) =>
        {
            if (_previewModeGuard) return;
            SetTweakPreviewPhase(after: false, animate: true);
        };
        TweakPreviewBtnAfter.Checked += (_, _) =>
        {
            if (_previewModeGuard) return;
            SetTweakPreviewPhase(after: true, animate: true);
        };
    }

    /// <summary>Переключает рабочую зону страницы «Настройки Windows» между 2 колонками и стеком при ширине меньше 860 px.</summary>
    private void ApplyTweaksWorkbenchLayout(double width)
    {
        if (width <= 0) return;
        bool stacked = width < 860;
        if (_tweakWorkbenchStacked != stacked)
        {
            _tweakWorkbenchStacked = stacked;
            if (stacked)
            {
                TweakSplitColLeft.Width = new GridLength(1, GridUnitType.Star);
                TweakSplitColGap.Width = new GridLength(0);
                TweakSplitter.Visibility = Visibility.Collapsed;
                TweakSplitColRight.Width = new GridLength(0);
                TweakSplitColRight.MinWidth = 0;
                TweakSplitRowTop.Height = GridLength.Auto;
                TweakSplitRowGap.Height = new GridLength(16);
                TweakSplitRowBottom.Height = GridLength.Auto;
                Grid.SetRow(TweakInspectorCard, 2);
                Grid.SetColumn(TweakInspectorCard, 0);
                TweakScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                TweakInspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                TweakSplitColLeft.Width = new GridLength(1.1, GridUnitType.Star);
                TweakSplitColGap.Width = new GridLength(18);
                TweakSplitter.Visibility = Visibility.Visible;
                TweakSplitColRight.Width = new GridLength(0.9, GridUnitType.Star);
                TweakSplitColRight.MinWidth = 400;
                TweakSplitRowTop.Height = new GridLength(1, GridUnitType.Star);
                TweakSplitRowGap.Height = new GridLength(0);
                TweakSplitRowBottom.Height = new GridLength(0);
                Grid.SetRow(TweakInspectorCard, 0);
                Grid.SetColumn(TweakInspectorCard, 2);
                TweakScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                TweakInspectorScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }

        TweakWorkbenchScroll.VerticalScrollBarVisibility = stacked && PageTweaks.Mode != ShellMode.Narrow
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
    }

    private void OnTweakRowMouseEnter(string tweakId)
    {
        if (string.Equals(_previewTweakId, tweakId, StringComparison.Ordinal))
        {
            CancelTweakHoverTimer();
            return;
        }
        _hoverCandidateId = tweakId;
        if (_previewHoverTimer == null)
        {
            _previewHoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
            _previewHoverTimer.Tick += (_, _) =>
            {
                _previewHoverTimer.Stop();
                var target = _hoverCandidateId;
                _hoverCandidateId = null;
                if (target != null && PageTweaks.IsVisible)
                    ShowTweakPreview(target, preferAfter: null, animate: true);
            };
        }
        _previewHoverTimer.Stop();
        _previewHoverTimer.Start();
    }

    private void OnTweakRowMouseLeave(string tweakId)
    {
        if (string.Equals(_hoverCandidateId, tweakId, StringComparison.Ordinal))
            CancelTweakHoverTimer();
    }

    private void CancelTweakHoverTimer()
    {
        _hoverCandidateId = null;
        _previewHoverTimer?.Stop();
    }

    private void OnTweakRowToggled(string tweakId, bool targetAfter)
    {
        CancelTweakHoverTimer();
        ShowTweakPreview(tweakId, preferAfter: targetAfter, animate: true);
    }

    private void PinTweakPreview(string tweakId, bool showAfter)
    {
        CancelTweakHoverTimer();
        ShowTweakPreview(tweakId, preferAfter: showAfter, animate: true);
    }

    private void SyncTweakPreviewAfterBuild()
    {
        if (_previewTweakId != null && _tweakRows.TryGetValue(_previewTweakId, out var cur) && cur.Visibility == Visibility.Visible)
        {
            ShowTweakPreview(_previewTweakId, preferAfter: _previewAfter, animate: false);
            return;
        }

        var firstVisible = FindFirstVisibleTweakId();
        if (firstVisible != null)
            ShowTweakPreview(firstVisible, preferAfter: null, animate: false);
        else
            RenderEmptyTweakPreview();
    }

    private void SyncTweakPreviewAfterFilter()
    {
        if (_previewTweakId != null && _tweakRows.TryGetValue(_previewTweakId, out var cur) && cur.Visibility == Visibility.Visible)
        {
            RefreshTweakPreviewMeta();
            return;
        }

        var firstVisible = FindFirstVisibleTweakId();
        if (firstVisible != null)
            ShowTweakPreview(firstVisible, preferAfter: null, animate: false);
        else
            RenderEmptyTweakPreview();
    }

    private string? FindFirstVisibleTweakId()
    {
        foreach (var cat in Catalog.Categories)
        {
            foreach (var t in _tweaks)
            {
                if (t.Cat != cat) continue;
                if (_tweakRows.TryGetValue(t.Id, out var row) && row.Visibility == Visibility.Visible)
                    return t.Id;
            }
        }
        return null;
    }

    private void RenderEmptyTweakPreview()
    {
        HighlightPreviewRow(null);
        _previewTweakId = null;
        _currentPreviewSpec = null;
        _currentSceneApplyState = null;

        TweakPreviewTitle.Text = "Настройка не выбрана";
        TweakPreviewSceneGlyph.Text = "\uE721";
        TweakPreviewSceneTitle.Text = "Предпросмотр";
        TweakPreviewChips.Children.Clear();
        TweakPreviewDiff.Text = "По текущему фильтру настройки не найдены.";
        TweakPreviewDetails.Text = "Сбросьте поиск или выберите другой фильтр, чтобы увидеть интерактивный предпросмотр.";
        SetPreviewStatePill("Нет совпадений", "Sub", tinted: false);

        TweakPreviewCanvas.Children.Clear();
        TweakPreviewCanvas.Children.Add(new TextBlock
        {
            Text = "Наведите на любую настройку в списке слева",
            Foreground = B("Sub"),
            FontSize = 12,
            Opacity = 0.78,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
    }

    private void ShowTweakPreview(string tweakId, bool? preferAfter, bool animate)
    {
        var tweak = _tweaks.FirstOrDefault(x => x.Id == tweakId);
        if (tweak == null) return;

        bool sameTweak = string.Equals(_previewTweakId, tweakId, StringComparison.Ordinal);
        _previewTweakId = tweakId;
        HighlightPreviewRow(tweakId);

        var spec = TweakPreviewCatalog.Get(tweakId);
        _currentPreviewSpec = spec;

        bool after;
        if (preferAfter.HasValue)
        {
            after = preferAfter.Value;
        }
        else if (_tweakChecks.TryGetValue(tweakId, out var cb))
        {
            bool applied = TweakOn(tweakId);
            bool pendingOff = applied && _tweakSel.Contains(tweakId) && cb.IsChecked != true;
            after = !pendingOff;
        }
        else
        {
            after = true;
        }

        TweakPreviewSceneGlyph.Text = spec.SceneGlyph;
        TweakPreviewSceneTitle.Text = spec.SceneTitle;
        TweakPreviewTitle.Text = tweak.Name;
        TweakPreviewDiff.Text = spec.SummaryDiff;

        RefreshTweakPreviewMeta();

        if (!sameTweak || _currentSceneApplyState == null)
            MountTweakScene(spec);

        SetTweakPreviewPhase(after, animate: animate && sameTweak);
    }

    private void RefreshTweakPreviewMeta()
    {
        if (_previewTweakId == null) return;
        var tweak = _tweaks.FirstOrDefault(x => x.Id == _previewTweakId);
        if (tweak == null) return;

        bool ok = !_state.TryGetValue(tweak.Id, out var st) || st.ok;
        bool applied = st.applied;
        bool pending = _tweakSel.Contains(tweak.Id);

        if (!ok)
            SetPreviewStatePill("Не подходит", "Sub", tinted: false);
        else if (pending && !applied)
            SetPreviewStatePill("Будет включено", "Accent", tinted: true);
        else if (pending && applied)
            SetPreviewStatePill("Будет выключено", "Warn", tinted: true);
        else if (applied)
            SetPreviewStatePill("Включено", "Ok", tinted: true);
        else
            SetPreviewStatePill("Выключено", "Sub", tinted: false);

        TweakPreviewChips.Children.Clear();
        TweakPreviewChips.Children.Add(PreviewMetaChip(tweak.Cat, "Sub"));
        if (tweak.Risk == 1) TweakPreviewChips.Children.Add(PreviewMetaChip("Осторожно", "Warn"));
        else if (tweak.Risk == 2) TweakPreviewChips.Children.Add(PreviewMetaChip("Высокий риск", "Bad"));
        if (tweak.Reboot) TweakPreviewChips.Children.Add(PreviewMetaChip("Перезагрузка", "Accent"));
        if (!tweak.CanRevert) TweakPreviewChips.Children.Add(PreviewMetaChip("Без отката", "Warn"));

        var detailParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(tweak.Desc)) detailParts.Add(Typo.Nbsp(tweak.Desc)!);
        if (!string.IsNullOrWhiteSpace(tweak.Hint) && !string.Equals(tweak.Hint, tweak.Desc, StringComparison.Ordinal))
            detailParts.Add(Typo.Nbsp(tweak.Hint)!);
        if (tweak.Reboot) detailParts.Add("Потребуется перезагрузка Windows.");
        if (!tweak.CanRevert) detailParts.Add("Отменить кнопкой отката нельзя.");
        if (!ok) detailParts.Add("Не подходит этому компьютеру в текущей версии или редакции Windows.");

        TweakPreviewDetails.Text = string.Join(" ", detailParts);
        TweakPreviewDetails.Visibility = detailParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetPreviewStatePill(string text, string brushKey, bool tinted)
    {
        var fg = B(brushKey);
        TweakPreviewStateText.Text = text;
        TweakPreviewStateText.Foreground = fg;
        TweakPreviewStatePill.Background = tinted ? TintBrush(brushKey, 0x24) : B("Panel");
        TweakPreviewStatePill.BorderBrush = tinted ? TintBrush(brushKey, 0x88) : B("Line");
    }

    private Border PreviewMetaChip(string text, string brushKey)
    {
        bool neutral = brushKey == "Sub";
        return new Border
        {
            Background = neutral ? B("Panel") : TintBrush(brushKey, 0x24),
            BorderBrush = neutral ? B("Line") : TintBrush(brushKey, 0x66),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B(brushKey)
            }
        };
    }

    private void HighlightPreviewRow(string? activeId)
    {
        foreach (var (id, elem) in _tweakRows)
        {
            if (elem is not Border row) continue;
            bool isActive = activeId != null && string.Equals(id, activeId, StringComparison.Ordinal);
            if (isActive)
                row.Background = B("CardHover");
            else
                row.ClearValue(Border.BackgroundProperty);

            if (_tweakRowBars.TryGetValue(id, out var bar))
                bar.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetTweakPreviewPhase(bool after, bool animate)
    {
        _previewAfter = after;
        _previewModeGuard = true;
        try
        {
            TweakPreviewBtnBefore.IsChecked = !after;
            TweakPreviewBtnAfter.IsChecked = after;
        }
        finally
        {
            _previewModeGuard = false;
        }

        if (_currentPreviewSpec != null && _stageFooterCaption != null && _stageFooterBadge != null && _stageFooterBadgeText != null)
        {
            _stageFooterBadgeText.Text = after ? "ПОСЛЕ" : "ДО";
            _stageFooterBadgeText.Foreground = after ? B("Accent") : B("Sub");
            _stageFooterBadge.Background = after ? B("AccentSoft") : B("Panel");
            _stageFooterBadge.BorderBrush = after ? TintBrush("Accent", 0x80) : B("Line");
            _stageFooterCaption.Text = after ? _currentPreviewSpec.AfterLabel : _currentPreviewSpec.BeforeLabel;
        }

        _currentSceneApplyState?.Invoke(after, animate);
    }

    private void MountTweakScene(TweakPreviewSpec spec)
    {
        TweakPreviewCanvas.Children.Clear();

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var (sceneElement, applyState) = spec.SceneKind switch
        {
            TweakPreviewSceneKind.Taskbar => BuildTaskbarScene(spec.TweakId),
            TweakPreviewSceneKind.Explorer => BuildExplorerScene(spec.TweakId),
            TweakPreviewSceneKind.WindowVisual => BuildWindowVisualScene(spec.TweakId),
            TweakPreviewSceneKind.DesktopAndStart => BuildDesktopAndStartScene(spec.TweakId),
            TweakPreviewSceneKind.InputAndGaming => BuildInputAndGamingScene(spec.TweakId),
            TweakPreviewSceneKind.PowerAndDisk => BuildPowerAndDiskScene(spec.TweakId),
            TweakPreviewSceneKind.Services => BuildServicesScene(spec.TweakId),
            TweakPreviewSceneKind.PrivacyAndNetwork => BuildPrivacyAndNetworkScene(spec.TweakId),
            TweakPreviewSceneKind.Updates => BuildUpdatesScene(spec.TweakId),
            TweakPreviewSceneKind.Security => BuildSecurityScene(spec.TweakId),
            _ => BuildWindowVisualScene(spec.TweakId)
        };

        Grid.SetRow(sceneElement, 0);
        layout.Children.Add(sceneElement);

        // Компактная подпись текущего состояния («ДО» / «ПОСЛЕ») в нижней полоске сцены
        _stageFooterBadgeText = new TextBlock
        {
            Text = "ПОСЛЕ",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Accent")
        };
        _stageFooterBadge = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _stageFooterBadgeText
        };
        _stageFooterCaption = new TextBlock
        {
            FontSize = 11,
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var footerDp = new DockPanel();
        DockPanel.SetDock(_stageFooterBadge, Dock.Left);
        footerDp.Children.Add(_stageFooterBadge);
        footerDp.Children.Add(_stageFooterCaption);

        var footerBar = new Border
        {
            Background = TintBrush("Side", 0xDC),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 5, 10, 5),
            Child = footerDp
        };
        Grid.SetRow(footerBar, 1);
        layout.Children.Add(footerBar);

        TweakPreviewCanvas.Children.Add(layout);
        _currentSceneApplyState = applyState;
    }

    // ==================== ВСПОМОГАТЕЛЬНЫЕ ЭЛЕМЕНТЫ СЦЕН ====================

    private SolidColorBrush TintBrush(string key, byte alpha)
    {
        var color = B(key) is SolidColorBrush sb ? sb.Color : Colors.Gray;
        if (_previewTintCache.TryGetValue((color, alpha), out var cached)) return cached;
        var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        brush.Freeze();
        _previewTintCache[(color, alpha)] = brush;
        return brush;
    }

    private TextBlock SceneGlyph(string glyph, double size, Brush fg, double opacity = 1.0) =>
        new()
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = size,
            Foreground = fg,
            Opacity = opacity,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

    private Border ScenePill(string text, string brushKey, double fontSize = 10.5, bool solidBorder = false) =>
        new()
        {
            Background = TintBrush(brushKey, 0x26),
            BorderBrush = TintBrush(brushKey, solidBorder ? (byte)0xB0 : (byte)0x66),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = B(brushKey)
            }
        };

    private Border MiniWindow(string title, string glyph, UIElement body, Brush? bg = null, Brush? headerBg = null, Brush? borderBrush = null, Brush? titleFg = null, CornerRadius? corner = null)
    {
        var chrome = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.55 };
        var fg = titleFg ?? B("Sub");
        chrome.Children.Add(new TextBlock { Text = "\uE921", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 7.5, Foreground = fg, Margin = new Thickness(0, 0, 6, 0) });
        chrome.Children.Add(new TextBlock { Text = "\uE922", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 7.5, Foreground = fg, Margin = new Thickness(0, 0, 6, 0) });
        chrome.Children.Add(new TextBlock { Text = "\uE8BB", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 7.5, Foreground = fg });

        var headerDp = new DockPanel();
        DockPanel.SetDock(chrome, Dock.Right);
        headerDp.Children.Add(chrome);

        var leftHead = new Grid { VerticalAlignment = VerticalAlignment.Center };
        leftHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leftHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var headGlyph = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 10.5,
            Foreground = titleFg ?? B("Accent"),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(headGlyph, 0);
        leftHead.Children.Add(headGlyph);
        var headTitle = new TextBlock
        {
            Text = title,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(headTitle, 1);
        leftHead.Children.Add(headTitle);
        headerDp.Children.Add(leftHead);

        var header = new Border
        {
            Background = headerBg ?? B("Surface2"),
            BorderBrush = borderBrush ?? B("Line"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 4.5, 8, 4.5),
            Child = headerDp
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(header, 0);
        Grid.SetRow(body, 1);
        root.Children.Add(header);
        root.Children.Add(body);

        return new Border
        {
            Background = bg ?? B("Panel"),
            BorderBrush = borderBrush ?? B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = corner ?? new CornerRadius(7),
            ClipToBounds = true,
            SnapsToDevicePixels = true,
            Child = root
        };
    }

    private static void AnimDouble(IAnimatable target, DependencyProperty property, double to, bool animate, int ms = 260)
    {
        if (!animate)
        {
            target.BeginAnimation(property, null);
            ((DependencyObject)target).SetValue(property, to);
            return;
        }
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = PreviewEase
        };
        target.BeginAnimation(property, anim, HandoffBehavior.SnapshotAndReplace);
    }

    private Border TaskbarIconTile(string glyph, Brush fg, bool active = false, string? badge = null)
    {
        var g = new Grid { Width = 20, Height = 20 };
        g.Children.Add(SceneGlyph(glyph, 11.5, fg));
        if (active)
        {
            g.Children.Add(new Border
            {
                Width = 9,
                Height = 2.5,
                CornerRadius = new CornerRadius(1.5),
                Background = B("Accent"),
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        if (badge != null)
        {
            g.Children.Add(new TextBlock
            {
                Text = badge,
                FontSize = 7,
                Foreground = B("Accent"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top
            });
        }
        return new Border
        {
            Background = active ? B("Surface2") : Brushes.Transparent,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(1.5),
            Margin = new Thickness(1.5, 0, 1.5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = g
        };
    }

    // ==================== 1. TASKBAR ====================

    private (FrameworkElement, Action<bool, bool>) BuildTaskbarScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Верхняя область рабочего стола (вспомогательные всплывающие элементы)
        var desktopArea = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        Grid.SetRow(desktopArea, 0);
        root.Children.Add(desktopArea);

        // Декоративное окно на рабочем столе
        var bgWin = new Border
        {
            Background = TintBrush("Panel", 0x99),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Width = 176,
            Height = 76,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 4, 0, 0),
            Padding = new Thickness(8, 6, 8, 6),
            Child = new StackPanel
            {
                Children =
                {
                    new Border { Height = 6, Width = 72, CornerRadius = new CornerRadius(3), Background = B("Line"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 7) },
                    new Border { Height = 5, Width = 142, CornerRadius = new CornerRadius(2.5), Background = TintBrush("Sub", 0x35), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 5) },
                    new Border { Height = 5, Width = 114, CornerRadius = new CornerRadius(2.5), Background = TintBrush("Sub", 0x26), HorizontalAlignment = HorizontalAlignment.Left }
                }
            }
        };
        desktopArea.Children.Add(bgWin);

        // Элементы панели задач
        var widgetsPill = new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 2, 5, 2),
            Width = 48,
            Height = 22,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    SceneGlyph("\uE706", 9.5, B("Warn")),
                    new TextBlock { Text = " 12°", FontSize = 9.5, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) }
                }
            }
        };

        var startBtn = TaskbarIconTile("\uE80F", B("Accent"), active: false);
        startBtn.Background = B("AccentSoft");
        startBtn.BorderBrush = TintBrush("Accent", 0x66);
        startBtn.BorderThickness = new Thickness(1);

        var searchPill = new Border
        {
            Background = B("Bg"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Width = 58,
            Height = 22,
            Margin = new Thickness(2, 0, 2, 0),
            Padding = new Thickness(6, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    SceneGlyph("\uE721", 9, B("Sub")),
                    new TextBlock { Text = " Поиск", FontSize = 9, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) }
                }
            }
        };

        var taskViewBtn = TaskbarIconTile("\uE7C4", B("Sub"));
        taskViewBtn.Width = 24;
        taskViewBtn.ClipToBounds = true;

        var explorerBtn = TaskbarIconTile("\uE8B7", B("Warn"));
        var activeAppBtn = TaskbarIconTile("\uE756", B("Text"), active: true);

        var copilotBtn = TaskbarIconTile("\uE945", B("Accent"));
        copilotBtn.Width = 24;
        copilotBtn.BorderBrush = TintBrush("Accent", 0x77);
        copilotBtn.BorderThickness = new Thickness(1);
        copilotBtn.ClipToBounds = true;

        var centerTransform = new TranslateTransform(0, 0);
        var centerGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = centerTransform
        };
        centerGroup.Children.Add(startBtn);
        centerGroup.Children.Add(searchPill);
        centerGroup.Children.Add(taskViewBtn);
        centerGroup.Children.Add(explorerBtn);
        centerGroup.Children.Add(activeAppBtn);
        if (id == "copilot") centerGroup.Children.Add(copilotBtn);

        var tray = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        tray.Children.Add(SceneGlyph("\uE701", 9.5, B("Sub"), 0.8));
        tray.Children.Add(new TextBlock
        {
            Text = "14:20",
            FontFamily = MonoFont,
            FontSize = 10,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 0, 0)
        });

        var taskbarGrid = new Grid();
        taskbarGrid.Children.Add(widgetsPill);
        taskbarGrid.Children.Add(centerGroup);
        taskbarGrid.Children.Add(tray);

        var taskbar = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Height = 36,
            Padding = new Thickness(8, 0, 10, 0),
            Child = taskbarGrid
        };
        Grid.SetRow(taskbar, 1);
        root.Children.Add(taskbar);

        // Специфичные всплывающие оверлеи по ID
        Border? extraCard = null;
        TranslateTransform? extraTransform = null;
        Border? endTaskRow = null;
        Border? shortcutBadge = null;

        if (id == "widgets")
        {
            extraTransform = new TranslateTransform(0, 0);
            extraCard = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 148,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(8, 6, 8, 6),
                RenderTransform = extraTransform,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Виджеты · Погода и новости", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") },
                        new TextBlock { Text = "Облачно +12° · Лента дня", FontSize = 9.5, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0) }
                    }
                }
            };
            desktopArea.Children.Add(extraCard);
        }
        else if (id == "copilot")
        {
            extraTransform = new TranslateTransform(0, 0);
            extraCard = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Accent", 0x88),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 128,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Padding = new Thickness(8, 7, 8, 7),
                RenderTransform = extraTransform,
                Child = new StackPanel
                {
                    Children =
                    {
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Children =
                            {
                                SceneGlyph("\uE945", 11, B("Accent")),
                                new TextBlock { Text = " Copilot / Recall", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center }
                            }
                        },
                        new TextBlock { Text = "Панель ИИ и снимки экрана", FontSize = 9.5, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) }
                    }
                }
            };
            desktopArea.Children.Add(extraCard);
        }
        else if (id == "end_task")
        {
            endTaskRow = new Border
            {
                Background = TintBrush("Bad", 0x26),
                BorderBrush = TintBrush("Bad", 0x80),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(0, 3, 0, 0),
                Height = 22,
                ClipToBounds = true,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        SceneGlyph("\uE711", 9, B("Bad")),
                        new TextBlock { Text = " Завершить задачу", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Bad"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) }
                    }
                }
            };

            var popup = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 152,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(64, 0, 0, 0),
                Padding = new Thickness(6, 5, 6, 5),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Закрепить на панели", FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(4, 1, 4, 3) },
                        new TextBlock { Text = "Закрыть окно", FontSize = 10, Foreground = B("Text"), Margin = new Thickness(4, 1, 4, 1) },
                        endTaskRow
                    }
                }
            };
            desktopArea.Children.Add(popup);
        }
        else if (id == "conv_hide_taskview")
        {
            shortcutBadge = ScenePill("Win + Tab работает", "Ok", fontSize: 10);
            shortcutBadge.HorizontalAlignment = HorizontalAlignment.Right;
            shortcutBadge.VerticalAlignment = VerticalAlignment.Bottom;
            desktopArea.Children.Add(shortcutBadge);
        }
        else if (id == "conv_start_left")
        {
            shortcutBadge = ScenePill("Пуск слева", "Accent", fontSize: 10);
            shortcutBadge.HorizontalAlignment = HorizontalAlignment.Right;
            shortcutBadge.VerticalAlignment = VerticalAlignment.Top;
            shortcutBadge.Margin = new Thickness(0, 6, 4, 0);
            desktopArea.Children.Add(shortcutBadge);
        }

        void Apply(bool after, bool animate)
        {
            switch (id)
            {
                case "conv_start_left":
                    AnimDouble(widgetsPill, UIElement.OpacityProperty, after ? 0 : 0.9, animate);
                    AnimDouble(centerTransform, TranslateTransform.XProperty, after ? -68 : 0, animate, 320);
                    if (shortcutBadge != null)
                        AnimDouble(shortcutBadge, UIElement.OpacityProperty, after ? 1 : 0, animate);
                    break;
                case "conv_hide_search":
                    AnimDouble(searchPill, FrameworkElement.WidthProperty, after ? 0 : 58, animate, 280);
                    AnimDouble(searchPill, UIElement.OpacityProperty, after ? 0 : 1, animate, 220);
                    break;
                case "conv_hide_taskview":
                    AnimDouble(taskViewBtn, FrameworkElement.WidthProperty, after ? 0 : 24, animate, 260);
                    AnimDouble(taskViewBtn, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                    if (shortcutBadge != null)
                        AnimDouble(shortcutBadge, UIElement.OpacityProperty, after ? 1 : 0.2, animate);
                    break;
                case "widgets":
                    AnimDouble(widgetsPill, FrameworkElement.WidthProperty, after ? 0 : 48, animate, 260);
                    AnimDouble(widgetsPill, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                    if (extraCard != null && extraTransform != null)
                    {
                        AnimDouble(extraCard, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                        AnimDouble(extraTransform, TranslateTransform.YProperty, after ? 18 : 0, animate, 260);
                    }
                    break;
                case "copilot":
                    AnimDouble(copilotBtn, FrameworkElement.WidthProperty, after ? 0 : 24, animate, 260);
                    AnimDouble(copilotBtn, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                    if (extraCard != null && extraTransform != null)
                    {
                        AnimDouble(extraCard, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                        AnimDouble(extraTransform, TranslateTransform.XProperty, after ? 36 : 0, animate, 260);
                    }
                    break;
                case "end_task":
                    if (endTaskRow != null)
                    {
                        AnimDouble(endTaskRow, FrameworkElement.HeightProperty, after ? 22 : 0, animate, 260);
                        AnimDouble(endTaskRow, UIElement.OpacityProperty, after ? 1 : 0, animate, 220);
                    }
                    break;
            }
        }

        return (root, Apply);
    }

    // ==================== 2. EXPLORER ====================

    private (FrameworkElement, Action<bool, bool>) BuildExplorerScene(string id)
    {
        var contentHost = new Grid { Margin = new Thickness(8, 6, 8, 6) };
        string winTitle = id switch
        {
            "this_pc" => "Проводник",
            "no_recent" => "Проводник · Недавние",
            "hidden_files" => "Проводник · Пользователь",
            _ => "Проводник · Документы"
        };
        var window = MiniWindow(winTitle, "\uE8B7", contentHost);
        window.Margin = new Thickness(12, 10, 12, 8);

        if (id == "this_pc")
        {
            var homeLayer = new StackPanel();
            homeLayer.Children.Add(new TextBlock { Text = "Главная · Недавние файлы", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(0, 0, 0, 5) });
            foreach (var name in new[] { "Отчёт_квартал.docx", "Скриншот_14.png", "Архив_проекта.zip" })
            {
                var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
                r.Children.Add(SceneGlyph("\uE8A5", 10.5, B("Sub")));
                r.Children.Add(new TextBlock { Text = name, FontSize = 11, Foreground = B("Text"), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                homeLayer.Children.Add(r);
            }

            var drivesLayer = new StackPanel { Opacity = 0 };
            drivesLayer.Children.Add(new TextBlock { Text = "Этот компьютер · Устройства и диски", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), Margin = new Thickness(0, 0, 0, 6) });
            var driveGrid = new UniformGrid { Columns = 2 };
            driveGrid.Children.Add(MiniDriveCard("Локальный диск (C:)", "142 ГБ свободно", 0.58, "Accent"));
            driveGrid.Children.Add(MiniDriveCard("Данные (D:)", "410 ГБ свободно", 0.34, "Ok"));
            drivesLayer.Children.Add(driveGrid);

            contentHost.Children.Add(homeLayer);
            contentHost.Children.Add(drivesLayer);

            return (window, (after, animate) =>
            {
                AnimDouble(homeLayer, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(drivesLayer, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        if (id == "no_recent")
        {
            var recentList = new StackPanel();
            recentList.Children.Add(new TextBlock { Text = "Недавние файлы", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(0, 0, 0, 5) });
            foreach (var item in new[] { ("Договор.pdf", "Сегодня"), ("Смета.xlsx", "Вчера"), ("Фото_отпуск.jpg", "2 дн. назад") })
            {
                var dp = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5) };
                var when = new TextBlock { Text = item.Item2, FontSize = 10, Foreground = B("Sub"), Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(when, Dock.Right);
                dp.Children.Add(when);
                var left = new StackPanel { Orientation = Orientation.Horizontal };
                left.Children.Add(SceneGlyph("\uE8A5", 10.5, B("Accent")));
                left.Children.Add(new TextBlock { Text = item.Item1, FontSize = 11, Foreground = B("Text"), Margin = new Thickness(7, 0, 0, 0) });
                dp.Children.Add(left);
                recentList.Children.Add(dp);
            }

            var emptyState = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0 };
            emptyState.Children.Add(SceneGlyph("\uE73E", 16, B("Ok")));
            emptyState.Children.Add(new TextBlock
            {
                Text = "Список недавних файлов очищен и не ведётся",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                Margin = new Thickness(0, 5, 0, 0)
            });

            contentHost.Children.Add(recentList);
            contentHost.Children.Add(emptyState);

            return (window, (after, animate) =>
            {
                AnimDouble(recentList, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(emptyState, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        // Общая таблица файлов для file_ext, checkboxes, hidden_files
        var fileStack = new StackPanel();
        var animatedTargets = new List<(UIElement El, double HiddenW, double ShownW, double ShownOp)>();

        if (id == "file_ext")
        {
            var files = new[]
            {
                ("Договор", ".pdf", "Accent", "\uE8A5"),
                ("Фото_2026", ".png", "Ok", "\uEB9F"),
                ("Счёт_оплата", ".exe", "Warn", "\uE756")
            };
            foreach (var (stem, ext, tone, glyph) in files)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4.5, 2, 4.5) };
                row.Children.Add(SceneGlyph(glyph, 11.5, B(tone)));
                row.Children.Add(new TextBlock { Text = stem, FontSize = 11.5, Foreground = B("Text"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                var extBadge = new Border
                {
                    Background = TintBrush(tone, 0x26),
                    BorderBrush = TintBrush(tone, 0x80),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 0.5, 4, 0.5),
                    Margin = new Thickness(2, 0, 0, 0),
                    Child = new TextBlock { Text = ext, FontFamily = MonoFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B(tone) }
                };
                row.Children.Add(extBadge);
                fileStack.Children.Add(row);
                animatedTargets.Add((extBadge, 0, 42, 1));
            }
            contentHost.Children.Add(fileStack);

            return (window, (after, animate) =>
            {
                foreach (var (el, _, _, shownOp) in animatedTargets)
                    AnimDouble(el, UIElement.OpacityProperty, after ? shownOp : 0, animate, 240);
            });
        }

        if (id == "checkboxes")
        {
            var items = new[] { ("Документы", "\uE8B7", true), ("Отчёт.pdf", "\uE8A5", true), ("Фото.png", "\uEB9F", false) };
            foreach (var (name, glyph, isChecked) in items)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4.5, 2, 4.5) };
                var box = new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(3),
                    Background = isChecked ? B("Accent") : Brushes.Transparent,
                    BorderBrush = isChecked ? B("Accent") : B("Sub"),
                    BorderThickness = new Thickness(1.5),
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = isChecked ? SceneGlyph("\uE73E", 8.5, B("OnAccent")) : null
                };
                var boxHost = new Border { Width = 22, ClipToBounds = true, Child = box };
                row.Children.Add(boxHost);
                row.Children.Add(SceneGlyph(glyph, 11.5, isChecked ? B("Accent") : B("Sub")));
                row.Children.Add(new TextBlock { Text = name, FontSize = 11.5, Foreground = B("Text"), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                fileStack.Children.Add(row);
                animatedTargets.Add((boxHost, 0, 22, 1));
            }
            contentHost.Children.Add(fileStack);

            return (window, (after, animate) =>
            {
                foreach (var (el, hiddenW, shownW, shownOp) in animatedTargets)
                {
                    AnimDouble((FrameworkElement)el, FrameworkElement.WidthProperty, after ? shownW : hiddenW, animate, 260);
                    AnimDouble(el, UIElement.OpacityProperty, after ? shownOp : 0, animate, 200);
                }
            });
        }

        // hidden_files
        var normalRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 4, 2, 4) };
        normalRow.Children.Add(SceneGlyph("\uE8B7", 11.5, B("Warn")));
        normalRow.Children.Add(new TextBlock { Text = "Документы", FontSize = 11.5, Foreground = B("Text"), Margin = new Thickness(8, 0, 0, 0) });
        fileStack.Children.Add(normalRow);

        var hiddenRows = new List<Border>();
        foreach (var (name, glyph, tag) in new[] { ("AppData", "\uE8B7", "скрытая папка"), (".env", "\uE8A5", "скрытый файл") })
        {
            var dp = new DockPanel();
            var pill = ScenePill(tag, "Sub", fontSize: 9.5);
            DockPanel.SetDock(pill, Dock.Right);
            dp.Children.Add(pill);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(SceneGlyph(glyph, 11.5, B("Accent"), 0.72));
            left.Children.Add(new TextBlock { Text = name, FontFamily = MonoFont, FontSize = 11, Foreground = B("Text"), Opacity = 0.78, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            dp.Children.Add(left);

            var r = new Border
            {
                Height = 26,
                ClipToBounds = true,
                Padding = new Thickness(2, 3, 2, 3),
                Child = dp
            };
            hiddenRows.Add(r);
            fileStack.Children.Add(r);
        }
        contentHost.Children.Add(fileStack);

        return (window, (after, animate) =>
        {
            foreach (var r in hiddenRows)
            {
                AnimDouble(r, FrameworkElement.HeightProperty, after ? 26 : 0, animate, 260);
                AnimDouble(r, UIElement.OpacityProperty, after ? 0.82 : 0, animate, 220);
            }
        });
    }

    private Border MiniDriveCard(string name, string free, double ratio, string brushKey)
    {
        var barGrid = new Grid { Height = 5, Margin = new Thickness(0, 5, 0, 0) };
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - ratio, GridUnitType.Star) });
        barGrid.Children.Add(new Border { Background = B("Bg"), CornerRadius = new CornerRadius(2.5) });
        Grid.SetColumnSpan(barGrid.Children[0], 2);
        var fill = new Border { Background = B(brushKey), CornerRadius = new CornerRadius(2.5) };
        Grid.SetColumn(fill, 0);
        barGrid.Children.Add(fill);

        var headLine = new Grid();
        headLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var driveGlyph = SceneGlyph("\uEDA2", 11, B(brushKey));
        Grid.SetColumn(driveGlyph, 0);
        headLine.Children.Add(driveGlyph);
        var driveName = new TextBlock { Text = name, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), Margin = new Thickness(5, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(driveName, 1);
        headLine.Children.Add(driveName);

        return new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 6, 0),
            Child = new StackPanel
            {
                Children =
                {
                    headLine,
                    barGrid,
                    new TextBlock { Text = free, FontSize = 9.5, Foreground = B("Sub"), Margin = new Thickness(0, 4, 0, 0) }
                }
            }
        };
    }

    // ==================== 3. WINDOW VISUAL ====================

    private (FrameworkElement, Action<bool, bool>) BuildWindowVisualScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "conv_dark_theme")
        {
            // Светлый макет (используем только ресурсы темы: Text как светлая бумага, Side как тёмный текст)
            var lightBody = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            lightBody.Children.Add(new TextBlock { Text = "Параметры Windows", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Side") });
            lightBody.Children.Add(new Border { Height = 6, Width = 140, CornerRadius = new CornerRadius(3), Background = TintBrush("Side", 0x35), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 5) });
            lightBody.Children.Add(new Border { Height = 18, CornerRadius = new CornerRadius(4), Background = TintBrush("Side", 0x16), BorderBrush = TintBrush("Side", 0x35), BorderThickness = new Thickness(1), Child = new TextBlock { Text = "  Светлая тема", FontSize = 10, Foreground = B("Side"), VerticalAlignment = VerticalAlignment.Center } });
            var lightWin = MiniWindow("Проводник", "\uE790", lightBody, bg: B("Text"), headerBg: B("Sub"), borderBrush: B("Line"), titleFg: B("Side"));

            var darkBody = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };
            darkBody.Children.Add(new TextBlock { Text = "Параметры Windows", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
            darkBody.Children.Add(new Border { Height = 6, Width = 140, CornerRadius = new CornerRadius(3), Background = B("Line"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 7, 0, 5) });
            darkBody.Children.Add(new Border { Height = 18, CornerRadius = new CornerRadius(4), Background = B("AccentSoft"), BorderBrush = TintBrush("Accent", 0x77), BorderThickness = new Thickness(1), Child = new TextBlock { Text = "  Тёмная тема активна", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), VerticalAlignment = VerticalAlignment.Center } });
            var darkWin = MiniWindow("Проводник", "\uE790", darkBody);

            root.Children.Add(lightWin);
            root.Children.Add(darkWin);

            return (root, (after, animate) =>
            {
                AnimDouble(darkWin, UIElement.OpacityProperty, after ? 1 : 0, animate, 300);
                AnimDouble(lightWin, UIElement.OpacityProperty, after ? 0 : 1, animate, 300);
            });
        }

        if (id == "transparency")
        {
            // Фоновые цветные геометрические пятна, видимые сквозь полупрозрачную панель
            var bgArt = new Grid { ClipToBounds = true };
            bgArt.Children.Add(new Ellipse { Width = 110, Height = 110, Fill = TintBrush("Accent", 0x55), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(18, -12, 0, 0) });
            bgArt.Children.Add(new Ellipse { Width = 96, Height = 96, Fill = TintBrush("Warn", 0x44), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 24, -14) });
            root.Children.Add(bgArt);

            var glassBadge = ScenePill("Полупрозрачность", "Accent", fontSize: 10);
            var solidBadge = ScenePill("Сплошной фон", "Ok", fontSize: 10);
            solidBadge.Opacity = 0;

            var badgeHost = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            badgeHost.Children.Add(glassBadge);
            badgeHost.Children.Add(solidBadge);

            var panelContent = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
            var head = new DockPanel();
            DockPanel.SetDock(badgeHost, Dock.Right);
            head.Children.Add(badgeHost);
            head.Children.Add(new TextBlock { Text = "Меню и панели Windows", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
            panelContent.Children.Add(head);
            panelContent.Children.Add(new TextBlock { Text = "Эффекты Mica / Акрил на фоне окна", FontSize = 10.5, Foreground = B("Sub"), Margin = new Thickness(0, 6, 0, 0) });
            panelContent.Children.Add(new Border { Height = 6, Width = 150, CornerRadius = new CornerRadius(3), Background = B("Line"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) });

            var panelBgSolid = new Border
            {
                Background = B("Panel"),
                CornerRadius = new CornerRadius(8),
                Opacity = 0
            };
            var panelBgGlass = new Border
            {
                Background = TintBrush("Panel", 0x8A),
                CornerRadius = new CornerRadius(8)
            };

            var overlayGrid = new Grid();
            overlayGrid.Children.Add(panelBgGlass);
            overlayGrid.Children.Add(panelBgSolid);
            overlayGrid.Children.Add(panelContent);

            var card = new Border
            {
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(14, 12, 14, 12),
                Child = overlayGrid
            };
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(panelBgSolid, UIElement.OpacityProperty, after ? 1 : 0, animate, 280);
                AnimDouble(glassBadge, UIElement.OpacityProperty, after ? 0 : 1, animate, 220);
                AnimDouble(solidBadge, UIElement.OpacityProperty, after ? 1 : 0, animate, 220);
            });
        }

        if (id == "visual_fx")
        {
            var ghost1 = new Border
            {
                Background = TintBrush("Accent", 0x16),
                BorderBrush = TintBrush("Accent", 0x45),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 176,
                Height = 76,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(-34, 18, 0, 0)
            };
            var ghost2 = new Border
            {
                Background = TintBrush("Accent", 0x22),
                BorderBrush = TintBrush("Accent", 0x60),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Width = 176,
                Height = 76,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(-16, 9, 0, 0)
            };

            var mainBody = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
            var modeText = new TextBlock { Text = "Без анимаций", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent") };
            mainBody.Children.Add(modeText);
            mainBody.Children.Add(new TextBlock { Text = "Анимация сворачивания отключена", FontSize = 9.5, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0) });

            var mainWin = MiniWindow("Окно приложения", "\uE737", mainBody);
            mainWin.Width = 192;
            mainWin.Height = 78;
            mainWin.HorizontalAlignment = HorizontalAlignment.Center;
            mainWin.VerticalAlignment = VerticalAlignment.Center;
            var winTransform = new TranslateTransform(0, 0);
            mainWin.RenderTransform = winTransform;

            root.Children.Add(ghost1);
            root.Children.Add(ghost2);
            root.Children.Add(mainWin);

            return (root, (after, animate) =>
            {
                modeText.Text = after ? "Без анимаций" : "Плавная анимация окна";
                modeText.Foreground = after ? B("Ok") : B("Sub");
                AnimDouble(ghost1, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(ghost2, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(winTransform, TranslateTransform.XProperty, after ? 0 : 14, animate, 220);
                AnimDouble(winTransform, TranslateTransform.YProperty, after ? 0 : -6, animate, 220);
            });
        }

        if (id == "classic_menu")
        {
            var win11Menu = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Width = 228,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 6, 8, 6),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Открыть", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 3) },
                        new TextBlock { Text = "Свойства", FontSize = 11, Foreground = B("Sub"), Margin = new Thickness(0, 1, 0, 4) },
                        new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 2, 0, 4) },
                        new Border
                        {
                            Background = TintBrush("Warn", 0x20),
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(6, 3, 6, 3),
                            Child = new TextBlock { Text = "Показать дополнительные параметры", FontSize = 10, Foreground = B("Warn") }
                        }
                    }
                }
            };

            var classicMenu = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Accent", 0x80),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Width = 228,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 5, 8, 5),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Открыть", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 2) },
                        new TextBlock { Text = "7-Zip  ▸   /   Отправить  ▸", FontSize = 10.5, Foreground = B("Accent"), Margin = new Thickness(0, 1, 0, 2) },
                        new TextBlock { Text = "Вырезать  ·  Копировать  ·  Удалить", FontSize = 10.5, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 2) },
                        new TextBlock { Text = "Свойства", FontSize = 10.5, Foreground = B("Sub"), Margin = new Thickness(0, 1, 0, 1) }
                    }
                }
            };

            root.Children.Add(win11Menu);
            root.Children.Add(classicMenu);

            return (root, (after, animate) =>
            {
                AnimDouble(win11Menu, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(classicMenu, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        // menu_delay
        var delayGrid = new Grid();
        delayGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        delayGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cascade = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var parentMenu = new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Width = 104,
            Child = new StackPanel
            {
                Children =
                {
                    new Border
                    {
                        Background = B("AccentSoft"),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 2.5, 5, 2.5),
                        Child = new TextBlock { Text = "Вид          ▸", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent") }
                    },
                    new TextBlock { Text = "Сортировка", FontSize = 10.5, Foreground = B("Sub"), Margin = new Thickness(5, 4, 0, 0) },
                    new TextBlock { Text = "Обновить", FontSize = 10.5, Foreground = B("Sub"), Margin = new Thickness(5, 3, 0, 0) }
                }
            }
        };
        var subTransform = new TranslateTransform(0, 0);
        var subMenu = new Border
        {
            Background = B("Panel"),
            BorderBrush = TintBrush("Accent", 0x80),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(6, 0, 0, 0),
            Width = 106,
            RenderTransform = subTransform,
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Крупные значки", FontSize = 10, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 3) },
                    new TextBlock { Text = "Таблица", FontSize = 10, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 3) },
                    new TextBlock { Text = "Плитка", FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(0, 1, 0, 1) }
                }
            }
        };
        cascade.Children.Add(parentMenu);
        cascade.Children.Add(subMenu);
        Grid.SetRow(cascade, 0);
        delayGrid.Children.Add(cascade);

        var delayBarFill = new Border { Height = 6, Width = 54, CornerRadius = new CornerRadius(3), Background = B("Ok"), HorizontalAlignment = HorizontalAlignment.Left };
        var delayLabel = new TextBlock { FontFamily = MonoFont, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Ok"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var barHost = new Border { Width = 160, Height = 6, Background = B("Panel"), CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center, Child = delayBarFill };
        var barRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 2) };
        barRow.Children.Add(barHost);
        barRow.Children.Add(delayLabel);
        Grid.SetRow(barRow, 1);
        delayGrid.Children.Add(barRow);

        root.Children.Add(delayGrid);

        return (root, (after, animate) =>
        {
            delayLabel.Text = after ? "100 мс" : "400 мс";
            delayLabel.Foreground = after ? B("Ok") : B("Warn");
            delayBarFill.Background = after ? B("Ok") : B("Warn");
            AnimDouble(delayBarFill, FrameworkElement.WidthProperty, after ? 40 : 152, animate, 280);
            AnimDouble(subMenu, UIElement.OpacityProperty, after ? 1 : 0.45, animate, 240);
            AnimDouble(subTransform, TranslateTransform.XProperty, after ? 0 : 10, animate, 240);
        });
    }

    // ==================== 4. DESKTOP AND START ====================

    private (FrameworkElement, Action<bool, bool>) BuildDesktopAndStartScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "conv_desktop_pc")
        {
            var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 8, 0, 0) };
            icons.Children.Add(DesktopIconTile("\uE74D", "Корзина", "Sub"));

            var pcScale = new ScaleTransform(1, 1);
            var pcTile = DesktopIconTile("\uE7F4", "Этот ПК", "Accent", highlight: true);
            pcTile.Margin = new Thickness(10, 0, 0, 0);
            pcTile.RenderTransformOrigin = new Point(0.5, 0.5);
            pcTile.RenderTransform = pcScale;
            icons.Children.Add(pcTile);

            var deskFrame = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = icons
            };
            root.Children.Add(deskFrame);

            return (root, (after, animate) =>
            {
                AnimDouble(pcTile, UIElement.OpacityProperty, after ? 1 : 0, animate, 260);
                AnimDouble(pcScale, ScaleTransform.ScaleXProperty, after ? 1 : 0.72, animate, 260);
                AnimDouble(pcScale, ScaleTransform.ScaleYProperty, after ? 1 : 0.72, animate, 260);
            });
        }

        if (id == "ads")
        {
            var startBody = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
            startBody.Children.Add(new TextBlock { Text = "Закреплённые", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(0, 0, 0, 5) });
            var pinnedRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
            foreach (var g in new[] { "\uE8B7", "\uE756", "\uE713", "\uEB9F" })
                pinnedRow.Children.Add(TaskbarIconTile(g, B("Text")));
            startBody.Children.Add(pinnedRow);

            var adBlock = new Border
            {
                Background = TintBrush("Warn", 0x1E),
                BorderBrush = TintBrush("Warn", 0x70),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Height = 40,
                ClipToBounds = true,
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDockRight(ScenePill("Реклама", "Warn", fontSize: 9.5)),
                        new StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock { Text = "Рекомендации и советы", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") },
                                new TextBlock { Text = "Попробуйте приложение", FontSize = 9.5, Foreground = B("Sub") }
                            }
                        }
                    }
                }
            };
            var cleanNote = new TextBlock
            {
                Text = "Часть рекламных блоков отключена",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Ok"),
                Opacity = 0,
                Margin = new Thickness(2, 4, 0, 0)
            };
            startBody.Children.Add(adBlock);
            startBody.Children.Add(cleanNote);

            root.Children.Add(MiniWindow("Меню «Пуск»", "\uE80F", startBody));

            return (root, (after, animate) =>
            {
                AnimDouble(adBlock, FrameworkElement.HeightProperty, after ? 0 : 40, animate, 260);
                AnimDouble(adBlock, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                AnimDouble(cleanNote, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        if (id == "bing")
        {
            var body = new Grid { Margin = new Thickness(8, 6, 8, 6) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var localCol = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            localCol.Children.Add(new TextBlock { Text = "На компьютере", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), Margin = new Thickness(0, 0, 0, 4) });
            localCol.Children.Add(new TextBlock { Text = "▪ Калькулятор", FontSize = 11, Foreground = B("Text"), Margin = new Thickness(0, 1, 0, 2) });
            localCol.Children.Add(new TextBlock { Text = "▪ Отчёт_кальк.xlsx", FontSize = 10.5, Foreground = B("Sub") });
            Grid.SetColumn(localCol, 0);
            body.Children.Add(localCol);

            var bingCol = new Border
            {
                Width = 132,
                Background = TintBrush("Warn", 0x18),
                BorderBrush = TintBrush("Warn", 0x60),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 5, 7, 5),
                ClipToBounds = true,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = "Веб · Bing", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Warn"), Margin = new Thickness(0, 0, 0, 3) },
                        new TextBlock { Text = "Поиск в сети", FontSize = 10, Foreground = B("Sub") },
                        new TextBlock { Text = "Новости и ссылки", FontSize = 9.5, Foreground = B("Sub"), Opacity = 0.75, Margin = new Thickness(0, 2, 0, 0) }
                    }
                }
            };
            Grid.SetColumn(bingCol, 1);
            body.Children.Add(bingCol);

            root.Children.Add(MiniWindow("Поиск: «кальк»", "\uE721", body));

            return (root, (after, animate) =>
            {
                AnimDouble(bingCol, FrameworkElement.WidthProperty, after ? 0 : 132, animate, 280);
                AnimDouble(bingCol, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
            });
        }

        if (id == "debloat")
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var keepRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var app in new[] { "Калькулятор", "Блокнот", "Фото", "Store" })
                keepRow.Children.Add(AppMiniTile(app, "Ok", kept: true));

            var bloatTiles = new List<Border>();
            var bloatRow = new UniformGrid { Columns = 4 };
            foreach (var app in new[] { "Новости", "Погода", "Clipchamp", "TikTok" })
            {
                var tile = AppMiniTile(app, "Warn", kept: false);
                bloatTiles.Add(tile);
                bloatRow.Children.Add(tile);
            }

            stack.Children.Add(new TextBlock { Text = "ОСТАЮТСЯ", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Ok"), Margin = new Thickness(2, 0, 0, 4) });
            stack.Children.Add(keepRow);
            stack.Children.Add(new TextBlock { Text = "УДАЛЯЮТСЯ", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(2, 0, 0, 4) });
            stack.Children.Add(bloatRow);
            root.Children.Add(stack);

            return (root, (after, animate) =>
            {
                foreach (var tile in bloatTiles)
                {
                    AnimDouble(tile, UIElement.OpacityProperty, after ? 0.28 : 1, animate, 260);
                    if (tile.Child is TextBlock tb)
                        tb.TextDecorations = after ? TextDecorations.Strikethrough : null;
                }
            });
        }

        if (id == "xbox_bar")
        {
            var frame = new Grid();
            var gameBg = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 8, 10, 8),
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDockRight(ScenePill("Xbox и Game Pass остаются", "Ok", fontSize: 9.5)),
                        new StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Children =
                            {
                                new TextBlock { Text = "Игровой экран", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text") },
                                new TextBlock { Text = "Без наложения Win+G", FontSize = 9.5, Foreground = B("Sub") }
                            }
                        }
                    }
                }
            };
            frame.Children.Add(gameBg);

            var overlayT = new TranslateTransform(0, 0);
            var xboxOverlay = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Accent", 0x99),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(10, 8, 10, 0),
                VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = overlayT,
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDockRight(ScenePill("Win+G", "Warn", fontSize: 9.5)),
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                SceneGlyph("\uE7FC", 12, B("Accent")),
                                new TextBlock { Text = " Xbox Game Bar · Оверлей", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) }
                            }
                        }
                    }
                }
            };
            frame.Children.Add(xboxOverlay);
            root.Children.Add(frame);

            return (root, (after, animate) =>
            {
                AnimDouble(xboxOverlay, UIElement.OpacityProperty, after ? 0 : 1, animate, 260);
                AnimDouble(overlayT, TranslateTransform.YProperty, after ? -18 : 0, animate, 260);
            });
        }

        if (id == "onedrive")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var odRow = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Accent", 0x70),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Child = new DockPanel
                {
                    Children =
                    {
                        SetDockRight(ScenePill("В трее · Синхр.", "Warn", fontSize: 9.5)),
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                SceneGlyph("\uE753", 14, B("Accent")),
                                new TextBlock { Text = " Microsoft OneDrive", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) }
                            }
                        }
                    }
                }
            };
            var status = new TextBlock
            {
                Text = "OneDrive удалён из автозапуска и трея",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Ok"),
                Margin = new Thickness(2, 8, 0, 0),
                Opacity = 0
            };
            stack.Children.Add(odRow);
            stack.Children.Add(status);
            card.Child = stack;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(odRow, UIElement.OpacityProperty, after ? 0.25 : 1, animate, 260);
                AnimDouble(status, UIElement.OpacityProperty, after ? 1 : 0, animate, 260);
            });
        }

        // edge_remove
        var browsers = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var edgeScale = new ScaleTransform(1, 1);
        var edgeCard = new Border
        {
            Background = B("Surface2"),
            BorderBrush = TintBrush("Warn", 0x77),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Width = 118,
            Padding = new Thickness(10, 10, 10, 10),
            Margin = new Thickness(0, 0, 12, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = edgeScale,
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    SceneGlyph("\uE774", 18, B("Warn")),
                    new TextBlock { Text = "Microsoft Edge", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) },
                    new TextBlock { Text = "Будет удалён", FontSize = 9.5, Foreground = B("Warn"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) }
                }
            }
        };
        var altBrowser = new Border
        {
            Background = B("Panel"),
            BorderBrush = TintBrush("Ok", 0x88),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Width = 128,
            Padding = new Thickness(10, 10, 10, 10),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    SceneGlyph("\uE774", 18, B("Ok")),
                    new TextBlock { Text = "Ваш браузер", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) },
                    new TextBlock { Text = "Остаётся основным", FontSize = 9.5, Foreground = B("Ok"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) }
                }
            }
        };
        browsers.Children.Add(edgeCard);
        browsers.Children.Add(altBrowser);
        root.Children.Add(browsers);

        return (root, (after, animate) =>
        {
            AnimDouble(edgeCard, UIElement.OpacityProperty, after ? 0.2 : 1, animate, 260);
            AnimDouble(edgeScale, ScaleTransform.ScaleXProperty, after ? 0.88 : 1, animate, 260);
            AnimDouble(edgeScale, ScaleTransform.ScaleYProperty, after ? 0.88 : 1, animate, 260);
        });
    }

    private Border DesktopIconTile(string glyph, string label, string brushKey, bool highlight = false) =>
        new()
        {
            Width = 74,
            Background = highlight ? B("AccentSoft") : Brushes.Transparent,
            BorderBrush = highlight ? TintBrush("Accent", 0x88) : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 7, 6, 7),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    SceneGlyph(glyph, 20, B(brushKey)),
                    new TextBlock { Text = label, FontSize = 10, Foreground = B("Text"), TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0) }
                }
            }
        };

    private Border AppMiniTile(string name, string brushKey, bool kept) =>
        new()
        {
            Background = kept ? TintBrush(brushKey, 0x1E) : B("Surface2"),
            BorderBrush = kept ? TintBrush(brushKey, 0x70) : B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5, 6, 5, 6),
            Margin = new Thickness(2, 0, 2, 0),
            Child = new TextBlock
            {
                Text = name,
                FontSize = 9.5,
                FontWeight = kept ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = kept ? B("Text") : B("Sub"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            }
        };

    // ==================== 5. INPUT AND GAMING ====================

    private (FrameworkElement, Action<bool, bool>) BuildInputAndGamingScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "mouse_accel")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 8, 12, 8)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var canvas = new Canvas { Width = 172, Height = 92, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            // Оси
            canvas.Children.Add(new Line { X1 = 10, Y1 = 82, X2 = 162, Y2 = 82, Stroke = B("Line"), StrokeThickness = 1 });
            canvas.Children.Add(new Line { X1 = 10, Y1 = 10, X2 = 10, Y2 = 82, Stroke = B("Line"), StrokeThickness = 1 });

            // Кривая ускорения (До)
            var accelCurve = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 10,82 Q 100,76 158,14"),
                Stroke = B("Warn"),
                StrokeThickness = 2.2,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            // Линейная прямая 1:1 (После)
            var linearLine = new Line
            {
                X1 = 10, Y1 = 82, X2 = 158, Y2 = 14,
                Stroke = B("Accent"),
                StrokeThickness = 2.6
            };
            var dotTransform = new TranslateTransform(0, 0);
            var dot = new Ellipse { Width = 9, Height = 9, Fill = B("Accent"), Stroke = B("Bg"), StrokeThickness = 1.5, RenderTransform = dotTransform };
            Canvas.SetLeft(dot, 80);
            Canvas.SetTop(dot, 44);

            canvas.Children.Add(accelCurve);
            canvas.Children.Add(linearLine);
            canvas.Children.Add(dot);
            Grid.SetColumn(canvas, 0);
            grid.Children.Add(canvas);

            var badge = ScenePill("Без ускорения", "Accent", fontSize: 10);
            var sub = new TextBlock { Text = "Точнее повторяет мышь", FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(0, 6, 0, 0) };
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            right.Children.Add(badge);
            right.Children.Add(sub);
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);

            card.Child = grid;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(linearLine, UIElement.OpacityProperty, after ? 1 : 0.22, animate, 260);
                AnimDouble(accelCurve, UIElement.OpacityProperty, after ? 0.22 : 1, animate, 260);
                AnimDouble(dotTransform, TranslateTransform.YProperty, after ? 0 : 14, animate, 260);
                dot.Fill = after ? B("Accent") : B("Warn");
                if (badge.Child is TextBlock tb)
                {
                    tb.Text = after ? "Без ускорения" : "Ускорение вкл.";
                    tb.Foreground = after ? B("Accent") : B("Warn");
                }
                badge.Background = TintBrush(after ? "Accent" : "Warn", 0x26);
                badge.BorderBrush = TintBrush(after ? "Accent" : "Warn", 0x77);
                sub.Text = after ? "Точнее повторяет мышь" : "Зависит от скорости";
            });
        }

        if (id == "mouse_speed_default")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 12, 14, 12)
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var pill = ScenePill("10 / 20 · 1:1", "Accent", fontSize: 10);
            DockPanel.SetDock(pill, Dock.Right);
            head.Children.Add(pill);
            head.Children.Add(new TextBlock
            {
                Text = "Скорость указателя",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(head);

            var trackHost = new Canvas { Width = 240, Height = 30, HorizontalAlignment = HorizontalAlignment.Center };
            trackHost.Children.Add(new Line { X1 = 10, Y1 = 15, X2 = 230, Y2 = 15, Stroke = B("Line"), StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            for (int tick = 0; tick <= 10; tick++)
            {
                double tx = 10 + tick * 22;
                bool mid = tick == 5;
                trackHost.Children.Add(new Line
                {
                    X1 = tx, Y1 = mid ? 6 : 11,
                    X2 = tx, Y2 = mid ? 24 : 19,
                    Stroke = mid ? B("Accent") : B("Line"),
                    StrokeThickness = mid ? 2 : 1
                });
            }
            var knobTx = new TranslateTransform(0, 0);
            var knob = new Ellipse
            {
                Width = 14, Height = 14,
                Fill = B("Accent"),
                Stroke = B("Bg"),
                StrokeThickness = 2,
                RenderTransform = knobTx
            };
            Canvas.SetLeft(knob, 113); // center at x = 120 (6th notch = 10/20)
            Canvas.SetTop(knob, 8);
            trackHost.Children.Add(knob);
            stack.Children.Add(trackHost);

            var sub = new TextBlock
            {
                Text = "6-е деление: без программного масштабирования",
                FontSize = 10.5,
                Foreground = B("Sub"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            };
            stack.Children.Add(sub);
            card.Child = stack;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(knobTx, TranslateTransform.XProperty, after ? 0 : 66, animate, 260);
                knob.Fill = after ? B("Accent") : B("Warn");
                if (pill.Child is TextBlock tb)
                {
                    tb.Text = after ? "10 / 20 · 1:1" : "16 / 20 · смещено";
                    tb.Foreground = after ? B("Accent") : B("Warn");
                }
                pill.Background = TintBrush(after ? "Accent" : "Warn", 0x26);
                pill.BorderBrush = TintBrush(after ? "Accent" : "Warn", 0x77);
                sub.Text = after ? "6-е деление: 1:1 без масштабирования" : "Смещённая скорость (пропуск пикселей)";
            });
        }

        if (id == "mouse_no_snap")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var canvas = new Canvas { Width = 250, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            // Mini dialog window
            var dlg = new Border
            {
                Width = 166, Height = 72,
                Background = B("Side"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8)
            };
            var dlgStack = new StackPanel();
            dlgStack.Children.Add(new TextBlock { Text = "Подтвердите действие", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            btnRow.Children.Add(new Border
            {
                Background = B("Panel"), BorderBrush = B("Line"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0),
                Child = new TextBlock { Text = "Отмена", FontSize = 9.5, Foreground = B("Sub") }
            });
            btnRow.Children.Add(new Border
            {
                Background = B("AccentSoft"), BorderBrush = B("Accent"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 2, 10, 2),
                Child = new TextBlock { Text = "ОК", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent") }
            });
            dlgStack.Children.Add(btnRow);
            dlg.Child = dlgStack;
            Canvas.SetLeft(dlg, 72);
            Canvas.SetTop(dlg, 10);
            canvas.Children.Add(dlg);

            // Jump trajectory dashed arc (visible in Before)
            var jumpArc = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 26,40 Q 112,4 198,60"),
                Stroke = B("Warn"),
                StrokeThickness = 1.6,
                StrokeDashArray = new DoubleCollection { 4, 3 }
            };
            canvas.Children.Add(jumpArc);

            // Vector cursor
            var curTx = new TranslateTransform(0, 0);
            var cursor = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0,0 L 0,14 L 3.5,11 L 6,16 L 8,15 L 5.5,10 L 10,10 Z"),
                Fill = B("Text"),
                Stroke = B("Bg"),
                StrokeThickness = 1.1,
                RenderTransform = curTx
            };
            Canvas.SetLeft(cursor, 24);
            Canvas.SetTop(cursor, 34);
            canvas.Children.Add(cursor);

            var pill = ScenePill("Курсор на месте", "Accent", fontSize: 10);
            Canvas.SetLeft(pill, 4);
            Canvas.SetTop(pill, 72);
            canvas.Children.Add(pill);

            card.Child = canvas;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(curTx, TranslateTransform.XProperty, after ? 0 : 174, animate, 280);
                AnimDouble(curTx, TranslateTransform.YProperty, after ? 0 : 24, animate, 280);
                AnimDouble(jumpArc, UIElement.OpacityProperty, after ? 0.0 : 0.9, animate, 240);
                if (pill.Child is TextBlock tb)
                {
                    tb.Text = after ? "Курсор на месте" : "Прыгает на «ОК»";
                    tb.Foreground = after ? B("Accent") : B("Warn");
                }
                pill.Background = TintBrush(after ? "Accent" : "Warn", 0x26);
                pill.BorderBrush = TintBrush(after ? "Accent" : "Warn", 0x77);
            });
        }

        if (id == "sticky_keys")
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var keys = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            for (int i = 0; i < 5; i++)
            {
                keys.Children.Add(new Border
                {
                    Background = B("Surface2"),
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(1, 1, 1, 2.5),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = new Thickness(2.5, 0, 2.5, 0),
                    Child = new TextBlock { Text = "Shift", FontFamily = MonoFont, FontSize = 9.5, Foreground = B("Text") }
                });
            }
            stack.Children.Add(keys);

            var popupHost = new Grid { Height = 56 };
            var popup = new Border
            {
                Background = B("Surface2"),
                BorderBrush = TintBrush("Warn", 0x88),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        SceneGlyph("\uE7BA", 14, B("Warn")),
                        new TextBlock { Text = " Включить залипание клавиш?", FontSize = 10.5, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) }
                    }
                }
            };
            var okNote = ScenePill("Вызов клавишами отключён", "Ok", fontSize: 10.5);
            okNote.HorizontalAlignment = HorizontalAlignment.Center;
            okNote.VerticalAlignment = VerticalAlignment.Center;
            okNote.Opacity = 0;

            popupHost.Children.Add(popup);
            popupHost.Children.Add(okNote);
            stack.Children.Add(popupHost);
            root.Children.Add(stack);

            return (root, (after, animate) =>
            {
                AnimDouble(popup, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(okNote, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        if (id == "gamedvr_off")
        {
            var gameCard = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var grid = new Grid();
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            left.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    SceneGlyph("\uE7FC", 16, B("Accent")),
                    new TextBlock { Text = " Игровой процесс", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) }
                }
            });
            left.Children.Add(new TextBlock { Text = "Кодировщик видеокарты и диск", FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(0, 4, 0, 0) });

            var recPill = new Border
            {
                Background = TintBrush("Bad", 0x26),
                BorderBrush = TintBrush("Bad", 0x99),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 3, 8, 3),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "● REC  Фон", FontFamily = MonoFont, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B("Bad") }
            };
            var offPill = ScenePill("Запись выключена", "Ok", fontSize: 10);
            offPill.HorizontalAlignment = HorizontalAlignment.Right;
            offPill.VerticalAlignment = VerticalAlignment.Center;
            offPill.Opacity = 0;

            grid.Children.Add(left);
            grid.Children.Add(recPill);
            grid.Children.Add(offPill);
            gameCard.Child = grid;
            root.Children.Add(gameCard);

            return (root, (after, animate) =>
            {
                AnimDouble(recPill, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
                AnimDouble(offPill, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            });
        }

        // Игровой/графический конвейер: gamemode, hags, windowed_opt, mmcss
        if (id == "hags" || id == "windowed_opt")
        {
            bool isHags = id == "hags";
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 10, 10, 10)
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var pipe = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            var node1 = PipelineBox(isHags ? "CPU" : "DX10/11", isHags ? "Очередь" : "Окно", "Sub");
            var middle = PipelineBox(isHags ? "Шина" : "Буфер DWM", isHags ? "Ожидание" : "Копия", "Warn");
            middle.Width = 84;
            middle.ClipToBounds = true;
            var node3 = PipelineBox(isHags ? "GPU" : "Экран", isHags ? "HAGS" : "Прямой кадр", "Accent");

            pipe.Children.Add(node1);
            pipe.Children.Add(new TextBlock { Text = " → ", Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center });
            pipe.Children.Add(middle);
            pipe.Children.Add(new TextBlock { Text = " → ", Foreground = B("Accent"), VerticalAlignment = VerticalAlignment.Center });
            pipe.Children.Add(node3);

            var tag = new TextBlock
            {
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Accent"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0)
            };
            stack.Children.Add(pipe);
            stack.Children.Add(tag);
            card.Child = stack;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(middle, FrameworkElement.WidthProperty, after ? 0 : 84, animate, 280);
                AnimDouble(middle, UIElement.OpacityProperty, after ? 0 : 1, animate, 200);
                node3.BorderBrush = after ? B("Accent") : B("Line");
                node3.Background = after ? B("AccentSoft") : B("Surface2");
                tag.Text = isHags
                    ? (after ? "Видеокарта сама планирует кадры (HAGS)" : "Очередь видеокарты идёт через процессор")
                    : (after ? "Оптимизированный вывод SwapEffect" : "Дополнительное копирование через DWM");
                tag.Foreground = after ? B("Ok") : B("Sub");
            });
        }

        // gamemode и mmcss — распределение приоритета процессора/ресурсов
        var priorityCard = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var pStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var (gameRow, gameFill, gameVal) = AnimatedMetricBar(id == "gamemode" ? "Игра" : "Игры и видео (MMCSS)", "Accent");
        var (bgRow, bgFill, bgVal) = AnimatedMetricBar(id == "gamemode" ? "Фоновые задачи" : "Фоновые задачи", "Sub");
        pStack.Children.Add(gameRow);
        pStack.Children.Add(bgRow);
        priorityCard.Child = pStack;
        root.Children.Add(priorityCard);

        return (root, (after, animate) =>
        {
            AnimDouble(gameFill, FrameworkElement.WidthProperty, after ? 186 : 108, animate, 300);
            AnimDouble(bgFill, FrameworkElement.WidthProperty, after ? 48 : 118, animate, 300);
            gameVal.Text = after ? "Высокий" : "Обычный";
            gameVal.Foreground = after ? B("Ok") : B("Sub");
            bgVal.Text = after ? (id == "gamemode" ? "Меньше помех" : "Ниже") : "Обычный фон";
            bgVal.Foreground = after ? B("Sub") : B("Warn");
        });
    }

    private Border PipelineBox(string title, string sub, string brushKey) =>
        new()
        {
            Background = B("Surface2"),
            BorderBrush = TintBrush(brushKey, 0x77),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = sub, FontSize = 9.5, Foreground = B(brushKey), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) }
                }
            }
        };

    private (StackPanel Row, Border Fill, TextBlock ValueText) AnimatedMetricBar(string label, string brushKey)
    {
        var val = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(val, Dock.Right);
        top.Children.Add(val);
        top.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = B("Text") });

        var fill = new Border { Height = 8, Width = 90, CornerRadius = new CornerRadius(4), Background = B(brushKey), HorizontalAlignment = HorizontalAlignment.Left };
        var track = new Border { Height = 8, Background = B("Bg"), BorderBrush = B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = fill };

        var sp = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        sp.Children.Add(top);
        sp.Children.Add(track);
        return (sp, fill, val);
    }

    // ==================== 6. POWER AND DISK ====================

    private (FrameworkElement, Action<bool, bool>) BuildPowerAndDiskScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "power_high" || id == "power_throttling")
        {
            bool isHigh = id == "power_high";
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var dp = new DockPanel();
            var rightNote = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0), Width = 116 };
            var modePill = ScenePill(isHigh ? "Выше произв." : "Без ограничения", "Accent", fontSize: 10);
            var hintTb = new TextBlock { FontSize = 10, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            rightNote.Children.Add(modePill);
            rightNote.Children.Add(hintTb);
            DockPanel.SetDock(rightNote, Dock.Right);
            dp.Children.Add(rightNote);

            var barsHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Height = 82 };
            var bars = new List<Border>();
            string[] names = isHigh ? new[] { "C1", "C2", "C3", "C4" } : new[] { "Окно", "Фон 1", "Фон 2" };
            foreach (var n in names)
            {
                var col = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 6, 0) };
                var bar = new Border { Width = isHigh ? 22 : 30, Height = 36, CornerRadius = new CornerRadius(4, 4, 2, 2), Background = B("Accent"), VerticalAlignment = VerticalAlignment.Bottom };
                bars.Add(bar);
                var track = new Border { Width = isHigh ? 22 : 30, Height = 64, Background = B("Bg"), BorderBrush = B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = bar };
                col.Children.Add(track);
                col.Children.Add(new TextBlock { Text = n, FontFamily = MonoFont, FontSize = 9.5, Foreground = B("Sub"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) });
                barsHost.Children.Add(col);
            }
            dp.Children.Add(barsHost);
            card.Child = dp;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                if (isHigh)
                {
                    double[] beforeH = { 26, 38, 22, 32 };
                    for (int i = 0; i < bars.Count; i++)
                    {
                        AnimDouble(bars[i], FrameworkElement.HeightProperty, after ? 58 : beforeH[i], animate, 280);
                        bars[i].Background = after ? B("Accent") : B("Sub");
                    }
                    hintTb.Text = after ? "Схема «Высокая производительность» (выше расход и нагрев)" : "Сбалансированная схема питания";
                    if (modePill.Child is TextBlock tb) { tb.Text = after ? "Высокая" : "Баланс"; tb.Foreground = after ? B("Accent") : B("Sub"); }
                }
                else
                {
                    AnimDouble(bars[0], FrameworkElement.HeightProperty, 56, animate, 260);
                    AnimDouble(bars[1], FrameworkElement.HeightProperty, after ? 54 : 20, animate, 280);
                    AnimDouble(bars[2], FrameworkElement.HeightProperty, after ? 52 : 18, animate, 280);
                    bars[1].Background = after ? B("Ok") : B("Warn");
                    bars[2].Background = after ? B("Ok") : B("Warn");
                    hintTb.Text = after ? "Ограничение фона отключено" : "Фон ограничен энергосбережением";
                    if (modePill.Child is TextBlock tb) { tb.Text = after ? "Без ограничения" : "Ограничение"; tb.Foreground = after ? B("Ok") : B("Warn"); }
                }
            });
        }

        if (id == "usb_pcie_power")
        {
            var grid = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Center };
            var (usbCard, usbState) = DevicePowerCard("\uE88E", "USB-устройства");
            var (pcieCard, pcieState) = DevicePowerCard("\uE964", "PCI Express (GPU)");
            usbCard.Margin = new Thickness(0, 0, 8, 0);
            grid.Children.Add(usbCard);
            grid.Children.Add(pcieCard);
            root.Children.Add(grid);

            return (root, (after, animate) =>
            {
                foreach (var (c, s) in new[] { (usbCard, usbState), (pcieCard, pcieState) })
                {
                    c.BorderBrush = after ? TintBrush("Ok", 0x99) : TintBrush("Warn", 0x77);
                    AnimDouble(c, UIElement.OpacityProperty, after ? 1 : 0.72, animate, 240);
                    s.Text = after ? "● Энергосбережение выкл." : "☾ Режим сна";
                    s.Foreground = after ? B("Ok") : B("Warn");
                }
            });
        }

        if (id == "hibernate_off")
        {
            var card = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10)
            };
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var freeTag = new TextBlock { FontFamily = MonoFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Ok"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(freeTag, Dock.Right);
            top.Children.Add(freeTag);
            top.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    SceneGlyph("\uEDA2", 13, B("Accent")),
                    new TextBlock { Text = " Системный диск", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center }
                }
            });
            stack.Children.Add(top);

            var barStack = new StackPanel { Orientation = Orientation.Horizontal, Height = 16 };
            var sysSeg = new Border { Width = 116, Background = B("Sub"), Opacity = 0.55, CornerRadius = new CornerRadius(4, 0, 0, 4), Margin = new Thickness(0, 0, 2, 0) };
            var hiberSeg = new Border { Width = 68, Background = B("Warn"), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 2, 0), ClipToBounds = true, Child = new TextBlock { Text = "hiberfil", FontSize = 8.5, FontWeight = FontWeights.SemiBold, Foreground = B("OnAccent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            var freeSeg = new Border { Width = 90, Background = TintBrush("Ok", 0x55), BorderBrush = TintBrush("Ok", 0x99), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0, 4, 4, 0) };
            barStack.Children.Add(sysSeg);
            barStack.Children.Add(hiberSeg);
            barStack.Children.Add(freeSeg);

            stack.Children.Add(new Border { Background = B("Bg"), BorderBrush = B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(2), Child = barStack });
            var legend = new TextBlock { FontSize = 10, Foreground = B("Sub"), Margin = new Thickness(0, 8, 0, 0) };
            stack.Children.Add(legend);

            card.Child = stack;
            root.Children.Add(card);

            return (root, (after, animate) =>
            {
                AnimDouble(hiberSeg, FrameworkElement.WidthProperty, after ? 0 : 68, animate, 300);
                AnimDouble(hiberSeg, UIElement.OpacityProperty, after ? 0 : 1, animate, 220);
                AnimDouble(freeSeg, FrameworkElement.WidthProperty, after ? 158 : 90, animate, 300);
                freeTag.Text = after ? "Место может освободиться" : "Файл гибернации";
                freeTag.Foreground = after ? B("Ok") : B("Warn");
                legend.Text = after ? "Файл гибернации удалён · сон продолжает работать" : "Файл hiberfil.sys занимает место на системном диске";
            });
        }

        // ntfs_lastaccess
        var ntfsCard = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 10, 12, 10)
        };
        var nStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var readRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 6) };
        readRow.Children.Add(ScenePill("ЧТЕНИЕ", "Ok", fontSize: 9.5));
        readRow.Children.Add(new TextBlock { Text = "  Открытие файла на SSD (Документ.pdf)", FontSize = 11, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });

        var writeRow = new Border
        {
            Background = TintBrush("Warn", 0x1E),
            BorderBrush = TintBrush("Warn", 0x70),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    ScenePill("ЗАПИСЬ", "Warn", fontSize: 9.5),
                    new TextBlock { Text = "  Обновление даты LastAccess в NTFS", FontSize = 10.5, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        nStack.Children.Add(readRow);
        nStack.Children.Add(writeRow);
        ntfsCard.Child = nStack;
        root.Children.Add(ntfsCard);

        return (root, (after, animate) =>
        {
            AnimDouble(writeRow, UIElement.OpacityProperty, after ? 0.22 : 1, animate, 260);
        });
    }

    private (Border Card, TextBlock StateText) DevicePowerCard(string glyph, string title)
    {
        var state = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 10, 10, 10),
            Child = new StackPanel
            {
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            SceneGlyph(glyph, 14, B("Accent")),
                            new TextBlock { Text = " " + title, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) }
                        }
                    },
                    state
                }
            }
        };
        return (card, state);
    }

    // ==================== 7. SERVICES ====================

    private (FrameworkElement, Action<bool, bool>) BuildServicesScene(string id)
    {
        (string Name, string Desc, string Before, string After, string AfterTone)[] rows = id switch
        {
            "sysmain" => new[]
            {
                ("SysMain", "Предзагрузка программ", "Авто", "Вручную", "Ok")
            },
            "search_index" => new[]
            {
                ("WSearch", "Индексация поиска Windows", "Авто", "Отключена", "Accent")
            },
            "remote_reg" => new[]
            {
                ("RemoteRegistry", "Удалённый доступ к реестру", "Вручную", "Отключена", "Ok")
            },
            "print_off" => new[]
            {
                ("Spooler", "Диспетчер очереди печати", "Авто", "Отключена", "Warn")
            },
            _ => new[]
            {
                ("MapsBroker", "Диспетчер карт", "Авто", "Вручную", "Ok"),
                ("WerSvc", "Отчёты об ошибках", "Авто", "Вручную", "Ok"),
                ("RetailDemo", "Демонстрация магазина", "Авто", "Отключена", "Accent")
            }
        };

        var list = new StackPanel { Margin = new Thickness(8, 6, 8, 6), VerticalAlignment = VerticalAlignment.Center };
        var updaters = new List<Action<bool>>();

        foreach (var item in rows)
        {
            var dp = new DockPanel();
            var pillText = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                VerticalAlignment = VerticalAlignment.Center,
                Child = pillText
            };
            DockPanel.SetDock(pill, Dock.Right);
            dp.Children.Add(pill);

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = item.Name, FontFamily = MonoFont, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
            left.Children.Add(new TextBlock { Text = item.Desc, FontSize = 9.5, Foreground = B("Sub") });
            dp.Children.Add(left);

            var rowBorder = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 2, 0, 3),
                Child = dp
            };
            list.Children.Add(rowBorder);

            updaters.Add(after =>
            {
                string tone = after ? item.AfterTone : "Warn";
                pillText.Text = after ? item.After : item.Before;
                pillText.Foreground = B(tone);
                pill.Background = TintBrush(tone, 0x24);
                pill.BorderBrush = TintBrush(tone, 0x77);
            });
        }

        var win = MiniWindow("Службы Windows", "\uE713", list);
        win.Margin = new Thickness(12, 10, 12, 8);

        return (win, (after, _) =>
        {
            foreach (var u in updaters) u(after);
        });
    }

    // ==================== 8. PRIVACY AND NETWORK ====================

    private (FrameworkElement, Action<bool, bool>) BuildPrivacyAndNetworkScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };
        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 10, 12, 10)
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string rightTitle = id switch
        {
            "delivery_opt" => "Другие ПК",
            "activity" => "Облако MS",
            _ => "Телеметрия MS"
        };
        string rightGlyph = id == "delivery_opt" ? "\uE7F4" : "\uE753";

        var leftNode = NetworkNode("\uE7F4", "Ваш ПК", "Accent");
        var rightNode = NetworkNode(rightGlyph, rightTitle, "Sub");
        Grid.SetColumn(leftNode, 0);
        Grid.SetColumn(rightNode, 2);

        var flowGrid = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var linkLine = new Border { Height = 2, Background = B("Warn"), VerticalAlignment = VerticalAlignment.Center };
        var packets = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
            packets.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = B("Warn"), Margin = new Thickness(5, 0, 5, 0) });
        var shieldBadge = ScenePill(id == "delivery_opt" ? "P2P выкл" : "Остановлено", "Ok", fontSize: 9.5, solidBorder: true);
        shieldBadge.HorizontalAlignment = HorizontalAlignment.Center;
        shieldBadge.VerticalAlignment = VerticalAlignment.Center;

        flowGrid.Children.Add(linkLine);
        flowGrid.Children.Add(packets);
        flowGrid.Children.Add(shieldBadge);
        Grid.SetColumn(flowGrid, 1);

        row.Children.Add(leftNode);
        row.Children.Add(flowGrid);
        row.Children.Add(rightNode);
        stack.Children.Add(row);

        var subNote = new TextBlock
        {
            FontSize = 10,
            Foreground = B("Sub"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0)
        };
        stack.Children.Add(subNote);
        card.Child = stack;
        root.Children.Add(card);

        return (root, (after, animate) =>
        {
            AnimDouble(packets, UIElement.OpacityProperty, after ? 0 : 1, animate, 240);
            AnimDouble(linkLine, UIElement.OpacityProperty, after ? 0.25 : 0.9, animate, 240);
            AnimDouble(rightNode, UIElement.OpacityProperty, after ? 0.45 : 1, animate, 240);
            AnimDouble(shieldBadge, UIElement.OpacityProperty, after ? 1 : 0, animate, 240);
            subNote.Text = id switch
            {
                "delivery_opt" => after ? "Загрузка только с серверов Microsoft" : "Ваш канал тратится на раздачу другим ПК",
                "activity" => after ? "Публикация журнала действий ограничена" : "Синхронизация открытых программ включена",
                _ => after ? "Минимум для редакции; службы и задачи отключены" : "Фоновая отправка диагностических пакетов"
            };
            subNote.Foreground = after ? B("Ok") : B("Warn");
        });
    }

    private Border NetworkNode(string glyph, string label, string brushKey) =>
        new()
        {
            Background = B("Surface2"),
            BorderBrush = TintBrush(brushKey, 0x77),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Width = 86,
            Padding = new Thickness(6, 7, 6, 7),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    SceneGlyph(glyph, 16, B(brushKey)),
                    new TextBlock { Text = label, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap }
                }
            }
        };

    // ==================== 9. UPDATES ====================

    private (FrameworkElement, Action<bool, bool>) BuildUpdatesScene(string id)
    {
        var body = new StackPanel { Margin = new Thickness(10, 8, 10, 8), VerticalAlignment = VerticalAlignment.Center };

        // Строка обновлений безопасности — приходит как обычно
        var secRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        secRow.Children.Add(SetDockRight(ScenePill("Как обычно", "Ok", fontSize: 9.5)));
        secRow.Children.Add(new TextBlock { Text = "Обновления безопасности", FontSize = 11, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(secRow);

        var targetTitle = new TextBlock
        {
            Text = id switch
            {
                "no_auto_reboot" => "Перезагрузка после установки",
                "no_driver_wu" => "Драйверы через Центр обновления",
                _ => "Крупные обновления функций"
            },
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var statusText = new TextBlock { FontSize = 10, FontWeight = FontWeights.SemiBold };
        var statusPill = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = statusText
        };
        var targetDp = new DockPanel();
        DockPanel.SetDock(statusPill, Dock.Right);
        targetDp.Children.Add(statusPill);
        targetDp.Children.Add(targetTitle);

        var targetBox = new Border
        {
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 7, 9, 7),
            Child = targetDp
        };
        body.Children.Add(targetBox);

        var win = MiniWindow("Центр обновления Windows", "\uE777", body);
        win.Margin = new Thickness(12, 10, 12, 8);

        return (win, (after, _) =>
        {
            string label = id switch
            {
                "no_auto_reboot" => after ? "Не при работе" : "Автоперезагрузка",
                "no_driver_wu" => after ? "Исключены" : "Автозамена",
                _ => after ? "До 365 дней" : "Без отсрочки"
            };
            string tone = after ? "Accent" : "Warn";
            statusText.Text = label;
            statusText.Foreground = B(tone);
            statusPill.Background = TintBrush(tone, 0x24);
            statusPill.BorderBrush = TintBrush(tone, 0x80);
            targetBox.BorderBrush = TintBrush(tone, 0x66);
        });
    }

    // ==================== 10. SECURITY ====================

    private (FrameworkElement, Action<bool, bool>) BuildSecurityScene(string id)
    {
        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };

        if (id == "uac_quiet" || id == "smartscreen_off")
        {
            bool isUac = id == "uac_quiet";
            var guardDialog = MiniWindow(
                isUac ? "Контроль учётных записей" : "Фильтр SmartScreen",
                "\uE83D",
                new StackPanel
                {
                    Margin = new Thickness(10, 7, 10, 7),
                    Children =
                    {
                        new TextBlock
                        {
                            Text = isUac ? "Разрешить этому приложению вносить изменения?" : "Windows защитила компьютер от неизвестного файла",
                            FontSize = 10.5,
                            Foreground = B("Text"),
                            TextWrapping = TextWrapping.Wrap
                        },
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Margin = new Thickness(0, 7, 0, 0),
                            Children =
                            {
                                ScenePill(isUac ? "Да" : "Не запускать", "Accent", fontSize: 9.5),
                                new Border { Width = 6 },
                                ScenePill(isUac ? "Нет" : "Подробнее", "Sub", fontSize: 9.5)
                            }
                        }
                    }
                });

            var riskBanner = new Border
            {
                Background = TintBrush("Bad", 0x1E),
                BorderBrush = TintBrush("Bad", 0x99),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 10, 12, 10),
                Opacity = 0,
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        SceneGlyph("\uE7BA", 18, B("Bad")),
                        new TextBlock
                        {
                            Text = isUac ? "Запрос прав (UAC) отключён" : "Предупреждения SmartScreen выключены",
                            FontSize = 11.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = B("Bad"),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 5, 0, 0)
                        },
                        new TextBlock
                        {
                            Text = isUac ? "Любая программа получает права без вопроса" : "Незнакомые файлы запускаются без проверки",
                            FontSize = 10,
                            Foreground = B("Sub"),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 2, 0, 0)
                        }
                    }
                }
            };

            root.Children.Add(guardDialog);
            root.Children.Add(riskBanner);

            return (root, (after, animate) =>
            {
                AnimDouble(guardDialog, UIElement.OpacityProperty, after ? 0 : 1, animate, 260);
                AnimDouble(riskBanner, UIElement.OpacityProperty, after ? 1 : 0, animate, 260);
            });
        }

        // defender_off и vbs_off
        bool isDefender = id == "defender_off";
        var shieldIcon = SceneGlyph("\uE83D", 26, B("Ok"));
        var titleTb = new TextBlock
        {
            Text = isDefender ? "Защитник Windows" : "Изоляция ядра (VBS)",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text")
        };
        var stateTb = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 0) };

        var knobT = new TranslateTransform(16, 0);
        var knob = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = B("Text"), HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = knobT };
        var toggleTrack = new Border
        {
            Width = 34,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = knob
        };

        var secDp = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(toggleTrack, Dock.Right);
        secDp.Children.Add(toggleTrack);
        var leftStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftStack.Children.Add(shieldIcon);
        var txtStack = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        txtStack.Children.Add(titleTb);
        txtStack.Children.Add(stateTb);
        leftStack.Children.Add(txtStack);
        secDp.Children.Add(leftStack);

        var secCard = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(14, 12, 14, 12),
            Child = secDp
        };
        root.Children.Add(secCard);

        return (root, (after, animate) =>
        {
            string tone = after ? "Bad" : "Ok";
            shieldIcon.Foreground = B(tone);
            secCard.BorderBrush = TintBrush(tone, 0x88);
            toggleTrack.Background = after ? TintBrush("Bad", 0x44) : B("Ok");
            AnimDouble(knobT, TranslateTransform.XProperty, after ? 0 : 16, animate, 240);
            stateTb.Text = isDefender
                ? (after ? "Выключен · высокий риск без антивируса" : "Активна защита в реальном времени")
                : (after ? "Отключена · ниже защита; часть античитов может не работать" : "Целостность памяти включена");
            stateTb.Foreground = B(tone);
        });
    }

    private static T SetDockRight<T>(T element) where T : UIElement
    {
        DockPanel.SetDock(element, Dock.Right);
        return element;
    }
}
