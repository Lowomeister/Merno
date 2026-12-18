// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Merno;

/// <summary>
/// ProgressBar для живой строки состояния: плавно доводит значение анимацией и,
/// пока задача идёт, пускает по заливке мягкий блик.
/// </summary>
public sealed class StatusProgressBar : ProgressBar
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(StatusProgressBar),
        new PropertyMetadata(false, OnIsActiveChanged));

    private FrameworkElement? _sheen;
    private TranslateTransform? _sheenTransform;

    public StatusProgressBar()
    {
        Loaded += (_, _) => UpdateSheen();
        Unloaded += (_, _) => StopSheen();
    }

    /// <summary>Идёт ли сейчас задача. Включает бегущий блик по заполненной части полосы.</summary>
    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    /// <summary>
    /// Плавно перейти к значению (в единицах Minimum…Maximum). Повторный вызов
    /// стартует с текущего кадра анимации, поэтому полоса не дёргается назад.
    /// </summary>
    public void GoTo(double value, bool animate = true)
    {
        double target = Math.Clamp(value, Minimum, Maximum);
        double from = Value;
        if (double.IsNaN(from) || double.IsInfinity(from)) from = Minimum;
        from = Math.Clamp(from, Minimum, Maximum);

        BeginAnimation(ValueProperty, null);
        Value = from;
        double delta = Math.Abs(target - from);
        if (!animate || !IsLoaded || delta < 0.01)
        {
            Value = target;
            return;
        }

        // Маленькие шаги догоняем быстро, заметные — мягко, но не дольше секунды.
        double ms = Math.Clamp(380 + delta * 16, 380, 900);
        var animation = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        BeginAnimation(ValueProperty, animation);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _sheen = GetTemplateChild("PART_Sheen") as FrameworkElement;
        if (_sheen != null)
        {
            // Трансформ из XAML-шаблона может быть заморожен; для анимации нужен собственный экземпляр.
            _sheenTransform = new TranslateTransform(-96, 0);
            _sheen.RenderTransform = _sheenTransform;
        }
        UpdateSheen();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsIndeterminateProperty) UpdateSheen();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (Math.Abs(sizeInfo.NewSize.Width - sizeInfo.PreviousSize.Width) > 16) UpdateSheen();
    }

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((StatusProgressBar)d).UpdateSheen();

    private void StopSheen()
    {
        if (_sheen == null) return;
        _sheen.BeginAnimation(OpacityProperty, null);
        _sheen.Opacity = 0;
        if (_sheenTransform == null) return;
        _sheenTransform.BeginAnimation(TranslateTransform.XProperty, null);
        _sheenTransform.X = -96;
    }

    private void UpdateSheen()
    {
        if (_sheen == null) return;
        bool run = IsActive && !IsIndeterminate && IsLoaded;

        StopSheen();
        if (!run || _sheenTransform == null) { _sheen.Opacity = run ? 1 : 0; return; }
        _sheen.Opacity = 1;

        double travel = Math.Max(220, ActualWidth + 196);
        var glide = new DoubleAnimation(-96, travel, TimeSpan.FromSeconds(1.9))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        _sheenTransform.BeginAnimation(TranslateTransform.XProperty, glide);
    }
}
