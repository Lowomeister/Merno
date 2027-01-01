// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

/// <summary>
/// Upgraded winter dressing for the "Новогодняя" theme:
/// falling snow with wind and window-drag inertia, column-based bottom snow drift
/// with angle-of-repose physics, window shake flinging, interactive shovel digging,
/// and RLE drift persistence between launches.
/// </summary>
public partial class MainWindow
{
    private WinterSnowOverlay? _winterSnow;
    private Button? _winterShovelBtn;
    private Border? _winterDigLayer;
    private bool _winterUiMounted;
    private bool _winterEventsHooked;
    private bool _winterLastShowSpade;

    private static string WinterDriftPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Merno", "winter-drift.rle");

    private void InitWinterDressing()
    {
        if (AppSnowLayer == null) return;

        if (!_winterEventsHooked)
        {
            _winterEventsHooked = true;
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && _winterSnow is { Holding: true })
                {
                    SetWinterShovel(false);
                    e.Handled = true;
                }
            };
        }

        TeardownWinterDressing();

        if (!ActiveTheme.IsNewYear)
            return;

        bool allowDriftStorage = CanUseWinterDriftStorage(ShotDir, AppSettings.ReadOnly);
        _winterSnow = new WinterSnowOverlay(WinterDriftPath, allowDriftStorage);
        if (allowDriftStorage)
            _winterSnow.LoadDrift();
        _winterSnow.SetLevel(_settings.SnowLevel);
        AppSnowLayer.Children.Add(_winterSnow);

        MountWinterControls();
    }

    internal void SetWinterSnowLevel(int level)
    {
        _winterSnow?.SetLevel(Math.Clamp(level, 0, 3));
    }

    internal void ClearWinterDrift()
    {
        if (_winterSnow == null) return;
        _winterSnow.ClearDrift();
        if (_winterSnow.Holding) SetWinterShovel(false);
        if (_winterShovelBtn != null) _winterShovelBtn.Visibility = Visibility.Collapsed;
        _winterLastShowSpade = false;
    }

    private void MountWinterControls()
    {
        if (_winterUiMounted || Content is not Grid rootGrid) return;
        _winterUiMounted = true;

        _winterDigLayer = new Border
        {
            Background = Brushes.Transparent,
            Visibility = Visibility.Collapsed,
            Cursor = Cursors.None,
            IsHitTestVisible = true,
        };
        Grid.SetRow(_winterDigLayer, 0);
        Grid.SetRowSpan(_winterDigLayer, Math.Max(1, rootGrid.RowDefinitions.Count));
        Panel.SetZIndex(_winterDigLayer, 855);

        _winterDigLayer.MouseLeftButtonDown += (_, e) =>
        {
            if (_winterSnow == null || !_winterSnow.Holding) return;
            _winterSnow.Digging = true;
            _winterDigLayer.CaptureMouse();
            var pt = e.GetPosition(_winterSnow);
            _winterSnow.Pointer = pt;
            _winterSnow.DigTo(pt.X, pt.Y, true);
            e.Handled = true;
        };
        _winterDigLayer.MouseMove += (_, e) =>
        {
            if (_winterSnow == null || !_winterSnow.Holding) return;
            var pt = e.GetPosition(_winterSnow);
            _winterSnow.Pointer = pt;
            if (_winterSnow.Digging && e.LeftButton == MouseButtonState.Pressed)
                _winterSnow.DigTo(pt.X, pt.Y, false);
            _winterSnow.InvalidateVisual();
        };
        _winterDigLayer.MouseLeftButtonUp += (_, _) =>
        {
            if (_winterSnow == null) return;
            _winterSnow.Digging = false;
            if (_winterDigLayer.IsMouseCaptured) _winterDigLayer.ReleaseMouseCapture();
        };
        _winterDigLayer.LostMouseCapture += (_, _) =>
        {
            if (_winterSnow != null) _winterSnow.Digging = false;
        };
        _winterDigLayer.MouseRightButtonDown += (_, e) =>
        {
            if (_winterSnow == null || !_winterSnow.Holding) return;
            SetWinterShovel(false);
            e.Handled = true;
        };
        _winterDigLayer.MouseLeave += (_, _) =>
        {
            if (_winterSnow == null) return;
            _winterSnow.Pointer = null;
            _winterSnow.InvalidateVisual();
        };

        var iconText = new TextBlock
        {
            Text = "⛏",
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, -1, 0, 0),
        };

        _winterShovelBtn = new Button
        {
            Width = 34,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(14, 0, 0, 14),
            Visibility = Visibility.Collapsed,
            Cursor = Cursors.Hand,
            ToolTip = "Лопатка для сугробов (Esc или правый клик убирает)",
            Content = iconText,
            Style = null,
        };
        ApplyShovelButtonVisual(false);

        var tpl = new ControlTemplate(typeof(Button));
        var bdFactory = new FrameworkElementFactory(typeof(Border));
        bdFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        bdFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
        bdFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
        bdFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(17));
        var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        cpFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        bdFactory.AppendChild(cpFactory);
        tpl.VisualTree = bdFactory;
        _winterShovelBtn.Template = tpl;

        _winterShovelBtn.Click += (_, _) =>
        {
            if (_winterSnow == null) return;
            SetWinterShovel(!_winterSnow.Holding);
        };

        Grid.SetRow(_winterShovelBtn, 0);
        Grid.SetRowSpan(_winterShovelBtn, Math.Max(1, rootGrid.RowDefinitions.Count));
        Panel.SetZIndex(_winterShovelBtn, 860);

        rootGrid.Children.Add(_winterDigLayer);
        rootGrid.Children.Add(_winterShovelBtn);
        _winterLastShowSpade = false;
    }

    private void ApplyShovelButtonVisual(bool holding)
    {
        if (_winterShovelBtn == null) return;
        var accent = (TryFindResource("Accent") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x9F, 0xD4, 0xFF));
        var onAccent = (TryFindResource("OnAccent") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x00, 0x26, 0x3F));
        var surface = (TryFindResource("Panel") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x14, 0x20, 0x2D));

        _winterShovelBtn.Background = holding ? accent : surface;
        _winterShovelBtn.Foreground = holding ? onAccent : accent;
        _winterShovelBtn.BorderBrush = holding ? accent : new SolidColorBrush(Color.FromArgb(0x66, 0x9F, 0xD4, 0xFF));
        _winterShovelBtn.BorderThickness = new Thickness(1);
    }

    private void SetWinterShovel(bool holding)
    {
        if (_winterSnow == null) return;
        _winterSnow.SetShovel(holding);
        if (_winterDigLayer != null)
            _winterDigLayer.Visibility = holding ? Visibility.Visible : Visibility.Collapsed;
        ApplyShovelButtonVisual(holding);
        _winterSnow.InvalidateVisual();
    }

    private void StepWinterDressing(double dt, double w, double h)
    {
        if (_winterSnow != null)
        {
            _winterSnow.Width = w;
            _winterSnow.Height = h;
            _winterSnow.Step(dt, w, h, Left, Top, ActualWidth, ActualHeight);

            bool showSpade = _winterSnow.ShowSpade;
            if (_winterShovelBtn != null && showSpade != _winterLastShowSpade)
            {
                _winterLastShowSpade = showSpade;
                _winterShovelBtn.Visibility = showSpade ? Visibility.Visible : Visibility.Collapsed;
                if (!showSpade && _winterSnow.Holding)
                    SetWinterShovel(false);
            }
        }
    }

    private void TeardownWinterDressing()
    {
        if (_winterSnow != null)
        {
            if (CanUseWinterDriftStorage(ShotDir, AppSettings.ReadOnly))
                _winterSnow.SaveDriftIfDirty();
            _winterSnow = null;
        }
        _winterLastShowSpade = false;

        if (_winterUiMounted && Content is Grid rootGrid)
        {
            if (_winterDigLayer != null) rootGrid.Children.Remove(_winterDigLayer);
            if (_winterShovelBtn != null) rootGrid.Children.Remove(_winterShovelBtn);
            _winterDigLayer = null;
            _winterShovelBtn = null;
            _winterUiMounted = false;
        }
    }

    /// <summary>
    /// Interactive falling snow and bottom drift physics (ported from dota2-mod-manager event_snow.rs).
    /// </summary>
    private sealed class WinterSnowOverlay : FrameworkElement
    {
        private const double Cell = 4.0;
        private const int Full = 8;
        private const double Unit = Cell / Full;
        private static readonly int[] FlakeCounts = { 0, 70, 160, 360 };
        private static readonly double[] WindSpeeds = { 0.0, 14.0, 22.0, 70.0 };
        private const int GrainLimit = 4500;
        private const double Gravity = 1400.0;
        private const int Repose = Full / 2;
        private const double MaxShare = 0.6;
        private const double MaxRise = 260.0;
        private const double FixedTick = 1.0 / 60.0;
        private const double BladeLen = 32.0;
        private const double BladeR = 8.0;
        private const double PathStep = 2.5;
        private const double ShovelDepth = 14.0;
        private const double ShakeClamp = 250.0;
        private const double SlideMax = 600.0;
        private const double FlingRange = 2400.0;
        private const double Push = 2.2;
        private const double PushMax = 420.0;
        private const double PushFade = 2.4;

        private struct Flake
        {
            public double X, Y, R, Fall, Phase, Sway, Vx, Vy;
        }

        private struct Grain
        {
            public double X, Y, Vx, Vy, Age, Life;
            public int M;
            public bool Kept;
        }

        private static readonly Brush FlakeBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush DriftGlowBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0x96, 0xC3, 0xF0)));
        private static readonly Brush DriftFillBrush = Freeze(new LinearGradientBrush(
            Color.FromRgb(0xFF, 0xFF, 0xFF),
            Color.FromRgb(0xB4, 0xD0, 0xEE),
            new Point(0, 0),
            new Point(0, 1)));
        private static readonly Pen DriftRimPen = FreezePen(new Pen(new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)), 1.4));
        private static readonly Brush SparkleBrush = Freeze(new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush[] GrainBrushes = CreateGrainBrushes();
        private static readonly Brush ShovelBladeBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xB8, 0xDC, 0xF8)));
        private static readonly Pen ShovelEdgePen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0x2B, 0x4A, 0x68)), 1.4));
        private static readonly Pen ShovelHandlePen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0x8B, 0x5E, 0x3C)), 3.2)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        });

        private static Brush[] CreateGrainBrushes()
        {
            var arr = new Brush[12];
            for (int i = 0; i < arr.Length; i++)
            {
                byte a = (byte)Math.Round((i + 1) / (double)arr.Length * 247.0);
                arr[i] = Freeze(new SolidColorBrush(Color.FromArgb(a, 0xF6, 0xFB, 0xFF)));
            }
            return arr;
        }

        private readonly string _savePath;
        private readonly bool _allowStorage;
        private readonly List<Flake> _flakes = new(360 + 16);
        private readonly List<Grain> _grains = new(256);
        private readonly List<Point> _sparkles = new(32);

        public int Level { get; private set; } = 2;

        private int[] _hu = Array.Empty<int>();
        private int[] _kept = Array.Empty<int>();
        private byte[] _wake = Array.Empty<byte>();
        private byte[] _cur = Array.Empty<byte>();
        private int _gw;
        private int _cap;
        private double _w;
        private double _h;
        private double _maxH;
        private bool _changed;
        private bool _dirtySave;
        private double _saveCooldown = 10.0;
        private double _driftRebuildCooldown;
        private double _t;
        private double _acc;
        private uint _tick;
        private ulong _rng = 0x9E3779B97F4A7C15UL;
        private double _wind;
        private double _windTo;
        private double _windAt;

        // Window shake state
        private bool _hasLastWin;
        private double _lastWinX, _lastWinY, _lastWinW, _lastWinH;
        private double _wvx, _wvy, _creep;
        private double _aliveTime;

        // Shovel state
        public bool Holding { get; private set; }
        public bool Digging { get; set; }
        public Point? Pointer { get; set; }
        private bool _hasLastPt;
        private double _lastPtX, _lastPtY;
        private long _lastPtTs;
        private double _svx, _svy, _dirX = 1, _dirY;

        // Cached drift geometry
        private StreamGeometry? _fillGeom;
        private StreamGeometry? _glowGeom;
        private StreamGeometry? _rimGeom;

        public bool ShowSpade => _maxH >= ShovelDepth;

        public WinterSnowOverlay(string savePath, bool allowStorage = true)
        {
            _savePath = savePath;
            _allowStorage = allowStorage;
            IsHitTestVisible = false;
        }

        private double Rand01()
        {
            _rng ^= _rng << 13;
            _rng ^= _rng >> 7;
            _rng ^= _rng << 17;
            return (_rng >> 11) / (double)(1UL << 53);
        }

        private double Rnd(double a, double b) => a + Rand01() * (b - a);

        public void SetShovel(bool on)
        {
            Holding = on;
            Digging = false;
            _hasLastPt = false;
            _svx = 0;
            _svy = 0;
            InvalidateVisual();
        }

        public void OnWindowPaused()
        {
            _hasLastWin = false;
            _wvx = 0;
            _wvy = 0;
            _creep = 0;
            SaveDriftIfDirty();
        }

        public void SetLevel(int level)
        {
            Level = Math.Clamp(level, 0, 3);
            _windAt = 0;
            if (Level == 0) _windTo = 0;
            InvalidateVisual();
        }

        public void ClearDrift()
        {
            if (_hu.Length > 0) Array.Clear(_hu, 0, _hu.Length);
            if (_wake.Length > 0) Array.Clear(_wake, 0, _wake.Length);
            _kept = Array.Empty<int>();
            _grains.Clear();
            _sparkles.Clear();
            _fillGeom = _glowGeom = _rimGeom = null;
            _maxH = 0;
            _changed = false;
            _dirtySave = false;
            if (_allowStorage)
            {
                try
                {
                    if (File.Exists(_savePath)) File.Delete(_savePath);
                }
                catch { /* ignore IO errors */ }
            }
            InvalidateVisual();
        }

        public void LoadDrift()
        {
            if (!_allowStorage) return;
            try
            {
                if (!File.Exists(_savePath)) return;
                string txt = File.ReadAllText(_savePath).Trim();
                var decoded = DecodeRle(txt);
                if (decoded.Length > 0) _kept = decoded;
            }
            catch { /* ignore corrupt drift cache */ }
        }

        public void SaveDriftIfDirty()
        {
            if (!_allowStorage || !_dirtySave || _hu.Length == 0) return;
            _dirtySave = false;
            try
            {
                string? dir = Path.GetDirectoryName(_savePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(_savePath, EncodeRle(_hu));
            }
            catch { /* ignore IO errors */ }
        }

        private static string EncodeRle(int[] data)
        {
            if (data.Length == 0) return "";
            var sb = new System.Text.StringBuilder(data.Length * 2);
            int val = data[0], count = 1;
            for (int i = 1; i < data.Length; i++)
            {
                if (data[i] == val) { count++; continue; }
                if (sb.Length > 0) sb.Append(',');
                sb.Append(val).Append('x').Append(count);
                val = data[i];
                count = 1;
            }
            if (sb.Length > 0) sb.Append(',');
            sb.Append(val).Append('x').Append(count);
            return sb.ToString();
        }

        private static int[] DecodeRle(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return Array.Empty<int>();
            var list = new List<int>(256);
            foreach (var part in s.Split(','))
            {
                int ix = part.IndexOf('x');
                if (ix <= 0) return Array.Empty<int>();
                if (!int.TryParse(part.AsSpan(0, ix), out int v) || !int.TryParse(part.AsSpan(ix + 1), out int n))
                    return Array.Empty<int>();
                if (v < 0 || n <= 0 || list.Count + n > 4096) return Array.Empty<int>();
                for (int i = 0; i < n; i++) list.Add(v);
            }
            return list.ToArray();
        }

        private static int[] Resample(int[] src, int targetLen)
        {
            if (targetLen <= 0 || src.Length == 0) return new int[Math.Max(0, targetLen)];
            if (src.Length == targetLen) return (int[])src.Clone();
            var dst = new int[targetLen];
            double ratio = src.Length / (double)targetLen;
            for (int i = 0; i < targetLen; i++)
            {
                int s0 = (int)(i * ratio);
                int s1 = Math.Min(src.Length - 1, Math.Max(s0, (int)((i + 1) * ratio) - 1));
                int best = 0;
                for (int j = s0; j <= s1; j++)
                    if (src[j] > best) best = src[j];
                dst[i] = best;
            }
            return dst;
        }

        private void ResizeField(double w, double h)
        {
            int newGw = Math.Max(1, (int)Math.Ceiling(w / Cell));
            int newCap = Math.Max(Full, (int)Math.Floor(Math.Min(h * MaxShare, MaxRise) / Unit));
            if (newGw == _gw && newCap == _cap && Math.Abs(w - _w) < 0.5 && Math.Abs(h - _h) < 0.5)
                return;

            var before = _hu.Length > 0 ? _hu : _kept;
            _w = w;
            _h = h;
            _gw = newGw;
            _cap = newCap;
            _hu = new int[_gw];
            _wake = new byte[_gw];
            _cur = new byte[_gw];
            Array.Fill(_wake, (byte)1);

            if (before.Length > 0)
            {
                var resampled = Resample(before, _gw);
                for (int c = 0; c < _gw; c++)
                    _hu[c] = Math.Clamp(resampled[c], 0, _cap);
                _kept = Array.Empty<int>();
            }
            RecomputeMaxH();
            _changed = true;
        }

        private void RecomputeMaxH()
        {
            int hi = 0;
            for (int i = 0; i < _hu.Length; i++)
                if (_hu[i] > hi) hi = _hu[i];
            _maxH = hi * Unit;
        }

        private void WakeAround(int c)
        {
            int a = Math.Max(0, c - 2);
            int b = Math.Min(_gw - 1, c + 2);
            for (int i = a; i <= b; i++) _wake[i] = 1;
        }

        private int ColOf(double x) => Math.Clamp((int)Math.Floor(x / Cell), 0, Math.Max(0, _gw - 1));

        private void Deposit(int c, int m)
        {
            if (_gw == 0 || m <= 0) return;
            for (int u = 0; u < m; u++)
            {
                int spread = (int)Math.Round((Rand01() + Rand01() - 1.0) * 4.0);
                int t = Math.Clamp(c + spread, 0, _gw - 1);
                for (int iter = 0; iter < 8; iter++)
                {
                    int l = t > 0 ? _hu[t - 1] : int.MaxValue;
                    int r = t + 1 < _gw ? _hu[t + 1] : int.MaxValue;
                    if (Math.Min(l, r) >= _hu[t] - Repose) break;
                    if (l < r || (l == r && Rand01() < 0.5)) t--;
                    else t++;
                }
                if (_hu[t] < _cap) _hu[t]++;
                WakeAround(t);
            }
            RecomputeMaxH();
            _changed = true;
            _dirtySave = true;
        }

        private bool Relax(int c)
        {
            bool moved = false;
            int s = Rand01() < 0.5 ? 1 : -1;
            for (int k = 0; k < 2; k++)
            {
                int ni = c + s;
                s = -s;
                if (ni < 0 || ni >= _gw) continue;
                int over = _hu[c] - _hu[ni] - Repose;
                if (over <= 0) continue;
                int half = (over + 1) / 2;
                int m = Math.Min(half, 1 + (over >> 2));
                _hu[c] -= m;
                _hu[ni] += m;
                moved = true;
                WakeAround(c);
                WakeAround(ni);
            }
            if (c > 0 && c + 1 < _gw && (_hu[c] * 2) - (_hu[c - 1] + _hu[c + 1]) >= 4)
            {
                int n = _hu[c - 1] < _hu[c + 1] || (_hu[c - 1] == _hu[c + 1] && Rand01() < 0.5)
                    ? c - 1
                    : c + 1;
                _hu[c]--;
                _hu[n]++;
                moved = true;
                WakeAround(c);
                WakeAround(n);
            }
            return moved;
        }

        private void StepDrift()
        {
            if (_gw == 0) return;
            Array.Copy(_wake, _cur, _gw);
            Array.Clear(_wake, 0, _gw);
            bool lr = (_tick & 1) == 0;
            _tick++;
            bool any = false;
            for (int k = 0; k < _gw; k++)
            {
                int c = lr ? k : _gw - 1 - k;
                if (_cur[c] != 0 && Relax(c)) any = true;
            }
            if (any)
            {
                RecomputeMaxH();
                _changed = true;
                _dirtySave = true;
            }
        }

        private void Loosen(double x, double y, double vx, double vy, int m, bool kept)
        {
            if (_grains.Count >= GrainLimit)
            {
                if (kept) Deposit(ColOf(x), m);
                return;
            }
            _grains.Add(new Grain
            {
                X = x,
                Y = y,
                Vx = vx,
                Vy = vy,
                M = m,
                Kept = kept,
                Age = 0,
                Life = kept ? 0 : Rnd(0.4, 0.8),
            });
        }

        private void SlideTop(int dir)
        {
            for (int k = 0; k < _gw; k++)
            {
                int c = dir > 0 ? _gw - 1 - k : k;
                int to = c + dir;
                if (to < 0 || to >= _gw || _hu[c] <= 0) continue;
                int m = ((_hu[c] - 1) % Full) + 1;
                _hu[c] -= m;
                WakeAround(c);
                Deposit(to, m);
            }
        }

        private void ShakeStep(double sx, double sy, double ow, double oh, double realDt, bool settled)
        {
            if (!_hasLastWin)
            {
                _hasLastWin = true;
                _lastWinX = sx;
                _lastWinY = sy;
                _lastWinW = ow;
                _lastWinH = oh;
                return;
            }
            double lx = _lastWinX, ly = _lastWinY, lw = _lastWinW, lh = _lastWinH;
            _lastWinX = sx;
            _lastWinY = sy;
            _lastWinW = ow;
            _lastWinH = oh;

            bool resized = Math.Abs(ow - lw) > 0.5 || Math.Abs(oh - lh) > 0.5;
            if (resized || !settled)
            {
                _wvx = 0;
                _wvy = 0;
                return;
            }

            double dt = Math.Max(0.008, realDt);
            double dx = Math.Clamp(sx - lx, -ShakeClamp, ShakeClamp);
            double dy = Math.Clamp(sy - ly, -ShakeClamp, ShakeClamp);
            _wvx += (dx / dt - _wvx) * 0.5;
            _wvy += (dy / dt - _wvy) * 0.5;
            double speed = Math.Sqrt(_wvx * _wvx + _wvy * _wvy);
            if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01 && speed < 20.0)
            {
                _wvx = 0;
                _wvy = 0;
                _creep = 0;
                return;
            }

            for (int i = 0; i < _flakes.Count; i++)
            {
                var f = _flakes[i];
                double k = Push * (2.2 / (f.R + 0.7));
                f.Vx = Math.Clamp(f.Vx - dx * k, -PushMax, PushMax);
                f.Vy = Math.Clamp(f.Vy - dy * k, -PushMax, PushMax);
                _flakes[i] = f;
            }
            for (int i = 0; i < _grains.Count; i++)
            {
                if (_grains[i].Kept)
                {
                    var g = _grains[i];
                    g.X -= dx * 0.9;
                    g.Y -= dy * 0.9;
                    _grains[i] = g;
                }
            }

            if (speed < SlideMax)
            {
                _creep += (-dx * 0.9) / Cell;
                int n = Math.Min(4, (int)Math.Floor(Math.Abs(_creep)));
                if (n > 0)
                {
                    int dir = _creep > 0 ? 1 : -1;
                    _creep -= dir * n;
                    for (int i = 0; i < n; i++) SlideTop(dir);
                }
                return;
            }

            _creep = 0;
            double s = Math.Min(1.0, (speed - SlideMax) / FlingRange);
            double chance = 0.35 + 0.65 * s;
            double vx0 = Math.Clamp(-_wvx * 0.7, -1400, 1400);
            double vy0 = Math.Clamp(-_wvy * 0.7, -1400, 1400);

            for (int c = 0; c < _gw; c++)
            {
                if (_hu[c] <= 0 || Rand01() > chance) continue;
                int cells = 1 + (int)Math.Floor(s * 5.0 + Rand01());
                for (int k = 0; k < cells && _hu[c] > 0; k++)
                {
                    int m = ((_hu[c] - 1) % Full) + 1;
                    double gy = _h - (_hu[c] - m * 0.5) * Unit;
                    _hu[c] -= m;
                    double gx = (c + Rand01()) * Cell;
                    double gvx = vx0 + Rnd(-40, 40);
                    double gvy = vy0 - Rnd(60, 200) * (0.3 + s);
                    Loosen(gx, gy, gvx, gvy, m, true);
                }
                WakeAround(c);
            }
            RecomputeMaxH();
            _changed = true;
            _dirtySave = true;
        }

        private void Stamp(double x, double y, double ax, double ay)
        {
            if (_gw == 0) return;
            double half = (BladeLen - 2.0 * BladeR) * 0.5;
            double reach = BladeR + Cell * 0.6;
            double ex = Math.Abs(ax) * half + reach;
            double ey = Math.Abs(ay) * half + reach;
            int c0 = Math.Clamp((int)Math.Floor((x - ex) / Cell), 0, _gw - 1);
            int c1 = Math.Clamp((int)Math.Floor((x + ex) / Cell), 0, _gw - 1);
            int k0 = Math.Max(0, (int)Math.Floor((_h - y - ey) / Cell));
            int k1 = (int)Math.Floor((_h - y + ey) / Cell);
            if (k1 < k0) return;

            bool any = false;
            for (int c = c0; c <= c1; c++)
            {
                int cells = (_hu[c] + Full - 1) / Full;
                int taken = 0;
                int maxK = Math.Min(k1, cells - 1);
                for (int k = k0; k <= maxK; k++)
                {
                    double cx = (c + 0.5) * Cell;
                    double cy = _h - (k + 0.5) * Cell;
                    double t = Math.Clamp((cx - x) * ax + (cy - y) * ay, -half, half);
                    double ox = cx - (x + ax * t);
                    double oy = cy - (y + ay * t);
                    if (ox * ox + oy * oy > reach * reach) continue;
                    int m = Math.Min(Full, _hu[c] - k * Full);
                    if (m <= 0) continue;
                    taken += m;
                    double gvx = Math.Clamp(_svx * 0.9, -1500, 1500) + Rnd(-40, 40);
                    double gvy = Math.Clamp(_svy * 0.9, -1500, 1500) - Rnd(120, 280);
                    Loosen(cx, cy, gvx, gvy, m, false);
                }
                if (taken > 0)
                {
                    _hu[c] = Math.Max(0, _hu[c] - taken);
                    WakeAround(c);
                    any = true;
                }
            }
            if (any)
            {
                RecomputeMaxH();
                _changed = true;
                _dirtySave = true;
            }
        }

        public void DigTo(double x, double y, bool first)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double px = _lastPtX, py = _lastPtY;
            long pts = _lastPtTs;
            bool hadPrev = !first && _hasLastPt;
            _hasLastPt = true;
            _lastPtX = x;
            _lastPtY = y;
            _lastPtTs = now;

            if (_gw == 0) return;

            if (!hadPrev)
            {
                _svx = 0;
                _svy = 0;
                Stamp(x, y, _dirX, _dirY);
                InvalidateVisual();
                return;
            }

            double dt = Math.Max(0.008, (now - pts) / (double)System.Diagnostics.Stopwatch.Frequency);
            double dx = x - px, dy = y - py;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            _svx += (dx / dt - _svx) * 0.5;
            _svy += (dy / dt - _svy) * 0.5;
            if (dist > 0.5)
            {
                _dirX = dx / dist;
                _dirY = dy / dist;
            }

            int steps = Math.Max(1, (int)Math.Ceiling(dist / PathStep));
            for (int i = 1; i <= steps; i++)
            {
                double f = i / (double)steps;
                Stamp(px + dx * f, py + dy * f, _dirX, _dirY);
            }
            InvalidateVisual();
        }

        public void Step(double dt, double w, double h, double winX, double winY, double winW, double winH)
        {
            if (w <= 0 || h <= 0) return;
            bool hadParticles = _flakes.Count > 0 || _grains.Count > 0;
            ResizeField(w, h);
            _aliveTime += dt;
            _t += dt;

            ShakeStep(winX, winY, winW, winH, dt, _aliveTime > 0.5);

            // Variable gentle wind
            int targetFlakes = FlakeCounts[Level];
            double baseWind = WindSpeeds[Level];
            if (_t >= _windAt)
            {
                _windAt = _t + Rnd(2.5, 6.0);
                _windTo = baseWind <= 0 ? 0.0 : Rnd(-baseWind, baseWind * 1.4);
            }
            _wind += (_windTo - _wind) * Math.Min(1.0, dt * 0.8);

            // Spawn or smoothly trim falling flakes
            if (Level > 0 && _flakes.Count < targetFlakes)
            {
                int spawnRate = Level >= 3 ? 280 : 120;
                int add = Math.Min(targetFlakes - _flakes.Count, Math.Max(1, (int)Math.Ceiling(dt * spawnRate)));
                for (int i = 0; i < add; i++)
                {
                    double r = Rnd(1.0, 2.7);
                    _flakes.Add(new Flake
                    {
                        X = Rnd(-10, _w + 10),
                        Y = _flakes.Count < 40 ? Rnd(0, _h * 0.8) : Rnd(-18, -2),
                        R = r,
                        Fall = 26.0 + r * 18.0 + Rnd(-6, 8),
                        Phase = Rnd(0, Math.PI * 2.0),
                        Sway = Rnd(8.0, 22.0),
                        Vx = 0,
                        Vy = 0,
                    });
                }
            }
            else if (_flakes.Count > targetFlakes)
            {
                int remove = Math.Min(_flakes.Count - targetFlakes, Math.Max(1, (int)Math.Ceiling(dt * 180.0)));
                _flakes.RemoveRange(_flakes.Count - remove, remove);
            }

            // Advance flakes & deposit onto drift
            double fade = Math.Max(0.0, 1.0 - PushFade * dt);
            for (int i = _flakes.Count - 1; i >= 0; i--)
            {
                var f = _flakes[i];
                f.Vx *= fade;
                f.Vy *= fade;
                double sway = Math.Sin(_t * 1.3 + f.Phase) * f.Sway;
                f.X += (_wind + sway + f.Vx) * dt;
                f.Y += (f.Fall + f.Vy) * dt;

                if (f.X < -20) f.X += _w + 40;
                else if (f.X > _w + 20) f.X -= _w + 40;

                int c = ColOf(f.X);
                double floorY = _h - (_gw > 0 ? _hu[c] * Unit : 0);
                if (f.Y >= floorY)
                {
                    int units = f.R >= 2.0 ? 2 : 1;
                    Deposit(c, units);
                    _flakes.RemoveAt(i);
                }
                else
                {
                    _flakes[i] = f;
                }
            }

            // Advance airborne grains (shake & shovel spray)
            for (int i = _grains.Count - 1; i >= 0; i--)
            {
                var g = _grains[i];
                g.Age += dt;
                if (!g.Kept && g.Age >= g.Life)
                {
                    _grains.RemoveAt(i);
                    continue;
                }
                g.Vy = Math.Min(1200.0, g.Vy + Gravity * dt);
                g.X += g.Vx * dt;
                g.Y += g.Vy * dt;

                if (g.X < 0) { g.X = 0; g.Vx = -g.Vx * 0.35; }
                else if (g.X > _w) { g.X = _w; g.Vx = -g.Vx * 0.35; }

                if (g.Kept)
                {
                    int c = ColOf(g.X);
                    double floorY = _h - _hu[c] * Unit;
                    if (g.Y >= floorY && g.Vy >= 0)
                    {
                        Deposit(c, g.M);
                        _grains.RemoveAt(i);
                        continue;
                    }
                }
                else if (g.Y > _h + 20)
                {
                    _grains.RemoveAt(i);
                    continue;
                }
                _grains[i] = g;
            }

            // Fixed-step drift relaxation
            _acc = Math.Min(0.1, _acc + dt);
            while (_acc >= FixedTick)
            {
                _acc -= FixedTick;
                StepDrift();
            }

            // Throttled drift geometry rebuild
            bool driftChanged = false;
            _driftRebuildCooldown -= dt;
            if (_changed && _driftRebuildCooldown <= 0)
            {
                _changed = false;
                _driftRebuildCooldown = 0.08;
                RebuildDriftGeometry();
                driftChanged = true;
            }

            // Throttled persistence
            if (_dirtySave)
            {
                _saveCooldown -= dt;
                if (_saveCooldown <= 0)
                {
                    _saveCooldown = 10.0;
                    SaveDriftIfDirty();
                }
            }

            if (Level > 0 || hadParticles || _flakes.Count > 0 || _grains.Count > 0 || driftChanged || Holding)
                InvalidateVisual();
        }

        private void RebuildDriftGeometry()
        {
            if (_gw < 2 || _maxH < 0.5)
            {
                _fillGeom = null;
                _glowGeom = null;
                _rimGeom = null;
                _sparkles.Clear();
                return;
            }

            var fill = new StreamGeometry();
            var glow = new StreamGeometry();
            var rim = new StreamGeometry();

            using (var fc = fill.Open())
            using (var gc = glow.Open())
            using (var rc = rim.Open())
            {
                double x0 = 0;
                double y0 = _h - _hu[0] * Unit;
                fc.BeginFigure(new Point(0, _h), true, true);
                fc.LineTo(new Point(x0, y0), true, false);
                gc.BeginFigure(new Point(0, _h), true, true);
                gc.LineTo(new Point(x0, y0 - 4.0), true, false);
                rc.BeginFigure(new Point(x0, y0), false, false);

                for (int c = 1; c < _gw; c++)
                {
                    double x = Math.Min(_w, c * Cell);
                    double y = _h - _hu[c] * Unit;
                    fc.LineTo(new Point(x, y), true, false);
                    gc.LineTo(new Point(x, y - 4.0), true, false);
                    rc.LineTo(new Point(x, y), true, false);
                }

                fc.LineTo(new Point(_w, _h - _hu[_gw - 1] * Unit), true, false);
                fc.LineTo(new Point(_w, _h), true, false);
                gc.LineTo(new Point(_w, _h - _hu[_gw - 1] * Unit - 4.0), true, false);
                gc.LineTo(new Point(_w, _h), true, false);
            }

            fill.Freeze();
            glow.Freeze();
            rim.Freeze();
            _fillGeom = fill;
            _glowGeom = glow;
            _rimGeom = rim;

            // Scatter deterministic sparkles on the drift crest
            _sparkles.Clear();
            int step = Math.Max(4, _gw / 24);
            for (int c = 2; c < _gw - 2; c += step)
            {
                double h = _hu[c] * Unit;
                if (h < 4.0) continue;
                double sx = (c + 0.5) * Cell;
                double sy = _h - h + 1.5;
                _sparkles.Add(new Point(sx, sy));
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_glowGeom != null) dc.DrawGeometry(DriftGlowBrush, null, _glowGeom);
            if (_fillGeom != null) dc.DrawGeometry(DriftFillBrush, null, _fillGeom);
            if (_rimGeom != null) dc.DrawGeometry(null, DriftRimPen, _rimGeom);

            for (int i = 0; i < _sparkles.Count; i++)
            {
                var s = _sparkles[i];
                dc.DrawEllipse(SparkleBrush, null, s, 1.0, 1.0);
            }

            for (int i = 0; i < _flakes.Count; i++)
            {
                var f = _flakes[i];
                dc.DrawEllipse(FlakeBrush, null, new Point(f.X, f.Y), f.R, f.R);
            }

            for (int i = 0; i < _grains.Count; i++)
            {
                var g = _grains[i];
                double alpha = g.Kept ? 1.0 : Math.Clamp(1.0 - g.Age / g.Life, 0, 1);
                int idx = Math.Clamp((int)(alpha * (GrainBrushes.Length - 1)), 0, GrainBrushes.Length - 1);
                double r = g.Kept ? 1.9 : 1.4;
                dc.DrawEllipse(GrainBrushes[idx], null, new Point(g.X, g.Y), r, r);
            }

            if (Holding && Pointer is { } p)
            {
                // Draw a small crisp shovel at the cursor
                double hx = p.X + 12, hy = p.Y - 12;
                dc.DrawLine(ShovelHandlePen, new Point(p.X, p.Y), new Point(hx, hy));
                var blade = new Rect(p.X - 9, p.Y - 4, 18, 10);
                dc.DrawRoundedRectangle(ShovelBladeBrush, ShovelEdgePen, blade, 4, 4);
            }
        }
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    private static Pen FreezePen(Pen p)
    {
        p.Freeze();
        return p;
    }
}
