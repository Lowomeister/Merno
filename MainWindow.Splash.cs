// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

/// <summary>
/// Live Moon-on-Water startup splash screen: uses the theme-recolored artwork (Assets/splash-moon.png)
/// with code-driven water ripples, breathing crescent moon glow, twinkling stars, a 500 ms minimum floor,
/// and an X-style expanding center-reveal exit. Automatically skipped in --shot mode.
/// </summary>
public partial class MainWindow
{
    private const int SplashSceneW = 1024;
    private const int SplashSceneH = 576;
    private const double SplashMoonCenterX = 511.5;
    private const double SplashMoonCenterY = 167.0;
    private const int SplashWaterTop = 438;
    private const int SplashWaterW = 512;
    private const int SplashWaterH = 69; // covers y = 438..576 at crisp 2x pixel scale
    private const double MinSplashDurationMs = 500.0;
    private const double SplashExitDurationMs = 400.0;
    private const int SplashWaterTickMs = 90; // ~11.1 FPS

    // Real star coordinates from Assets/splash-moon.png dark sky + twinkle timing
    private static readonly (double X, double Y, double Size, double PeriodSec, double DelayMs)[] SplashStarSpecs =
    {
        (896, 33, 3.6, 2.3, 120),
        (319, 88, 4.0, 1.9, 450),
        (750, 90, 4.2, 2.6, 50),
        (122, 127, 4.0, 2.1, 700),
        (289, 158, 3.4, 1.7, 300),
        (148, 186, 3.2, 2.5, 900),
        (800, 197, 3.6, 2.0, 560),
        (922, 220, 3.4, 2.4, 240),
    };

    private Grid? _splashRoot;
    private Grid? _splashSceneHost;
    private ScaleTransform? _splashSceneScale;
    private TranslateTransform? _splashSceneTranslate;
    private ScaleTransform? _splashRootScale;
    private EllipseGeometry? _splashExitHole;
    private Image? _splashWaterImg;
    private WriteableBitmap? _splashWaterBitmap;
    private byte[]? _splashWaterPixels;
    private DispatcherTimer? _splashWaterTimer;
    private DispatcherTimer? _splashDelayTimer;
    private Ellipse? _splashMoonGlow;
    private ScaleTransform? _splashMoonGlowScale;
    private Ellipse? _splashMoonCoreGlow;
    private List<Ellipse>? _splashStars;
    private StackPanel? _splashTitleRow;
    private TextBlock? _splashStatus;
    private TranslateTransform? _splashStatusTx;

    private Color _splashReflColor;
    private Color _splashAccentColor;
    private Color _splashRippleColor;
    private Color _splashRippleHiColor;
    private int _splashWaterPhase;
    private long _splashShownTimestamp;
    private bool _splashDismissRequested;
    private bool _splashExitStarted;
    private bool _splashClosedHooked;

    private void ShowStartupSplash()
    {
        if (ShotDir != null || _splashRoot != null || Content is not Grid rootGrid) return;

        _splashDismissRequested = false;
        _splashExitStarted = false;
        _splashWaterPhase = 0;
        _splashShownTimestamp = Stopwatch.GetTimestamp();

        if (!_splashClosedHooked)
        {
            _splashClosedHooked = true;
            Closed += (_, _) => CleanupSplash();
        }

        // Cache theme-mapped colors for water ripples, moon glow, and stars
        _splashAccentColor = GetThemeColor("AccentColor", "#5CB8A7");
        _splashReflColor = SplashPal("#D6ECE7");
        _splashRippleColor = SplashPal("#3E5654");
        _splashRippleHiColor = SplashPal("#5E7F7C");
        Color starColor = SplashPal("#E4F3EF");
        Color moonCoreColor = SplashMix(_splashAccentColor, Colors.White, 0.55);

        // 1024x576 scene host scaled uniformly from center so moon & water align at any window size
        _splashSceneScale = new ScaleTransform(1, 1);
        _splashSceneTranslate = new TranslateTransform(0, 0);
        var sceneTransforms = new TransformGroup();
        sceneTransforms.Children.Add(_splashSceneScale);
        sceneTransforms.Children.Add(_splashSceneTranslate);

        _splashSceneHost = new Grid
        {
            Width = SplashSceneW,
            Height = SplashSceneH,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = sceneTransforms,
            IsHitTestVisible = false
        };

        var artwork = LoadThemeSplashArtwork();
        if (artwork != null)
        {
            var bgImage = new Image
            {
                Source = artwork,
                Width = SplashSceneW,
                Height = SplashSceneH,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(bgImage, BitmapScalingMode.HighQuality);
            _splashSceneHost.Children.Add(bgImage);
        }

        // Animated overlay canvas in exact 1024x576 scene coordinates
        var fxCanvas = new Canvas
        {
            Width = SplashSceneW,
            Height = SplashSceneH,
            IsHitTestVisible = false
        };

        // 1) Shimmering horizontal water ripples over the bottom ~24% reflection band
        _splashWaterPixels = new byte[SplashWaterW * SplashWaterH * 4];
        _splashWaterBitmap = new WriteableBitmap(SplashWaterW, SplashWaterH, 96, 96, PixelFormats.Pbgra32, null);
        RenderSplashWaterFrame();
        _splashWaterImg = new Image
        {
            Source = _splashWaterBitmap,
            Width = SplashSceneW,
            Height = SplashSceneH - SplashWaterTop,
            Stretch = Stretch.Fill
        };
        RenderOptions.SetBitmapScalingMode(_splashWaterImg, BitmapScalingMode.NearestNeighbor);
        Canvas.SetLeft(_splashWaterImg, 0);
        Canvas.SetTop(_splashWaterImg, SplashWaterTop);
        fxCanvas.Children.Add(_splashWaterImg);

        // 2) Gentle breathing glow centered on the crescent moon
        _splashMoonGlowScale = new ScaleTransform(1, 1);
        var outerGlowBrush = new RadialGradientBrush
        {
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(72, _splashAccentColor.R, _splashAccentColor.G, _splashAccentColor.B), 0.0),
                new(Color.FromArgb(26, _splashAccentColor.R, _splashAccentColor.G, _splashAccentColor.B), 0.48),
                new(Color.FromArgb(0, _splashAccentColor.R, _splashAccentColor.G, _splashAccentColor.B), 1.0)
            }
        };
        outerGlowBrush.Freeze();

        const double outerGlowSize = 264;
        _splashMoonGlow = new Ellipse
        {
            Width = outerGlowSize,
            Height = outerGlowSize,
            Fill = outerGlowBrush,
            Opacity = 0.45,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _splashMoonGlowScale
        };
        Canvas.SetLeft(_splashMoonGlow, SplashMoonCenterX - outerGlowSize / 2);
        Canvas.SetTop(_splashMoonGlow, SplashMoonCenterY - outerGlowSize / 2);
        fxCanvas.Children.Add(_splashMoonGlow);

        var innerGlowBrush = new RadialGradientBrush
        {
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(56, moonCoreColor.R, moonCoreColor.G, moonCoreColor.B), 0.0),
                new(Color.FromArgb(0, moonCoreColor.R, moonCoreColor.G, moonCoreColor.B), 1.0)
            }
        };
        innerGlowBrush.Freeze();

        const double innerGlowSize = 112;
        _splashMoonCoreGlow = new Ellipse
        {
            Width = innerGlowSize,
            Height = innerGlowSize,
            Fill = innerGlowBrush,
            Opacity = 0.35
        };
        Canvas.SetLeft(_splashMoonCoreGlow, SplashMoonCenterX - innerGlowSize / 2);
        Canvas.SetTop(_splashMoonCoreGlow, SplashMoonCenterY - innerGlowSize / 2);
        fxCanvas.Children.Add(_splashMoonCoreGlow);

        // 3) 8 tiny stars softly twinkling in the dark sky
        var starBrush = new RadialGradientBrush
        {
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(230, starColor.R, starColor.G, starColor.B), 0.0),
                new(Color.FromArgb(90, starColor.R, starColor.G, starColor.B), 0.45),
                new(Color.FromArgb(0, starColor.R, starColor.G, starColor.B), 1.0)
            }
        };
        starBrush.Freeze();

        _splashStars = new List<Ellipse>(SplashStarSpecs.Length);
        foreach (var (sx, sy, size, _, _) in SplashStarSpecs)
        {
            var star = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = starBrush,
                Opacity = 0.25
            };
            Canvas.SetLeft(star, sx - size / 2);
            Canvas.SetTop(star, sy - size / 2);
            fxCanvas.Children.Add(star);
            _splashStars.Add(star);
        }

        _splashSceneHost.Children.Add(fxCanvas);

        // Foreground typography layer (stays crisp at native DPI, positioned cleanly below the moon & above the water)
        var overlayGrid = new Grid { IsHitTestVisible = false };
        overlayGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48, GridUnitType.Star) });
        overlayGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28, GridUnitType.Star) });
        overlayGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24, GridUnitType.Star) });

        var textShadow = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 12,
            ShadowDepth = 0,
            Opacity = 0.72
        };
        textShadow.Freeze();

        var titleTx = new TranslateTransform(0, 6);
        _splashTitleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = 0,
            RenderTransform = titleTx
        };
        _splashTitleRow.Children.Add(new TextBlock
        {
            Text = "Merno",
            FontFamily = (FontFamily)FindResource("Display"),
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            VerticalAlignment = VerticalAlignment.Center,
            Effect = textShadow
        });
        _splashTitleRow.Children.Add(new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(10, 3, 0, 0),
            Opacity = 0.92,
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            Child = new TextBlock
            {
                Text = App.Version,
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 11,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center
            }
        });

        _splashStatusTx = new TranslateTransform(0, 5);
        _splashStatus = new TextBlock
        {
            Text = "Подготовка Merno…",
            FontSize = 12.5,
            Foreground = B("Sub"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            Opacity = 0,
            RenderTransform = _splashStatusTx,
            Effect = textShadow
        };

        var brandingStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        brandingStack.Children.Add(_splashTitleRow);
        brandingStack.Children.Add(_splashStatus);
        Grid.SetRow(brandingStack, 1);
        overlayGrid.Children.Add(brandingStack);

        // Host inside a Canvas so WPF never applies a pre-transform layout clip at smaller window sizes
        var sceneViewport = new Canvas { IsHitTestVisible = false };
        sceneViewport.Children.Add(_splashSceneHost);

        _splashRootScale = new ScaleTransform(1, 1);
        _splashRoot = new Grid
        {
            Background = B("Bg"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ClipToBounds = true,
            IsHitTestVisible = true,
            Opacity = 1,
            RenderTransformOrigin = new Point(0.5, 0.30),
            RenderTransform = _splashRootScale
        };
        _splashRoot.Children.Add(sceneViewport);
        _splashRoot.Children.Add(overlayGrid);
        _splashRoot.SizeChanged += (_, e) => LayoutSplashScene(e.NewSize.Width, e.NewSize.Height);

        LayoutSplashScene(
            double.IsNaN(Width) || Width <= 0 ? 1100 : Width,
            double.IsNaN(Height) || Height <= 0 ? 700 : Height);

        Grid.SetRow(_splashRoot, 0);
        Grid.SetRowSpan(_splashRoot, Math.Max(1, rootGrid.RowDefinitions.Count));
        Panel.SetZIndex(_splashRoot, 9999);
        rootGrid.Children.Add(_splashRoot);

        // Start lightweight animations
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sineEase = new SineEase { EasingMode = EasingMode.EaseInOut };

        _splashTitleRow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = easeOut });
        titleTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = easeOut });

        _splashStatus.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.92, TimeSpan.FromMilliseconds(240)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = easeOut });
        _splashStatusTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = easeOut });

        var glowTime = TimeSpan.FromMilliseconds(2600);
        _splashMoonGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0.40, 0.92, glowTime)
        {
            EasingFunction = sineEase,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        });
        _splashMoonGlowScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.07, glowTime)
        {
            EasingFunction = sineEase,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        });
        _splashMoonGlowScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.07, glowTime)
        {
            EasingFunction = sineEase,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        });
        _splashMoonCoreGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0.30, 0.85, glowTime)
        {
            EasingFunction = sineEase,
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever
        });

        for (int i = 0; i < _splashStars.Count; i++)
        {
            var (_, _, _, periodSec, delayMs) = SplashStarSpecs[i];
            _splashStars[i].BeginAnimation(OpacityProperty, new DoubleAnimation(0.18, 0.90, TimeSpan.FromSeconds(periodSec))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = sineEase,
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });
        }

        _splashWaterTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(SplashWaterTickMs)
        };
        _splashWaterTimer.Tick += (_, _) =>
        {
            _splashWaterPhase = (_splashWaterPhase + 1) % 360;
            RenderSplashWaterFrame();
        };
        _splashWaterTimer.Start();
    }

    private void LayoutSplashScene(double width, double height)
    {
        if (_splashSceneScale == null || _splashSceneTranslate == null || width <= 0 || height <= 0) return;
        double scale = Math.Max(width / SplashSceneW, height / SplashSceneH);
        _splashSceneScale.ScaleX = scale;
        _splashSceneScale.ScaleY = scale;
        _splashSceneTranslate.X = width * 0.5 - SplashSceneW * 0.5;
        _splashSceneTranslate.Y = height * 0.5 - SplashSceneH * 0.5;
    }

    private void UpdateSplashStatus(string text)
    {
        if (_splashDismissRequested || _splashStatus == null || string.IsNullOrWhiteSpace(text)) return;
        _splashStatus.Text = text;
    }

    private void DismissStartupSplash()
    {
        if (_splashDismissRequested || _splashRoot == null) return;
        _splashDismissRequested = true;

        double elapsedMs = (Stopwatch.GetTimestamp() - _splashShownTimestamp) * 1000.0 / Stopwatch.Frequency;
        double remainingMs = Math.Max(0.0, MinSplashDurationMs - elapsedMs);

        if (remainingMs <= 12.0)
        {
            RunSplashExitAnimation();
            return;
        }

        _splashDelayTimer = new DispatcherTimer(DispatcherPriority.Send)
        {
            Interval = TimeSpan.FromMilliseconds(remainingMs)
        };
        _splashDelayTimer.Tick += (_, _) =>
        {
            _splashDelayTimer?.Stop();
            _splashDelayTimer = null;
            RunSplashExitAnimation();
        };
        _splashDelayTimer.Start();
    }

    private void RunSplashExitAnimation()
    {
        if (_splashExitStarted || _splashRoot == null) return;
        _splashExitStarted = true;

        var root = _splashRoot;
        root.IsHitTestVisible = false;

        double w = root.ActualWidth > 0 ? root.ActualWidth : (double.IsNaN(Width) || Width <= 0 ? 1100 : Width);
        double h = root.ActualHeight > 0 ? root.ActualHeight : (double.IsNaN(Height) || Height <= 0 ? 700 : Height);

        // Anchor the circular reveal right on the crescent moon's current screen position
        double scale = _splashSceneScale?.ScaleX ?? Math.Max(w / SplashSceneW, h / SplashSceneH);
        double cx = w * 0.5 + (SplashMoonCenterX - SplashSceneW * 0.5) * scale;
        double cy = h * 0.5 + (SplashMoonCenterY - SplashSceneH * 0.5) * scale;

        root.RenderTransformOrigin = new Point(Math.Clamp(cx / w, 0, 1), Math.Clamp(cy / h, 0, 1));

        double dx = Math.Max(cx, w - cx);
        double dy = Math.Max(cy, h - cy);
        double maxRadius = Math.Sqrt(dx * dx + dy * dy) + 16.0;

        var outerRect = new RectangleGeometry(new Rect(-200, -200, w + 400, h + 400));
        _splashExitHole = new EllipseGeometry(new Point(cx, cy), 0, 0);
        root.Clip = new CombinedGeometry(GeometryCombineMode.Exclude, outerRect, _splashExitHole);

        var revealEase = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var exitDur = TimeSpan.FromMilliseconds(SplashExitDurationMs);

        var rxAnim = new DoubleAnimation(0, maxRadius, exitDur) { EasingFunction = revealEase };
        var ryAnim = new DoubleAnimation(0, maxRadius, exitDur) { EasingFunction = revealEase };
        rxAnim.Completed += (_, _) => CleanupSplash();

        _splashExitHole.BeginAnimation(EllipseGeometry.RadiusXProperty, rxAnim);
        _splashExitHole.BeginAnimation(EllipseGeometry.RadiusYProperty, ryAnim);

        if (_splashRootScale != null)
        {
            var zoomEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            _splashRootScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 1.07, exitDur) { EasingFunction = zoomEase });
            _splashRootScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 1.07, exitDur) { EasingFunction = zoomEase });
        }

        // Feather outer edge opacity smoothly in the second half of the reveal
        root.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(200))
        {
            BeginTime = TimeSpan.FromMilliseconds(SplashExitDurationMs - 200),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        });
    }

    private void CleanupSplash()
    {
        _splashDelayTimer?.Stop();
        _splashDelayTimer = null;

        _splashWaterTimer?.Stop();
        _splashWaterTimer = null;

        _splashExitHole?.BeginAnimation(EllipseGeometry.RadiusXProperty, null);
        _splashExitHole?.BeginAnimation(EllipseGeometry.RadiusYProperty, null);

        _splashRootScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _splashRootScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);

        _splashMoonGlow?.BeginAnimation(OpacityProperty, null);
        _splashMoonGlowScale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _splashMoonGlowScale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _splashMoonCoreGlow?.BeginAnimation(OpacityProperty, null);

        _splashTitleRow?.BeginAnimation(OpacityProperty, null);
        _splashStatus?.BeginAnimation(OpacityProperty, null);
        _splashStatusTx?.BeginAnimation(TranslateTransform.YProperty, null);

        if (_splashStars != null)
        {
            foreach (var star in _splashStars) star.BeginAnimation(OpacityProperty, null);
            _splashStars.Clear();
            _splashStars = null;
        }

        if (_splashRoot != null)
        {
            _splashRoot.BeginAnimation(OpacityProperty, null);
            _splashRoot.Clip = null;
            _splashRoot.RenderTransform = null;
            if (Content is Grid host) host.Children.Remove(_splashRoot);
            _splashRoot = null;
        }

        _splashSceneHost = null;
        _splashSceneScale = null;
        _splashSceneTranslate = null;
        _splashRootScale = null;
        _splashExitHole = null;
        _splashWaterImg = null;
        _splashWaterBitmap = null;
        _splashWaterPixels = null;
        _splashMoonGlow = null;
        _splashMoonGlowScale = null;
        _splashMoonCoreGlow = null;
        _splashTitleRow = null;
        _splashStatus = null;
        _splashStatusTx = null;
    }

    // ---------------------------------------------------------------- theme artwork & ripples

    private Color GetThemeColor(string key, string fallbackHex) =>
        TryFindResource(key) is Color c ? c : SplashPal(fallbackHex);

    private Color SplashPal(string hex) => ActiveTheme.Map((Color)ColorConverter.ConvertFromString(hex));

    private static Color SplashMix(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));

    private BitmapSource? LoadThemeSplashArtwork()
    {
        try
        {
            var src = new BitmapImage(new Uri("pack://application:,,,/Assets/splash-moon.png"));
            src.Freeze();
            if (ActiveTheme.IsBase) return src;

            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            bgra.CopyPixels(px, stride, 0);

            var cache = new Dictionary<uint, Color>(256);
            var theme = ActiveTheme;

            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] == 0) continue;
                byte r = px[i + 2], g = px[i + 1], b = px[i];
                uint key = ((uint)r << 16) | ((uint)g << 8) | b;
                if (!cache.TryGetValue(key, out Color mapped))
                {
                    var orig = Color.FromRgb(r, g, b);
                    mapped = theme.Map(orig);

                    // Dark blue-teal sky/water pixels (s ~0.30..0.38, h ~191..208) fall just outside Theme.Map's
                    // teal accent window; soften saturation slightly into neutral range so every theme recolors cleanly.
                    if (mapped == orig)
                    {
                        byte mx = Math.Max(r, Math.Max(g, b));
                        byte mn = Math.Min(r, Math.Min(g, b));
                        if (mx < 95 && b >= r)
                        {
                            double avg = (mx + mn) * 0.5;
                            var neutralized = Color.FromRgb(
                                (byte)Math.Round(avg + (r - avg) * 0.70),
                                (byte)Math.Round(avg + (g - avg) * 0.70),
                                (byte)Math.Round(avg + (b - avg) * 0.70));
                            mapped = theme.Map(neutralized);
                        }
                    }

                    cache[key] = mapped;
                }

                px[i] = mapped.B;
                px[i + 1] = mapped.G;
                px[i + 2] = mapped.R;
            }

            var recolored = BitmapSource.Create(w, h, bgra.DpiX, bgra.DpiY, PixelFormats.Bgra32, null, px, stride);
            recolored.Freeze();
            return recolored;
        }
        catch (Exception ex)
        {
            Log.Skip("Заставка: " + ex.Message);
            return null;
        }
    }

    private void RenderSplashWaterFrame()
    {
        if (_splashWaterBitmap == null || _splashWaterPixels == null) return;

        var px = _splashWaterPixels;
        Array.Clear(px, 0, px.Length);

        const int moonCenterX = SplashWaterW / 2; // 256 -> 512 in 1024px artwork
        double ph = _splashWaterPhase * (Math.PI * 2.0 / 60.0);

        // Shimmering horizontal highlights across the centered moonlit reflection column
        for (int y = 1; y < 54; y += 2)
        {
            double depth = y / 54.0;
            double sway = Math.Sin(ph + y * 0.38) * (2.2 + depth * 2.8);
            double breath = 0.72 + 0.34 * Math.Sin(ph * 1.5 + y * 0.58);
            double halfW = (28.0 - depth * 19.0) * breath;
            int x0 = moonCenterX + (int)Math.Round(sway - halfW);
            int x1 = moonCenterX + (int)Math.Round(sway + halfW);
            double rowAlpha = (0.30 - depth * 0.22) * (0.65 + 0.35 * Math.Cos(ph * 2.0 + y * 0.45));

            if (((y / 2) + (int)Math.Floor(Math.Sin(ph + y * 0.5) + 1.5)) % 2 == 0)
            {
                for (int x = x0; x <= x1; x++)
                {
                    double edge = 1.0 - Math.Abs(x - (moonCenterX + sway)) / Math.Max(1.0, halfW);
                    double a = rowAlpha * Math.Clamp(edge * 1.35, 0.12, 1.0);
                    Color c = edge > 0.7 ? _splashReflColor : _splashAccentColor;
                    PutSplashWaterPixel(px, x, y, c, a);
                }
            }
        }

        // Subtle drifting horizontal ripples across the wider dark water surface
        for (int i = 0; i < 22; i++)
        {
            int y = 4 + (i * 7 + 3) % (SplashWaterH - 6);
            double speed = (y / (double)SplashWaterH) * 0.65 + 0.35;
            int dir = i % 2 == 0 ? 1 : -1;
            int baseX = (i * 93 + 37) % SplashWaterW;
            int xStart = ((baseX + dir * (int)Math.Round(Math.Sin(ph * 0.5 + i * 0.85) * 9.0 * speed)) % SplashWaterW + SplashWaterW) % SplashWaterW;
            int len = 7 + (i % 9);
            double a = (0.26 - (y / (double)SplashWaterH) * 0.15) * (0.65 + 0.35 * Math.Sin(ph + i * 1.4));
            Color c = (i + _splashWaterPhase / 4) % 5 == 0 ? _splashRippleHiColor : _splashRippleColor;

            for (int k = 0; k < len; k++)
            {
                int xx = (xStart + k) % SplashWaterW;
                if (Math.Abs(xx - moonCenterX) < 32) continue;
                double tip = (k == 0 || k == len - 1) ? 0.55 : 1.0;
                PutSplashWaterPixel(px, xx, y, c, a * tip);
            }
        }

        // Delicate horizontal glints along the distant horizon reflection
        for (int i = 0; i < 4; i++)
        {
            int gx = 224 + i * 21 + (int)Math.Round(Math.Sin(ph + i * 1.1) * 3);
            double ga = 0.18 + 0.24 * Math.Max(0, Math.Sin(ph * 1.4 + i * 1.7));
            PutSplashWaterPixel(px, gx, 1, _splashReflColor, ga * 0.6);
            PutSplashWaterPixel(px, gx + 1, 1, _splashReflColor, ga);
            PutSplashWaterPixel(px, gx + 2, 1, _splashReflColor, ga * 0.6);
        }

        _splashWaterBitmap.WritePixels(new Int32Rect(0, 0, SplashWaterW, SplashWaterH), px, SplashWaterW * 4, 0);
    }

    private static void PutSplashWaterPixel(byte[] px, int x, int y, Color c, double alpha)
    {
        if (x < 0 || y < 0 || x >= SplashWaterW || y >= SplashWaterH || alpha <= 0.01) return;
        double a = Math.Clamp(alpha, 0, 1);
        int i = (y * SplashWaterW + x) * 4;
        px[i] = (byte)(c.B * a);
        px[i + 1] = (byte)(c.G * a);
        px[i + 2] = (byte)(c.R * a);
        px[i + 3] = (byte)(255 * a);
    }
}
