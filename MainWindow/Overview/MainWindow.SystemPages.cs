// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Merno.Core;

namespace Merno;

public partial class MainWindow
{
    // ================================================================== ГЛАВНАЯ



    private static string Plural(int n, string one, string few, string many)
    {
        n = Math.Abs(n) % 100; int n1 = n % 10;
        if (n > 10 && n < 20) return many;
        if (n1 > 1 && n1 < 5) return few;
        return n1 == 1 ? one : many;
    }

    // ---------- полезные программы ----------
    private bool _wingetOk;
    private StackPanel? _searchBox;



    // ---------- системные компоненты ----------






    /// <summary>«Драйвер под игры»: рекомендуемый свежий; в расширенном режиме ещё старый 566.36 (Drivers.GameDrivers).</summary>








    private System.Windows.Documents.Adorner? _hintAdorner;
    private System.Windows.Threading.DispatcherTimer? _hintTimer;
    private bool _hintMouseHooked;

    /// <summary>Подсказка не висит вечно: уходит через N секунд или по любому щелчку в окне (кроме самой подсказки).
    /// Закрывать её кнопкой не нужно.</summary>
    private void StartHintTimer(int seconds)
    {
        _hintTimer ??= new System.Windows.Threading.DispatcherTimer();
        _hintTimer.Stop();
        _hintTimer.Interval = TimeSpan.FromSeconds(seconds);
        _hintTimer.Tick -= HintTimerTick; _hintTimer.Tick += HintTimerTick;
        _hintTimer.Start();
        if (!_hintMouseHooked)
        {
            _hintMouseHooked = true;
            PreviewMouseDown += (_, e) =>
            {
                if (FeatureHint.Visibility != Visibility.Visible) return;
                if (FeatureHint.IsMouseOver) return;   // щелчок по самой подсказке (её кнопкам) — пусть кнопки отработают
                ClearHint();   // щелчок не перехватываем — он идёт туда, куда нажали
            };
        }
    }
    private void HintTimerTick(object? s, EventArgs e) { _hintTimer?.Stop(); ClearHint(); }

    /// <summary>Убирает рамку и подсказку. Вызывается при переходе в другой раздел, закрытии и Esc.</summary>
    private void ClearHint()
    {
        try
        {
            if (_hintAdorner != null)
            {
                var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(_hintAdorner.AdornedElement);
                layer?.Remove(_hintAdorner);
            }
        }
        catch { }
        _hintAdorner = null;
        _hintTimer?.Stop();
        _pendingReminder = false;
        if (FeatureHint != null) FeatureHint.Visibility = Visibility.Collapsed;
        if (FeatureHintGo != null) FeatureHintGo.Visibility = Visibility.Collapsed;
    }

    private sealed class HintAdorner : System.Windows.Documents.Adorner
    {
        private readonly Pen _pen;
        private readonly Brush _glow;
        public HintAdorner(UIElement el, Brush accent) : base(el)
        {
            IsHitTestVisible = false;
            _pen = new Pen(accent, 2); _pen.Freeze();
            var c = accent is SolidColorBrush sb ? sb.Color : Colors.Teal;
            _glow = new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B)); _glow.Freeze();
            Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = c, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.9 };
        }
        protected override void OnRender(DrawingContext dc)
        {
            var r = new Rect(AdornedElement.RenderSize); r.Inflate(3, 3);
            dc.DrawRoundedRectangle(_glow, _pen, r, 8, 8);
        }
    }

    /// <summary>Подтверждение перед включением расширенного режима. true — пользователь согласился.</summary>
    private bool ConfirmAdvanced()
    {
        return MernoDialog(
            "В расширенном режиме появятся разделы:\n" +
            "• «Настройки Windows»: ручное изменение параметров системы и интерфейса.\n" +
            "• «Контекстное меню»: скрытие лишних пунктов в меню правой кнопки мыши.\n" +
            "• Расширенные вкладки драйверов (для опытных).\n\n" +
            "Большинство изменений можно вернуть в разделе «Откат изменений». Настройки, которые снижают защиту или удаляют встроенные приложения, отмечены отдельным предупреждением.",
            "Расширенный режим", "Включить", "Отмена", true);
    }

    /// <summary>Меню показано раскрытым (в узком окне оно сворачивается само, выбор пользователя не меняется).</summary>
    private bool _sideShown = true;
    private const double AutoCollapseBelow = 1000;

    private void AutoSide() => UpdateNavFit();
    private void ApplySide(bool open, bool animate) => UpdateNavFit();

    private void SetSide(bool open, bool save)
    {
        _settings.SideOpen = open;
        if (SetSideOpen.IsChecked != open) SetSideOpen.IsChecked = open;
        if (save) _settings.Save();
        UpdateNavFit();
    }

    private void SetAdvancedMode(bool on, bool save = true)
    {
        _settings.Advanced = on;
        if (SetAdvanced.IsChecked != on) SetAdvanced.IsChecked = on;
        if (!on && (NavTweaks.IsChecked == true || NavMenu.IsChecked == true)) NavHome.IsChecked = true;
        if (!on && (PageTweaks.Visibility == Visibility.Visible || PageMenu.Visibility == Visibility.Visible))
            ShowPage(PageHome);
        UpdateNavFit();
        if (save) _settings.Save();
    }

    private void StartTour(int startStep = 0)
    {
        _tourPendingAfterSplash = false;
        _tourStep = Math.Clamp(startStep, 0, TourSteps.Length - 1);
        _tourResultPhase = false;
        _tourWaitingForCheck = false;
        _tourCheckSawBusy = false;
        _tourSkipConfirming = false;
        TourSkipConfirm.Visibility = Visibility.Collapsed;
        TourFooter.Visibility = Visibility.Visible;
        TourWaitText.Visibility = Visibility.Collapsed;
        Tour.Visibility = Visibility.Visible;
        UpdateHomeTourResume();
        LayoutUpdated -= TourFollow;
        LayoutUpdated += TourFollow;
        EnsureTourWatchTimer();
        Dispatcher.BeginInvoke(new Action(ShowTourStep), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void EnsureTourWatchTimer()
    {
        if (_tourWatchTimer != null)
        {
            _tourWatchTimer.Start();
            return;
        }
        _tourWatchTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _tourWatchTimer.Tick += (_, _) => CheckTourActionCompletion();
        _tourWatchTimer.Start();
    }

    private void StopTourWatchTimer()
    {
        _tourWatchTimer?.Stop();
    }

    private FrameworkElement? FindRollbackSubNavButton()
    {
        if (HubSubNavList == null) return null;
        foreach (UIElement child in HubSubNavList.Children)
        {
            if (child is RadioButton rb && rb.Content is TextBlock tb && tb.Text == "Откат изменений")
                return rb;
        }
        return null;
    }

    private FrameworkElement TourActionTarget() => _tourStep switch
    {
        0 => BtnCheck,
        1 => HomeTabFirst,
        2 => HubApps,
        3 => HubTools,
        4 => NavSearch,
        5 => FindRollbackSubNavButton() ?? HubTools,
        _ => BtnCheck
    };

    private FrameworkElement TourResultTarget() => _tourStep switch
    {
        0 => CheckResults.Visibility == Visibility.Visible
            ? CheckResults
            : (FindName("HomeTipsInline") as FrameworkElement is { Visibility: Visibility.Visible } inline ? inline : HomeStateText),
        1 => FirstRunTopHost.ActualHeight > 10 ? FirstRunTopHost : PageFirstRun,
        2 => AppsList.ActualHeight > 10 ? AppsList : PageApps,
        3 => ToolList.ActualHeight > 10 ? ToolList : PageTools,
        4 => GlobalSearch,
        5 => BtnRollback,
        _ => PageHome
    };

    private FrameworkElement TourTarget() => _tourResultPhase ? TourResultTarget() : TourActionTarget();

    private void PrepareTourActionPage()
    {
        switch (_tourStep)
        {
            case 0:
            case 1:
                HomeTabOpt.IsChecked = true;
                NavHome.IsChecked = true;
                ShowPage(PageHome);
                PageHome.ScrollToTop();
                break;
            case 2:
            case 3:
            case 4:
                break;
            case 5:
                if (PageTools.Visibility != Visibility.Visible) ShowPage(PageTools);
                break;
        }
    }

    private int _tourToken;

    private void BringTourTargetIntoView()
    {
        try
        {
            var t = TourTarget();
            if (t.IsDescendantOf(SideBar) || t.IsDescendantOf(HubSubNav)) return;
            for (DependencyObject p = VisualTreeHelper.GetParent(t); p != null; p = VisualTreeHelper.GetParent(p))
            {
                if (p is not ScrollViewer sv) continue;
                var top = t.TransformToAncestor(sv).Transform(new Point(0, 0)).Y;
                if (top < 0 || top + Math.Min(t.ActualHeight, sv.ViewportHeight) > sv.ViewportHeight)
                    sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset + top - 12));
                break;
            }
        }
        catch { }
    }

    private Rect _tourLast;
    private bool _tourMovePending;
    private void TourFollow(object? sender, EventArgs e)
    {
        if (Tour.Visibility != Visibility.Visible || _tourMovePending || _tourStep < 0 || _tourStep >= TourSteps.Length) return;
        Rect now;
        try { var t = TourTarget(); now = t.TransformToVisual(Tour).TransformBounds(new Rect(0, 0, t.ActualWidth, t.ActualHeight)); }
        catch { return; }
        if (Math.Abs(now.X - _tourLast.X) < 1 && Math.Abs(now.Y - _tourLast.Y) < 1 && Math.Abs(now.Width - _tourLast.Width) < 1 && Math.Abs(now.Height - _tourLast.Height) < 1) return;
        _tourMovePending = true;
        Dispatcher.BeginInvoke(() => { _tourMovePending = false; if (Tour.Visibility == Visibility.Visible) ShowTour(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private async void ShowTourStep()
    {
        int token = ++_tourToken;
        _tourResultPhase = false;
        _tourWaitingForCheck = false;
        _tourCheckSawBusy = false;
        _tourSkipConfirming = false;
        TourSkipConfirm.Visibility = Visibility.Collapsed;
        TourFooter.Visibility = Visibility.Visible;
        TourNext.Visibility = Visibility.Collapsed;
        TourWaitText.Visibility = Visibility.Collapsed;

        PrepareTourActionPage();
        await Dispatcher.InvokeAsync(BringTourTargetIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
        if (token != _tourToken || Tour.Visibility != Visibility.Visible) return;
        await Task.Delay(180);
        if (token != _tourToken || Tour.Visibility != Visibility.Visible) return;
        ShowTour();
    }

    private void CheckTourActionCompletion()
    {
        if (Tour.Visibility != Visibility.Visible || _tourResultPhase || _tourSkipConfirming) return;
        switch (_tourStep)
        {
            case 0:
                if (!_tourWaitingForCheck)
                {
                    if (_busy)
                    {
                        _tourWaitingForCheck = true;
                        _tourCheckSawBusy = true;
                        TourWaitText.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    if (_busy) _tourCheckSawBusy = true;
                    else if (_tourCheckSawBusy) EnterTourResultPhase();
                }
                break;
            case 1:
                if (PageFirstRun.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
            case 2:
                if (PageApps.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
            case 3:
                if (PageTools.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
            case 4:
                if (PageSearch.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
            case 5:
                if (PageRollback.Visibility == Visibility.Visible) EnterTourResultPhase();
                break;
        }
    }

    private async void EnterTourResultPhase()
    {
        if (_tourResultPhase || Tour.Visibility != Visibility.Visible) return;
        int token = ++_tourToken;
        _tourResultPhase = true;
        _tourWaitingForCheck = false;
        TourWaitText.Visibility = Visibility.Collapsed;
        TourNext.Content = _tourStep == TourSteps.Length - 1 ? "Готово" : "Дальше";
        TourNext.Visibility = Visibility.Visible;
        TourNext.IsEnabled = true;

        await Task.Delay(260);
        if (token != _tourToken || Tour.Visibility != Visibility.Visible) return;
        await Dispatcher.InvokeAsync(BringTourTargetIntoView, System.Windows.Threading.DispatcherPriority.Loaded);
        if (token != _tourToken || Tour.Visibility != Visibility.Visible) return;
        ShowTour();
        TourNext.Focus();
    }

    private string CurrentTourBodyText()
    {
        var (_, actionText, resultText) = TourSteps[_tourStep];
        if (!_tourResultPhase) return actionText;
        if (_tourStep == 0)
        {
            int count = CheckResults.Visibility == Visibility.Visible
                ? Math.Max(0, CheckResults.Children.OfType<DockPanel>().Count() - 1)
                : 0;
            if (count == 0)
                count = AdvicePolicy.VisibleIssues(_settings, _ctx.S?.Issues ?? new()).Count();
            if (count > 0)
                return $"Нашли {count} {Plural(count, "совет", "совета", "советов")}. Ничего не изменилось без твоего согласия.";
            return "Среди доступных проверок проблем не обнаружено. Ничего не изменилось без твоего согласия.";
        }
        return resultText;
    }

    /// <summary>Darkens the window except the cutout over the current target, keeping clicks pass-through inside the hole.</summary>
    private void ShowTour()
    {
        if (_tourStep < 0 || _tourStep >= TourSteps.Length) return;
        var (title, _, _) = TourSteps[_tourStep];
        TourStep.Text = $"ШАГ {_tourStep + 1} ИЗ {TourSteps.Length}";
        TourTitle.Text = title;
        TourText.Text = CurrentTourBodyText();
        TourNext.Content = _tourStep == TourSteps.Length - 1 ? "Готово" : "Дальше";
        TourNext.Visibility = _tourResultPhase && !_tourSkipConfirming ? Visibility.Visible : Visibility.Collapsed;

        double trackW = TourTrack.ActualWidth > 0 ? TourTrack.ActualWidth : 180;
        double progress = (_tourStep + (_tourResultPhase ? 1.0 : 0.35)) / TourSteps.Length;
        double targetFill = Math.Max(8, Math.Min(trackW, trackW * progress));
        bool animateTour = _settings.SmoothAnimations && string.IsNullOrEmpty(ShotDir);
        if (animateTour && !double.IsNaN(TourFill.Width) && TourFill.Width > 0)
            TourFill.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(targetFill, TimeSpan.FromMilliseconds(220)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        else
            TourFill.Width = targetFill;

        UpdateLayout();
        double W = Tour.ActualWidth, H = Tour.ActualHeight;
        var t = TourTarget();
        Rect r;
        try { r = t.TransformToVisual(Tour).TransformBounds(new Rect(0, 0, t.ActualWidth, t.ActualHeight)); }
        catch { r = new Rect(W / 2, H / 2, 0, 0); }
        _tourLast = r;

        bool inTopBar = t != SideBar && t.IsDescendantOf(SideBar);
        bool inSubNav = HubSubNav.Visibility == Visibility.Visible && t != HubSubNav && t.IsDescendantOf(HubSubNav);
        Rect topRect = default, subRect = default;
        if (inTopBar)
        {
            topRect = SideBar.TransformToVisual(Tour).TransformBounds(new Rect(0, 0, SideBar.ActualWidth, SideBar.ActualHeight));
            r.Intersect(topRect);
            if (r.IsEmpty) r = topRect;
        }
        else if (inSubNav)
        {
            subRect = HubSubNav.TransformToVisual(Tour).TransformBounds(new Rect(0, 0, HubSubNav.ActualWidth, HubSubNav.ActualHeight));
            r.Intersect(subRect);
            if (r.IsEmpty) r = subRect;
        }
        r.Inflate(6, inTopBar ? 4 : 6);
        r.Intersect(new Rect(0, 0, W, H));
        if (r.IsEmpty) r = new Rect(W / 2, H / 2, 0, 0);

        TourShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, W, H)), new RectangleGeometry(r, 10, 10));
        bool hadRingPos = !double.IsNaN(Canvas.GetLeft(TourRing)) && !double.IsNaN(Canvas.GetTop(TourRing));
        if (animateTour && hadRingPos)
        {
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(220);
            TourRing.BeginAnimation(Canvas.LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(r.X, dur) { EasingFunction = ease });
            TourRing.BeginAnimation(Canvas.TopProperty, new System.Windows.Media.Animation.DoubleAnimation(r.Y, dur) { EasingFunction = ease });
            TourRing.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(r.Width, dur) { EasingFunction = ease });
            TourRing.BeginAnimation(HeightProperty, new System.Windows.Media.Animation.DoubleAnimation(r.Height, dur) { EasingFunction = ease });
        }
        else
        {
            TourRing.BeginAnimation(Canvas.LeftProperty, null);
            TourRing.BeginAnimation(Canvas.TopProperty, null);
            TourRing.BeginAnimation(WidthProperty, null);
            TourRing.BeginAnimation(HeightProperty, null);
            Canvas.SetLeft(TourRing, r.X); Canvas.SetTop(TourRing, r.Y); TourRing.Width = r.Width; TourRing.Height = r.Height;
        }

        const double cw = 380;
        TourCard.Measure(new Size(cw, double.PositiveInfinity));
        double ch = TourCard.DesiredSize.Height, x, y;
        TourArrow.Visibility = Visibility.Collapsed;
        if (inTopBar)
        {
            double cx = r.X + r.Width / 2;
            x = Math.Min(Math.Max(16, cx - cw / 2), W - cw - 16);
            y = Math.Min(topRect.Bottom + 18, H - ch - 16);
            TourArrow.Data = Geometry.Parse("M 0,10 L 9,0 L 18,10 Z");
            Canvas.SetLeft(TourArrow, Math.Min(Math.Max(cx - 9, x + 14), x + cw - 32));
            Canvas.SetTop(TourArrow, y - 9);
            TourArrow.Visibility = Visibility.Visible;
        }
        else if (inSubNav)
        {
            double cy = r.Y + r.Height / 2;
            x = subRect.Right + 18;
            y = Math.Min(Math.Max(16, cy - 40), H - ch - 16);
            TourArrow.Data = Geometry.Parse("M 10,0 L 0,9 L 10,18 Z");
            Canvas.SetLeft(TourArrow, x - 9);
            Canvas.SetTop(TourArrow, Math.Min(Math.Max(cy - 9, y + 14), y + ch - 32));
            TourArrow.Visibility = Visibility.Visible;
        }
        else if (r.Right + 24 + cw < W) { x = r.Right + 24; y = Math.Min(Math.Max(16, r.Y), H - ch - 16); }
        else if (r.Left - 24 - cw > 0) { x = r.Left - 24 - cw; y = Math.Min(Math.Max(16, r.Y), H - ch - 16); }
        else if (r.Bottom + 24 + ch < H) { x = Math.Min(Math.Max(16, r.Right - cw), W - cw - 16); y = r.Bottom + 24; }
        else if (r.Y - 24 - ch > 0) { x = Math.Min(Math.Max(16, r.Right - cw), W - cw - 16); y = r.Y - 24 - ch; }
        else { x = (W - cw) / 2; y = Math.Max(16, r.Y + Math.Min(120, r.Height / 3)); }
        bool hadCardPos = !double.IsNaN(Canvas.GetLeft(TourCard)) && !double.IsNaN(Canvas.GetTop(TourCard));
        if (animateTour && hadCardPos)
        {
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(220);
            TourCard.BeginAnimation(Canvas.LeftProperty, new System.Windows.Media.Animation.DoubleAnimation(x, dur) { EasingFunction = ease });
            TourCard.BeginAnimation(Canvas.TopProperty, new System.Windows.Media.Animation.DoubleAnimation(y, dur) { EasingFunction = ease });
            TourCard.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.75, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }
        else
        {
            TourCard.BeginAnimation(Canvas.LeftProperty, null);
            TourCard.BeginAnimation(Canvas.TopProperty, null);
            TourCard.BeginAnimation(OpacityProperty, null);
            Canvas.SetLeft(TourCard, x); Canvas.SetTop(TourCard, y);
        }
    }

    private void ShowTourSkipConfirm()
    {
        if (Tour.Visibility != Visibility.Visible) return;
        _tourSkipConfirming = true;
        int left = Math.Max(1, TourSteps.Length - _tourStep);
        int secs = Math.Max(15, left * 8);
        TourSkipConfirmText.Text = $"Осталось {left} {Plural(left, "шаг", "шага", "шагов")}, это ~{secs} секунд";
        TourFooter.Visibility = Visibility.Collapsed;
        TourSkipConfirm.Visibility = Visibility.Visible;
        ShowTour();
        TourResumeBtn.Focus();
    }

    private void HideTourSkipConfirm()
    {
        _tourSkipConfirming = false;
        TourSkipConfirm.Visibility = Visibility.Collapsed;
        TourFooter.Visibility = Visibility.Visible;
        ShowTour();
    }

    private void NextTour()
    {
        if (++_tourStep >= TourSteps.Length) EndTour(skipped: false);
        else ShowTourStep();
    }

    private void EndTour(bool skipped)
    {
        _tourToken++;
        _tourSkipConfirming = false;
        _tourWaitingForCheck = false;
        StopTourWatchTimer();
        LayoutUpdated -= TourFollow;
        Tour.Visibility = Visibility.Collapsed;

        _settings.Onboarded = true;
        if (skipped)
        {
            _settings.TourResumeStep = Math.Clamp(_tourStep, 0, TourSteps.Length - 1);
            _settings.TourResumeDismissed = false;
        }
        else
        {
            _settings.TourResumeStep = -1;
            _settings.TourResumeDismissed = false;
        }
        _settings.Save();

        var start = HomeStart();
        if (start == PageHome) HomeTabOpt.IsChecked = true;
        NavHome.IsChecked = true;
        ShowPage(start);
        UpdateHomeTourResume();
        HelpLine.Visibility = Visibility.Collapsed;
    }

    private void UpdateHomeTourResume()
    {
        if (FindName("HomeTourResume") is not Border host) return;
        bool show = _settings.TourResumeStep >= 0
                    && _settings.TourResumeStep < TourSteps.Length
                    && !_settings.TourResumeDismissed
                    && Tour.Visibility != Visibility.Visible;
        if (!show)
        {
            host.Visibility = Visibility.Collapsed;
            return;
        }

        int stepNum = _settings.TourResumeStep + 1;
        var row = new DockPanel { LastChildFill = true };
        var closeBtn = new Button
        {
            Content = "\uE711",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 11,
            Style = (Style)FindResource("Ghost"),
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Скрыть"
        };
        closeBtn.Click += (_, _) =>
        {
            _settings.TourResumeDismissed = true;
            _settings.Save();
            host.Visibility = Visibility.Collapsed;
        };
        DockPanel.SetDock(closeBtn, Dock.Right);
        row.Children.Add(closeBtn);

        var resumeBtn = new Button
        {
            Content = "Продолжить",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        int resumeStep = _settings.TourResumeStep;
        resumeBtn.Click += (_, _) => StartTour(resumeStep);
        DockPanel.SetDock(resumeBtn, Dock.Right);
        row.Children.Add(resumeBtn);

        row.Children.Add(new TextBlock
        {
            Text = $"Продолжить знакомство с Merno ({stepNum}/{TourSteps.Length})",
            FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = B("Text"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });

        host.Background = B("AccentSoft");
        host.BorderBrush = B("Accent");
        host.BorderThickness = new Thickness(1);
        host.CornerRadius = new CornerRadius(8);
        host.Padding = new Thickness(14, 9, 10, 9);
        host.Margin = new Thickness(0, 0, 0, 14);
        host.Child = row;
        host.Visibility = Visibility.Visible;
    }





    private static DependencyObject? ParentOf(DependencyObject el) =>
        el is Visual || el is System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(el)
            : el is FrameworkContentElement fce
                ? fce.Parent ?? LogicalTreeHelper.GetParent(el)
                : LogicalTreeHelper.GetParent(el);

    private static bool IsInside(DependencyObject? el, DependencyObject parent)
    {
        while (el != null)
        {
            if (el == parent) return true;
            el = ParentOf(el);
        }
        return false;
    }

    private static void AttachRowCheckboxToggle(FrameworkElement row, CheckBox cb)
    {
        void SyncCursor() => row.Cursor = cb.Visibility == Visibility.Visible && cb.IsEnabled
            ? System.Windows.Input.Cursors.Hand
            : null;
        SyncCursor();
        cb.IsEnabledChanged += (_, _) => SyncCursor();
        cb.IsVisibleChanged += (_, _) => SyncCursor();
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (cb.Visibility != Visibility.Visible || !cb.IsEnabled) return;
            for (var el = e.OriginalSource as DependencyObject; el != null && el != row; el = ParentOf(el))
            {
                if (el == cb || el is System.Windows.Controls.Primitives.ButtonBase or TextBox or ComboBox)
                    return;
            }
            cb.IsChecked = cb.IsChecked != true;
            e.Handled = true;
        };
    }

    // ================================================================== МОЙ КОМПЬЮТЕР
    private bool _sysHeroWired;
    private int _sysHeroCols;

    private void BuildSysHero(SysInfo s)
    {
        if (SysHeroCard == null || SysHeroGrid == null) return;
        if (!_sysHeroWired)
        {
            _sysHeroWired = true;
            SysHeroCard.SizeChanged += (_, e) => { if (e.WidthChanged) LayoutSysHero(); };
        }

        string cpu = System.Text.RegularExpressions.Regex.Replace(s.Cpu ?? "", @"\s+\d+-Core Processor|\(R\)|\(TM\)|CPU @.*$", "").Trim();
        if (string.IsNullOrEmpty(cpu)) cpu = "—";
        string cpuSub = s.Cores > 0
            ? $"{s.Cores} {Plural(s.Cores, "ядро", "ядра", "ядер")} · {s.Threads} {Plural(s.Threads, "поток", "потока", "потоков")}"
            : "";

        string gpu = string.IsNullOrWhiteSpace(s.Gpu) ? "Встроенная графика" : s.Gpu;
        if (gpu.Contains(" + ", StringComparison.Ordinal))
        {
            var gpus = gpu.Split(" + ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            gpu = gpus.FirstOrDefault(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                           || g.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase)
                                           || g.Contains("Arc ", StringComparison.OrdinalIgnoreCase)) ?? gpus[0];
        }
        string gpuSub = ShortDriver(s.GpuDriver) ?? (s.HasDGpu ? "дискретная" : "интегрированная");

        string ram = s.RamGB > 0
            ? $"{s.RamGB} ГБ" + (string.IsNullOrWhiteSpace(s.RamType) ? "" : $" {s.RamType}")
            : "—";
        var ramParts = new List<string>();
        if (s.RamSpeed > 0) ramParts.Add($"{s.RamSpeed} МГц");
        if (s.RamSticks > 0) ramParts.Add($"{s.RamSticks} {Plural(s.RamSticks, "планка", "планки", "планок")}");
        string ramSub = string.Join(" · ", ramParts);

        string os = System.Text.RegularExpressions.Regex.Replace(s.OS ?? "", @"\s*\(сборка.*\)", "").Trim();
        if (string.IsNullOrEmpty(os)) os = "Windows";
        var osParts = new List<string>();
        string diskTag = s.SysDisk != SysInfo.UnknownDisk ? $"{s.SysDisk} {s.SysBus}".Trim() : "";
        if (!string.IsNullOrEmpty(diskTag)) osParts.Add(diskTag);
        if (s.Build > 0) osParts.Add($"сборка {s.Build}");
        string osSub = string.Join(" · ", osParts);

        var pillars = new (string Glyph, string Label, string Value, string Sub, string? Tip)[]
        {
            ("\uE950", "ПРОЦЕССОР", cpu, cpuSub, string.IsNullOrWhiteSpace(s.Cpu) ? null : s.Cpu),
            ("\uE7F4", "ВИДЕОКАРТА", gpu, gpuSub, string.IsNullOrWhiteSpace(s.Gpu) ? null : s.Gpu),
            ("\uE964", "ПАМЯТЬ", ram, ramSub, string.IsNullOrWhiteSpace(s.RamModels) ? null : s.RamModels),
            ("\uE770", "СИСТЕМА", os, osSub, string.IsNullOrWhiteSpace(s.OS) ? null : s.OS),
        };

        SysHeroGrid.Children.Clear();
        foreach (var (glyph, label, value, sub, tip) in pillars)
        {
            var cell = new Border
            {
                BorderBrush = B("Line"),
                Padding = new Thickness(16, 13, 16, 13),
                SnapsToDevicePixels = true,
                ToolTip = tip
            };
            var st = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            head.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                Foreground = B("Accent"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            head.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            });
            st.Children.Add(head);
            st.Children.Add(new TextBlock
            {
                Text = value,
                FontFamily = (FontFamily)FindResource("Display"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(sub))
            {
                st.Children.Add(new TextBlock
                {
                    Text = sub,
                    FontSize = 12,
                    Foreground = B("Sub"),
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            cell.Child = st;
            SysHeroGrid.Children.Add(cell);
        }

        SysHeroCard.Visibility = Visibility.Visible;
        _sysHeroCols = 0;
        LayoutSysHero();
    }

    private void LayoutSysHero()
    {
        if (SysHeroGrid == null || SysHeroGrid.Children.Count != 4) return;
        double w = SysHeroCard.ActualWidth;
        int cols = w > 0 && w < 680 ? 2 : 4;
        if (_sysHeroCols == cols) return;
        _sysHeroCols = cols;

        SysHeroGrid.ColumnDefinitions.Clear();
        SysHeroGrid.RowDefinitions.Clear();
        for (int c = 0; c < cols; c++)
            SysHeroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = cols == 4 ? 1 : 2;
        for (int r = 0; r < rows; r++)
            SysHeroGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int idx = 0; idx < 4; idx++)
        {
            if (SysHeroGrid.Children[idx] is not Border cell) continue;
            int r = idx / cols, c = idx % cols;
            Grid.SetRow(cell, r);
            Grid.SetColumn(cell, c);
            cell.BorderThickness = new Thickness(c > 0 ? 1 : 0, r > 0 ? 1 : 0, 0, 0);
        }
    }

    private bool _sysSplitWired;
    private int _sysSplitCols;

    private void LayoutSysSplit()
    {
        if (SysCards == null || SysLeftCol == null || SysRightCol == null) return;
        double w = SysCards.ActualWidth;
        int cols = w > 0 && w < 820 ? 1 : 2;
        if (_sysSplitCols == cols) return;
        _sysSplitCols = cols;

        SysCards.ColumnDefinitions.Clear();
        SysCards.RowDefinitions.Clear();
        if (cols == 2)
        {
            SysCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SysCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            SysCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SysCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(SysLeftCol, 0); Grid.SetColumn(SysLeftCol, 0);
            Grid.SetRow(SysRightCol, 0); Grid.SetColumn(SysRightCol, 2);
        }
        else
        {
            SysCards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            SysCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            SysCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(SysLeftCol, 0); Grid.SetColumn(SysLeftCol, 0);
            Grid.SetRow(SysRightCol, 1); Grid.SetColumn(SysRightCol, 0);
        }
    }

    private void BuildSystem()
    {
        var s = _ctx.S; if (s == null) return;
        _systemBuilt = true;
        if (!_sysSplitWired && SysCards != null)
        {
            _sysSplitWired = true;
            SysCards.SizeChanged += (_, e) => { if (e.WidthChanged) LayoutSysSplit(); };
        }
        BuildSysHero(s);
        SysIssues.Children.Clear(); SysColL.Children.Clear(); SysColR.Children.Clear();

        var visibleIssues = AdvicePolicy.VisibleIssues(_settings, s.Issues).ToList();
        var realIssues = visibleIssues.Where(i => i.Severity > 0).ToList();
        if (SysHealthDot != null && SysHealthText != null)
        {
            if (realIssues.Count == 0)
            {
                SysHealthDot.Fill = B("Ok");
                SysHealthText.Text = "Проблем с железом не найдено";
            }
            else
            {
                int maxSev = realIssues.Max(i => i.Severity);
                SysHealthDot.Fill = maxSev >= 2 ? B("Bad") : B("Warn");
                SysHealthText.Text = $"Найдено {realIssues.Count} {Plural(realIssues.Count, "замечание", "замечания", "замечаний")}";
            }
        }

        foreach (var i in realIssues)
        {
            if (SysIssues.Children.Count > 0)
                SysIssues.Children.Add(new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 10, 0, 10), SnapsToDevicePixels = true });
            var color = i.Severity == 2 ? B("Bad") : i.Severity == 1 ? B("Warn") : B("Ok");
            var dp = new DockPanel();
            var ic = new TextBlock { Text = i.Severity == 0 ? "\uE73E" : "\uE7BA", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14, Foreground = color, Width = 22, Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(ic, Dock.Left);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = i.Text, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(i.Advice))
                sp.Children.Add(new TextBlock { Text = i.Advice, Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 3, 0, 0) });
            dp.Children.Add(ic); dp.Children.Add(sp);
            SysIssues.Children.Add(dp);
        }
        SysIssuesEmpty.Visibility = realIssues.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SysIssuesCard != null)
            SysIssuesCard.Visibility = realIssues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        int sectionIndex = 0;
        void Section(string glyph, string title, params (string k, string v)[] rows)
        {
            var validRows = rows.Where(r => !string.IsNullOrWhiteSpace(r.v)).ToArray();
            if (validRows.Length == 0) return;

            var wrap = new Border
            {
                BorderBrush = B("Line"),
                BorderThickness = sectionIndex++ > 0 ? new Thickness(0, 1, 0, 0) : new Thickness(0),
                Padding = new Thickness(16, 12, 14, 12),
                SnapsToDevicePixels = true
            };
            var sp = new StackPanel();
            var hd = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var hdIc = new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                Foreground = B("Accent"),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(hdIc, Dock.Left);
            hd.Children.Add(hdIc);

            string secText = title + "\n" + string.Join("\n", validRows.Select(r => $"{r.k}: {(IsSecret(r.k) ? MaskSecret(r.v) : r.v.Replace("\n", "; "))}"));
            var copyBtn = new Button
            {
                Content = "\uE8C8",
                FontFamily = (FontFamily)FindResource("Icons"),
                Style = (Style)FindResource("GhostCompact"),
                ToolTip = $"Скопировать «{title}»",
                VerticalAlignment = VerticalAlignment.Center
            };
            copyBtn.Click += (_, _) => CopyText(secText);
            DockPanel.SetDock(copyBtn, Dock.Right);
            hd.Children.Add(copyBtn);
            hd.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            sp.Children.Add(hd);

            foreach (var (k, v) in validRows)
            {
                var g = new Grid { Margin = new Thickness(0, 0, 0, 5), Background = Brushes.Transparent, ToolTip = "Щёлкните правой кнопкой мыши, чтобы скопировать" };
                var cm = new ContextMenu();
                var miOne = new MenuItem { Header = $"Скопировать «{k}»" }; string val = v; miOne.Click += (_, _) => CopyText(val);
                var miAll = new MenuItem { Header = $"Скопировать раздел «{title}»" }; miAll.Click += (_, _) => CopyText(secText);
                cm.Items.Add(miOne); cm.Items.Add(miAll); g.ContextMenu = cm;
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var kt = new TextBlock { Text = k, FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(0, 1, 8, 0) };
                var vt = new TextBlock { Text = v, FontSize = 13, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(vt, 1);
                g.Children.Add(kt); g.Children.Add(vt);
                if (IsSecret(k))
                {
                    vt.Text = MaskSecret(v);
                    if (ShotDir == null)
                    {
                        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var show = new Button { Content = "Показать", Style = (Style)FindResource("Link"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, FontSize = 12 };
                        bool open = false;
                        show.Click += (_, _) => { open = !open; vt.Text = open ? val : MaskSecret(val); show.Content = open ? "Скрыть" : "Показать"; };
                        Grid.SetColumn(show, 2);
                        g.Children.Add(show);
                    }
                }
                sp.Children.Add(g);
            }
            wrap.Child = sp;
            SysColL.Children.Add(wrap);
        }

        Section("\uE950", "Процессор", ("Модель", s.Cpu), ("Ядра", $"{s.Cores} {Plural(s.Cores, "ядро", "ядра", "ядер")}, {s.Threads} {Plural(s.Threads, "поток", "потока", "потоков")}"));
        Section("\uE7F4", "Видеокарта и экран", ("Видеокарта", s.Gpu), ("Драйвер", s.GpuDriver), ("Экран", s.Screens));
        Section("\uE964", "Оперативная память", ("Объём", $"{s.RamGB} ГБ"), ("Планок", s.RamSticks.ToString()), ("Тип", s.RamType), ("Частота", s.RamSpeed > 0 ? $"{s.RamSpeed} МГц" + (s.RamMaxSpeed > s.RamSpeed ? $" (можно до {s.RamMaxSpeed} МГц)" : "") : "?"),
             ("Модель", s.RamModels));
        Section("\uEDA2", "Диски", ("Устройства", s.Disks.Replace("; ", "\n")), ("Место", s.Volumes.Replace("; ", "\n")), ("Системный", $"{s.SysDisk} {s.SysBus}"));
        Section("\uE770", "Windows", ("Версия", System.Text.RegularExpressions.Regex.Replace(s.OS ?? "", @"\s*\(сборка.*\)", "").Trim()), ("Редакция", s.Edition), ("Установлена", s.InstallDate == DateTime.MinValue ? "?" : s.InstallDate.ToString("dd.MM.yyyy")),
             ("Питание", s.PowerPlan), ("Компьютер", (s.Laptop ? "Ноутбук" : "Настольный компьютер") + (s.IsVM ? ", виртуальная машина" : "")));
        Section("\uE72E", "Безопасность и плата", ("VBS", s.Vbs), ("Целостность", s.Hvci), ("Secure Boot", s.SecureBoot), ("TPM", s.Tpm), ("Плата", s.Board), ("BIOS", s.Bios));
        if (s.Nics.Count > 0)
            Section("\uE968", "Сеть", s.Nics.SelectMany(n => new[] { ("Адаптер", n.Name), ("MAC-адрес", n.Mac), ("IP в сети", n.Ip) }).ToArray());

        _sysSplitCols = 0;
        LayoutSysSplit();
    }

    private FrameworkElement HomeStart() => PageHome;   // «Настройка Windows» теперь внутри «Главной»

    /// <summary>Что в «Моём компьютере» скрыто по умолчанию (кнопка «Показать»).</summary>
    private static bool IsSecret(string key) => key is "MAC-адрес";

    /// <summary>«A4-5E-60-12-3A-7F» → «••-••-••-••-3A-7F»: видно, какой адаптер, но не весь адрес.</summary>
    internal static string MaskSecret(string v)
    {
        if (string.IsNullOrEmpty(v)) return v;
        var parts = v.Split('-', ':');
        if (parts.Length >= 4) return string.Join("-", parts.Select((p, i) => i < parts.Length - 2 ? "••" : p));
        return v.Length <= 4 ? new string('•', v.Length) : new string('•', v.Length - 4) + v[^4..];
    }

    private void CopyText(string text)
    {
        try { Clipboard.SetText(text); SetStatus("Скопировано"); }
        catch (Exception ex) { Log.Warn("Буфер обмена: " + ex.Message); SetStatus("Не получилось скопировать. Попробуй ещё раз."); }
    }

    // ================================================================== ИНСТРУМЕНТЫ
    private void BuildTools()
    {
        // Compact tile: icon left, title + 1-line description, arrow right; full description goes to ToolTip.
        // confirm — подробно, что сделает инструмент: перед запуском всегда спрашиваем «Запустить / Отмена»,
        // чтобы случайное нажатие на плитку ничего не начинало.
        int insertAt = 0;
        void Tool(string glyph, string title, string desc, string btn, Func<Task> act, string? confirm = null, bool warn = false, string? iconSpec = null, string? tip = null)
        {
            string cleanDesc = Typo.Nbsp(desc) ?? desc;
            string cleanTip = Typo.Nbsp(tip ?? desc) ?? (tip ?? desc);
            var content = BuildCompactTileContent(glyph, title, cleanDesc, showArrow: true, iconSpec: iconSpec);
            var tile = new Button
            {
                Style = (Style)FindResource("CompactTile"),
                Content = content,
                Margin = new Thickness(0, 0, 10, 10),
                ToolTip = cleanTip
            };
            tile.Click += (_, _) => EnqueueOrRun(title, TaskQueue.WithConfirmation(
                () => confirm == null || MernoDialog(Typo.Nbsp(confirm) ?? confirm, title, btn, "Отмена", safe: warn),
                act), $"tool:{title}");
            _actionButtons.Add(tile);
            ToolList.Children.Insert(insertAt++, tile);
        }
        Tool("", "Проверить и починить Windows", "Ошибки Windows · обычно 10–30 мин", "Запустить",
             async () =>
             {
                 (bool Ok, string Message) res = (false, "");
                 bool ran = await Busy("Проверка системных файлов… обычно от 10 до 30 минут", () => res = Tools.Repair());
                 if (!ran) return;
                 if (!res.Ok) { Warn(res.Message); SetStatus(res.Message); }
                 else SetStatus(res.Message);
             },
             "Что сделает Merno:\n" +
             "1. Проверит образ Windows и скачает с серверов Microsoft исправные копии повреждённых файлов. Нужен интернет.\n" +
             "2. Проверит системные файлы и заменит испорченные.\n\n" +
             "Обычно занимает от 10 до 30 минут, ПК можно пользоваться, но возможны замедления. Твои файлы, программы и настройки не трогаются. После окончания лучше перезагрузить ПК.\n\n" +
             "Когда помогает: Windows выдаёт ошибки, вылетают встроенные программы, не открываются «Параметры» или «Пуск».",
             iconSpec: "imageres.dll,-1022",
             tip: "Помогает при ошибках и сбоях Windows. Обычно занимает от 10 до 30 минут.");
        Tool("", "Починить интернет", "Сброс сети · нужна перезагрузка", "Сбросить",
             () => Busy("Сброс сетевых настроек…", Tools.NetReset),
             "Что сделает Merno:\n" +
             "1. Очистит сохранённые адреса сайтов. Это может помочь, если сайт переехал, а компьютер «помнит» старый адрес.\n" +
             "2. Сбросит сетевые настройки Windows. Это может помочь, если их изменила программа или вирус.\n\n" +
             "После этого нужно перезагрузить компьютер. До перезагрузки интернет может не работать.\n\n" +
             "Учтите: VPN, прокси и вручную прописанные сетевые адреса могут сброситься. Их придётся настроить заново. Пароль от Wi-Fi останется.", warn: true,
             iconSpec: "ncpa.cpl,0",
             tip: "Помогает, если интернет есть, а сайты не открываются. Нужна перезагрузка. VPN и прокси, возможно, придётся настроить заново.");
        Tool("", "Создать точку восстановления", "Сохранить текущее состояние системы", "Создать",
             () => Busy("Создаю точку восстановления…", () => Backup.CreateRestorePoint()),
             "Что сделает Merno:\n" +
             "Попросит Windows запомнить текущее состояние системы: настройки, драйверы и системные файлы.\n\n" +
             "Если потом что-то сломается, Windows можно вернуть к этому моменту («Откат изменений» → «Восстановление системы»). Твои документы, фото и игры точка не сохраняет и при откате не трогает.\n\n" +
             "Займёт около минуты. Если защита системы выключена, программа включит её для системного диска.",
             iconSpec: "rstrui.exe,0",
             tip: "Если что-то сломается, сможешь вернуть системные файлы и настройки к этому моменту.");
        bool inSafe = GetSystemMetrics(67 /* SM_CLEANBOOT */) != 0;
        Tool("", inSafe ? "Вернуться в обычную Windows" : "Перезагрузить в безопасный режим",
             inSafe ? "Вернуть обычный запуск Windows"
                    : "Запуск только с базовыми службами", "Перезагрузить",
             () => inSafe
                 ? Busy("Готовлю перезагрузку…", () => Tools.SafeMode(false))
                 : EnterSafeModeWithUpdateCheckAsync(),
             inSafe
                 ? "Что сделает Merno:\n• Уберёт отметку «запускаться в безопасном режиме» и перезагрузит компьютер в обычную Windows.\n\nСохрани открытые файлы. Компьютер перезагрузится."
                 : "Что сделает Merno:\n" +
                   "1. Попросит Windows один раз запуститься в безопасном режиме только с самыми нужными драйверами и службами.\n" +
                   "2. Перезагрузит компьютер.\n\n" +
                   "Сохрани открытые файлы. В безопасном режиме не будет интернета, звука и обычного разрешения экрана. Это нормально.\n\n" +
                   "Это только на один раз: следующая перезагрузка будет уже в обычную Windows.\n\nЕсли включён BitLocker или шифрование устройства, заранее сохрани ключ восстановления. Windows может запросить его при загрузке.", warn: true,
             iconSpec: "msconfig.exe,0",
             tip: inSafe
                 ? "Сейчас Windows в безопасном режиме. Merno вернёт обычный запуск и перезагрузит компьютер."
                 : "Windows запустится только с базовыми драйверами и службами. Удобно, чтобы удалить драйвер видеокарты или проблемную программу.");
        Tool("", "Отчёт о компьютере", "Сведения о ПК в файле на рабочем столе", "Сохранить",
             () => Busy("Сохраняю отчёт…", () =>
             {
                 _lastReport = Report.Write(_ctx.S ?? SysInfo.Collect(), null, 0);
                 if (_lastReport != null) Sh.Open(_lastReport);
                 else SetStatus("Отчёт не сохранён. Проверь, доступен ли рабочий стол и запущен ли Проводник.");
             }),
             "Что сделает Merno:\n" +
             "1. Сохранит на рабочий стол текстовый файл со сведениями о компьютере: процессор, видеокарта, память, диски, версии Windows и драйверов, результаты проверок.\n" +
             "2. Откроет его, чтобы ты сразу увидел, что внутри.\n\n" +
             "В Windows ничего не меняется. Файл можно показать тому, кто помогает, или приложить к сообщению в Telegram («Связаться с нами»).",
             iconSpec: "msinfo32.exe,0",
             tip: "Сохранит файл со сведениями о компьютере на рабочем столе. Удобно показать тому, кто помогает.");
    }

    private Task EnterSafeModeWithUpdateCheckAsync()
    {
        if (WinUpdate.RebootPending())
        {
            var choice = AskSafeModePendingUpdates();
            if (choice == 0) return Task.CompletedTask;
            if (choice == 1)
            {
                return Busy("Ставлю обновления на паузу и готовлю перезагрузку…", () =>
                {
                    var (paused, err) = SafeBoot.PauseUpdatesForOneDay();
                    if (!paused) Log.Warn("Пауза обновлений: " + (err ?? "ошибка"));
                    Tools.SafeMode(true);
                });
            }
        }
        return Busy("Готовлю перезагрузку…", () => Tools.SafeMode(true));
    }

    /// <summary>0 = Отмена, 1 = Пауза на 1 день и перезагрузить, 2 = Перезагрузить без паузы.</summary>
    private int AskSafeModePendingUpdates()
    {
        int result = 0;
        var root = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };
        root.Children.Add(new TextBlock
        {
            Text = "Есть ожидающие обновления Windows",
            Style = (Style)FindResource("H2"),
            FontSize = 18
        });
        root.Children.Add(new TextBlock
        {
            Text = "Windows ждёт перезагрузку для установки обновлений. Если сейчас зайти в безопасный режим, перезагрузка может затянуться или откатить обновления.\n\n" +
                   "Можно поставить обновления на паузу на минимальный срок (1 день) и перезагрузиться сразу.",
            FontSize = 13.5,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 16)
        });
        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", Style = (Style)FindResource("Ghost"), Padding = new Thickness(12, 7, 12, 7), IsCancel = true };
        var skip = new Button { Content = "Без паузы", Style = (Style)FindResource("ActionNeutral"), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(8, 0, 0, 0) };
        var pause = new Button { Content = "Пауза на 1 день и перезагрузить", Style = (Style)FindResource("Primary"), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0) };
        btns.Children.Add(cancel);
        btns.Children.Add(skip);
        btns.Children.Add(pause);
        root.Children.Add(btns);

        var win = new Window
        {
            Title = "Ожидающие обновления Windows",
            Owner = this,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = B("Bg"),
            Foreground = B("Text"),
            FontFamily = FontFamily,
            ShowInTaskbar = false,
            Content = root
        };
        win.SourceInitialized += (_, _) => DarkTitleBar(win);
        pause.Click += (_, _) => { result = 1; win.Close(); };
        skip.Click += (_, _) => { result = 2; win.Close(); };
        win.ShowDialog();
        return result;
    }

    // ================================================================== ОТКАТ
    private int _backupGeneration;
    private async void BuildBackups()
    {
        int generation = ++_backupGeneration;
        BakList.Items.Clear();
        List<(string File, BackupData Data)> list;
        try { list = await Task.Run(Backup.List); }
        catch (Exception ex) { Log.Warn("Не удалось прочитать копии отката: " + ex.Message); return; }
        if (generation != _backupGeneration) return;
        // кнопке «Вернуть как было» нечего возвращать, пока записей нет (SetOwn: иначе конец любой операции включит её снова)
        SetOwn(BtnRollback, list.Count > 0);
        if (list.Count == 0)
        {
            BakList.Items.Add(new ListBoxItem { Content = new TextBlock
            {
                Text = "Пока нет сохранённых изменений. Перед каждым изменением настроек Merno сохраняет копию, и она появится здесь.",
                Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap
            }, IsEnabled = false });
            return;
        }
        var names = _tweaks.ToDictionary(t => t.Id, t => t.Name);
        foreach (var (file, d) in list)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = d.Date.ToString("dd MMMM yyyy, HH:mm"), FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text") });
            var what = d.Tweaks.Distinct().Select(id => names.TryGetValue(id, out var n) ? n : id).ToList();
            string sum = d.Title != null ? d.Title : what.Count > 0
                ? $"{what.Count} {Plural(what.Count, "настройка", "настройки", "настроек")}: " + string.Join(", ", what.Take(4)) + (what.Count > 4 ? " и др." : "")
                : d.Reg.Any(r => r.Path?.Contains("StartupApproved") == true) ? "Изменения автозагрузки" : $"Изменений: {d.Reg.Count}";
            var sumTb = new TextBlock { Text = sum, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = B("Sub"), Margin = new Thickness(0, 3, 0, 0), ToolTip = sum };
            sp.Children.Add(sumTb);
            BakList.Items.Add(new ListBoxItem { Content = sp, Tag = file });
        }
        BakList.SelectedIndex = 0;   // самая свежая запись выбрана сразу — кнопке «Вернуть как было» есть что вернуть
    }

    private async Task RollbackAsync()
    {
        if (_busy) return;
        if (BakList.SelectedItem is not ListBoxItem { Tag: string file }) { SetStatus("Выбери запись в списке"); return; }
        if (!Ask("Вернуть сохранённые настройки из выбранной записи?\n\nОчистку файлов и удаление приложений откат не отменяет.", "Откат изменений", MessageBoxImage.Question, "Вернуть как было")) return;
        if (!await Busy("Возвращаю как было…", () => Backup.Rollback(file))) return;
        BuildBackups();
        await BuildTweaksAsync();
        if (_tweakCoordinator.IsDisposed) return;
        BuildStartup();
        AskReboot();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        if (!_themeSwap) Diag.ExitStep("окно закрыто");
        try { _windowCts.Cancel(); } catch { }
        _windowCts.Dispose();
        _tweakCoordinator.Dispose();
        CancelCleanBackgroundScans();
        StopTipTimer();
        StopTourWatchTimer();
        LayoutUpdated -= TourFollow;
        ClearHint();
        _cleanTotalTimer?.Stop();
        _statusTimer?.Stop();
        _tourResizeTimer?.Stop();
        _navFitTimer?.Stop();
        _globalSearchDebounce?.Stop();
        _startSearchDebounce?.Stop();
        _quickSearchDebounce?.Stop();
        _featureHighlightTimer?.Stop();
        _titleHighlightTimer?.Stop();
        _wnHighlightTimer?.Stop();
        var appsSearchCts = _appsSearchDebounceCts;
        _appsSearchDebounceCts = null;
        if (appsSearchCts != null) { try { appsSearchCts.Cancel(); } catch { } appsSearchCts.Dispose(); }
        var frSearchCts = _frWingetDebounceCts;
        _frWingetDebounceCts = null;
        if (frSearchCts != null) { try { frSearchCts.Cancel(); } catch { } frSearchCts.Dispose(); }
        _spin?.Stop();
        _pulse?.Stop();
        Log.Written -= OnLog;
        Apps.Progress -= OnAppProgress;   // после смены темы окно закрывается, а программа работает дальше — не держим старое окно
        DisposeTray();   // MainWindow.Tray.cs
        if (!_themeSwap) Diag.ExitStep("значок в трее убран");
        base.OnClosed(e);
    }

    // ================================================================== ИНСТРУКЦИЯ
    // Страница «Частые вопросы»: «Как начать» → «Что есть в программе» → вопросы (FaqBox, BuildFaq) → «Если что-то пошло не так».
    // Справа «Разделы» — прокрутка к этим блокам.
    private void BuildHelp()
    {
        HelpStart.Children.Clear(); HelpSections.Children.Clear(); HelpPanel.Children.Clear(); HelpJump.Children.Clear();

        // Как начать — три шага; плитка с цифрой вместо значка
        var steps = new[]
        {
            ("Пройди «Мастер настройки»", "В разделе «Обзор» → «Мастер настройки»: оптимизация, внешний вид и очистка, компоненты и программы, драйверы и обновления. Ничего не меняется, пока не нажмёшь «Начать настройку»."),
            ("Перезагрузи компьютер", "Так все изменения вступят в силу."),
            ("Иногда нажимайте «Проверить»","Merno покажет, если появятся временные файлы, неиспользуемые пункты в автозагрузке или устаревший драйвер."),
        };
        for (int i = 0; i < steps.Length; i++)
        {
            var num = new TextBlock { Style = (Style)FindResource("IconGlyph"), Text = (i + 1).ToString(), FontFamily = (FontFamily)FindResource("Display"), FontWeight = FontWeights.SemiBold };
            HelpStart.Children.Add(HelpRow(num, steps[i].Item1, steps[i].Item2, i == 0 ? "Открыть" : null, i == 0 ? () => OpenFeature("PageFirstRun", null) : null));
        }

        // Что есть в программе — по 5 хабам и их вкладкам
        var secs = new (string Glyph, string Title, string Sub, string Page, string? Target)[]
        {
            ("", "Обзор: Главная", "Состояние компьютера, быстрая проверка, обновления и последние изменения.", "PageHome", null),
            ("", "Обзор: Мастер настройки", "Пошаговая настройка Windows: оптимизация, внешний вид и очистка, компоненты и программы, драйверы и обновления.", "PageFirstRun", null),
            ("", "Программы: Установить", "Поиск и каталог программ. Можно отметить несколько сразу.", "PageApps", "AppsList"),
            ("", "Программы: Обновления", "Проверка и обновление установленных программ через установщик.", "PageAppUpdates", null),
            ("", "Программы: Установленные и Приложения Windows", "Удаление установленных программ, встроенных приложений Windows и возврат многих из них через Microsoft Store.", "PageUninstall", null),
            ("", "Программы: Компоненты и DLL", "Библиотеки, которые часто нужны играм и программам: Visual C++, DirectX, .NET.", "PageRuntime", null),
            ("", "Диск: Очистка и тяжёлые папки", "Временные файлы, кэш, остатки программ, обслуживание диска и анализ больших папок. Личные файлы не трогает.", "PageClean", "CleanList"),
            ("", "Диск: Умный аудит", "Анализ дисков с нехваткой места, перенос крупных папок и файлов на HDD или в Корзину, локальные нейросети, защита автозагрузки и чистка PATH.", "PageSmartAudit", null),
            ("", "Система: Мой компьютер", "Процессор, память, видеокарта, диски, сеть, монитор и температура.", "Pc", null),
            ("", "Система: Автозагрузка", "Что запускается вместе с Windows. Меньше программ может ускорить загрузку.", "PageStartup", "StartList"),
            ("", "Система: Драйверы", "Сведения об устройствах и ссылки на страницы загрузки драйверов.", "PageDrivers", "DrvCardGpu"),
            ("", "Система: Обновления Windows", "Обновления системы и драйверов от Windows. Показывает состояние активации Windows.", "Windows", null),
            ("", "Система: Настройки Windows", "Для опытных: каждая настройка по отдельности. Нужен «Расширенный режим».", "PageTweaks", null),
            ("", "Система: Контекстное меню", "Для опытных: скрытие неиспользуемых пунктов меню правой кнопки мыши. Нужен «Расширенный режим».", "PageMenu", null),
            ("", "Инструменты: Обслуживание", "Быстрые действия и таймер выключения.", "PageTools", null),
            ("", "Инструменты: Быстрый доступ", "Окна Windows и твои программы, папки и сайты в одном месте.", "PageQuick", null),
            ("", "Инструменты: Откат изменений", "Вернуть сохранённые настройки и изменения, которые можно отменить.", "PageRollback", "BakList"),
            ("", "Инструменты: Журнал", "Подробная запись действий Merno по шагам.", "PageLog", null),
        };
        foreach (var s in secs)
        {
            var (pg, tg) = (s.Page, s.Target);
            var g = new TextBlock { Style = (Style)FindResource("IconGlyph"), Text = s.Glyph };
            HelpSections.Children.Add(HelpRow(g, s.Title, s.Sub, "Открыть", () => OpenFeature(pg, tg)));
        }

        // Если что-то пошло не так
        var fix = new (string Glyph, string Title, string Sub, string Page, string? Target)[]
        {
            ("", "Откат изменений", "Вернуть сохранённые настройки и изменения, которые можно отменить. Затем перезагрузи ПК.", "PageRollback", "BakList"),
            ("", "Восстановление системы", "Если Windows работает неправильно, можно вернуться к точке восстановления.", "PageRollback", "BtnSysRestore"),
            ("", "Журнал", "Подробная запись действий Merno по шагам.", "PageLog", null),
            ("", "Связаться с нами", "Ошибка, идея или вопрос. Напиши в Telegram или открой задачу на GitHub.", "PageContact", null),
        };
        foreach (var s in fix)
        {
            var (pg, tg) = (s.Page, s.Target);
            var g = new TextBlock { Style = (Style)FindResource("IconGlyph"), Text = s.Glyph };
            HelpPanel.Children.Add(HelpRow(g, s.Title, s.Sub, "Открыть", () => OpenFeature(pg, tg)));
        }

        BuildKeyboardHelp();

        foreach (var h in new[] { HelpStartHead, HelpFaqHead, HelpSecHead, HelpKeysHead, HelpHead })
            HelpJump.Children.Add(SideJump(h.Text, h, out _));
    }

    /// <summary>Строка-плашка страницы «Частые вопросы»: значок, название, пояснение и ссылка «Открыть →» справа.</summary>
    private Border HelpRow(TextBlock glyph, string title, string sub, string? link, Action? open)
    {
        var dp = new DockPanel();
        var tile = new Border { Style = (Style)FindResource("IconTile"), Child = glyph };
        DockPanel.SetDock(tile, Dock.Left);
        dp.Children.Add(tile);
        if (link != null)
        {
            var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(link + " →")) { Foreground = B("Accent"), TextDecorations = null };
            h.Click += (_, _) => open?.Invoke();
            var lt = new TextBlock(h) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0), FontSize = 13 };
            DockPanel.SetDock(lt, Dock.Right);
            dp.Children.Add(lt);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Style = (Style)FindResource("RowTitle"), Text = Typo.Nbsp(title) });
        text.Children.Add(new TextBlock { Style = (Style)FindResource("RowSub"), Text = Typo.Nbsp(sub) });
        dp.Children.Add(text);
        return new Border { Style = (Style)FindResource("RowStatic"), Child = dp };
    }
}
