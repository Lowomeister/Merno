// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

/// <summary>
/// «Настройки → Размер интерфейса». WPF и так учитывает масштаб Windows (125 %, 150 %…), но на 2K/4K
/// у многих в Windows стоит 100 % — и Merno выходит мелким. Тогда увеличиваем всё содержимое окна (LayoutTransform).
/// «Авто»: ширина монитора в единицах WPF ≥ 3400 — 150 %, ≥ 2400 — 125 %, иначе 100 %. Вручную — ползунок 50–200 %.
/// Всплывающие подсказки и меню («⋯») живут в отдельных окнах и не увеличиваются — это нормально.
/// </summary>
public partial class MainWindow
{
    private double _uiScale = 1;
    private bool _uiScaleGuard, _scaleApplied;

    /// <summary>Галочка «Авто» и ползунок 50–200 % с шагом 25. Пока «Авто» включено, ползунок показывает выбранный размер, но не двигается.</summary>
    private void InitUiScale()
    {
        void Show()
        {
            _uiScaleGuard = true;
            bool auto = _settings.UiScale == 0;
            UiScaleAuto.IsChecked = auto;
            UiScaleSlider.IsEnabled = !auto;
            int pct = (int)Math.Round(WantedScale() * 100);
            UiScaleSlider.Value = pct;
            UiScaleVal.Text = $"{pct} %";
            _uiScaleGuard = false;
        }
        // Окно при смене размера НЕ растягиваем: иначе ползунок уезжал из-под мыши, сам себя двигал и картинка дёргалась
        void Set(int val)
        {
            if (_uiScaleGuard || _settings.UiScale == val) return;
            _settings.UiScale = val; _settings.Save();
            ApplyUiScale(resize: false);
            Show();
            Log.Write($"Размер интерфейса: {(val == 0 ? "авто" : val + " %")}");
        }
        UiScaleAuto.Checked += (_, _) => Set(0);
        UiScaleAuto.Unchecked += (_, _) => Set((int)Math.Round(WantedScale() * 100));
        // Smooth mouse dragging at 1% precision: during drag only Value and the tabular percentage label update.
        // ApplyUiScale and settings persistence run once on release, LostMouseCapture, or window deactivation (Alt+Tab).
        bool pressing = false;
        int ValueAt(MouseEventArgs e)
        {
            var track = UiScaleSlider.Template?.FindName("PART_Track", UiScaleSlider) as System.Windows.Controls.Primitives.Track;
            if (track == null || track.ActualWidth <= 0) return (int)Math.Round(UiScaleSlider.Value);
            double v = Math.Round(track.ValueFromPoint(e.GetPosition(track)));
            return (int)Math.Clamp(v, UiScaleSlider.Minimum, UiScaleSlider.Maximum);
        }
        void CommitDrag()
        {
            if (!pressing) return;
            pressing = false;
            if (UiScaleSlider.IsMouseCaptured) UiScaleSlider.ReleaseMouseCapture();
            int pct = (int)Math.Clamp(Math.Round(UiScaleSlider.Value), UiScaleSlider.Minimum, UiScaleSlider.Maximum);
            Set(pct);
        }
        UiScaleSlider.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!UiScaleSlider.IsEnabled) return;
            pressing = true;
            UiScaleSlider.Focus();
            UiScaleSlider.CaptureMouse();
            UiScaleSlider.Value = ValueAt(e);
            e.Handled = true;
        };
        UiScaleSlider.PreviewMouseMove += (_, e) =>
        {
            if (!pressing) return;
            if (e.LeftButton == MouseButtonState.Pressed)
                UiScaleSlider.Value = ValueAt(e);
            else
                CommitDrag();
        };
        UiScaleSlider.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!pressing) return;
            UiScaleSlider.Value = ValueAt(e);
            e.Handled = true;
            CommitDrag();
        };
        UiScaleSlider.LostMouseCapture += (_, _) => CommitDrag();
        Deactivated += (_, _) => CommitDrag();
        UiScaleSlider.PreviewKeyDown += (_, e) =>
        {
            if (!UiScaleSlider.IsEnabled) return;
            int cur = (int)Math.Round(UiScaleSlider.Value);
            int? next = e.Key switch
            {
                Key.Left or Key.Down => cur - 5,
                Key.Right or Key.Up => cur + 5,
                Key.PageDown => cur - 25,
                Key.PageUp => cur + 25,
                Key.Home => (int)UiScaleSlider.Minimum,
                Key.End => (int)UiScaleSlider.Maximum,
                _ => null
            };
            if (next == null) return;
            int clamped = (int)Math.Clamp(next.Value, UiScaleSlider.Minimum, UiScaleSlider.Maximum);
            e.Handled = true;
            UiScaleSlider.Value = clamped;
            Set(clamped);
        };
        UiScaleSlider.ValueChanged += (_, e) =>
        {
            if (_uiScaleGuard) return;
            int pct = (int)Math.Clamp(Math.Round(e.NewValue), UiScaleSlider.Minimum, UiScaleSlider.Maximum);
            UiScaleVal.Text = $"{pct} %";
            if (!pressing && Mouse.LeftButton == MouseButtonState.Released) Set(pct);
        };
        Show();
        // окно перенесли на другой монитор или поменяли масштаб Windows — «Авто» пересчитывается
        // при перетаскивании — только когда окно перешло на другой монитор
        IntPtr lastMonitor = IntPtr.Zero;
        LocationChanged += (_, _) =>
        {
            if (_settings.UiScale != 0) return;
            IntPtr h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            IntPtr mon = MonitorFromWindow(h, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (mon == IntPtr.Zero || mon == lastMonitor) return;
            lastMonitor = mon;
            ApplyUiScale(resize: false);
        };
        DpiChanged += (_, _) => { if (_settings.UiScale == 0) ApplyUiScale(resize: false); };
        EventHandler onDisplayChanged = (_, _) =>
        {
            if (_settings.UiScale != 0) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_settings.UiScale == 0) ApplyUiScale(resize: false);
            });
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += onDisplayChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= onDisplayChanged;
        ApplyUiScale(resize: true);
    }

    /// <summary>Ширина монитора, на котором окно, в единицах WPF (с учётом масштаба Windows).</summary>
    private double MonitorWidthDip()
    {
        try
        {
            var h = new WindowInteropHelper(this).Handle;
            IntPtr mon = h != IntPtr.Zero ? MonitorFromWindow(h, 2) : MonitorFromWindow(IntPtr.Zero, 1);
            if (mon != IntPtr.Zero)
            {
                var info = new NativeMonitorInfo { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMonitorInfo>() };
                if (GetMonitorInfoW(mon, ref info))
                {
                    int widthPx = info.rcMonitor.Right - info.rcMonitor.Left;
                    double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                    return widthPx / (dpi > 0 ? dpi : 1);
                }
            }
        }
        catch { }
        return SystemParameters.PrimaryScreenWidth;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeMonitorInfo { public int cbSize; public NativeRect rcMonitor; public NativeRect rcWork; public uint dwFlags; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref NativeMonitorInfo lpmi);

    /// <summary>Work area of the monitor hosting the window, in WPF device-independent units.</summary>
    private Rect MonitorWorkAreaDip()
    {
        try
        {
            var h = new WindowInteropHelper(this).Handle;
            IntPtr mon = h != IntPtr.Zero ? MonitorFromWindow(h, 2) : MonitorFromWindow(IntPtr.Zero, 1);
            if (mon != IntPtr.Zero)
            {
                var info = new NativeMonitorInfo { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMonitorInfo>() };
                if (GetMonitorInfoW(mon, ref info))
                {
                    var dpi = VisualTreeHelper.GetDpi(this);
                    return ConvertWorkAreaToDip(
                        info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom,
                        dpi.DpiScaleX, dpi.DpiScaleY);
                }
            }
        }
        catch { }
        return SystemParameters.WorkArea;
    }

    internal static Rect ConvertWorkAreaToDip(int left, int top, int right, int bottom, double dpiScaleX, double dpiScaleY)
    {
        double dx = dpiScaleX > 0 ? dpiScaleX : 1;
        double dy = dpiScaleY > 0 ? dpiScaleY : 1;
        return new Rect(left / dx, top / dy, (right - left) / dx, (bottom - top) / dy);
    }

    internal static double AutoScaleFor(double widthDip, double heightDip)
    {
        if (widthDip >= 3400 && heightDip >= 1800) return 1.5;
        if (widthDip >= 2400 && heightDip >= 1300) return 1.25;
        if (widthDip < 1024 || heightDip < 620) return 0.8;
        if (widthDip < 1240 || heightDip < 660) return 0.9;
        return 1.0;
    }

    private double WantedScale()
    {
        if (_settings.UiScale > 0) return _settings.UiScale / 100.0;
        var wa = MonitorWorkAreaDip();
        return AutoScaleFor(wa.Width, wa.Height);
    }

    /// <summary>resize — заодно увеличить окно, чтобы при крупном интерфейсе в него помещалось столько же.</summary>
    private void ApplyUiScale(bool resize)
    {
        if (Content is not FrameworkElement root || (ShotDir != null && !ShotScaling)) return;
        double s = WantedScale();
        // ничего не изменилось — ничего не трогаем: иначе при перетаскивании окна каждое движение мыши
        // перекладывало бы всё окно (лаги). Учитываем и 100 % (там Transform.Identity, а не ScaleTransform)
        if (_scaleApplied && Math.Abs(s - _uiScale) < 0.001) return;
        _scaleApplied = true;
        double old = _uiScale;
        _uiScale = s;
        root.LayoutTransform = Math.Abs(s - 1) < 0.001 ? Transform.Identity : new ScaleTransform(s, s);
        // минимальный размер окна растёт с масштабом, но не больше экрана — иначе окно не сузить и правая часть
        // (вместе с ползунком размера) уезжает за край
        var wa = MonitorWorkAreaDip();
        MinWidth = Math.Min(860 * s, wa.Width); MinHeight = Math.Min(540 * s, wa.Height);
        if (WindowState == WindowState.Normal && (Width > wa.Width || Height > wa.Height))
        {
            Width = Math.Min(Width, wa.Width); Height = Math.Min(Height, wa.Height);
            Left = Math.Max(wa.Left, Math.Min(Left, wa.Right - Width)); Top = Math.Max(wa.Top, Math.Min(Top, wa.Bottom - Height));
        }
        if (resize && WindowState == WindowState.Normal)
        {
            var area = wa;
            double k = s / (old > 0 ? old : 1);
            double w = Math.Min(Math.Max(Width * k, MinWidth), area.Width), hgt = Math.Min(Math.Max(Height * k, MinHeight), area.Height);
            Width = w; Height = hgt;
            Left = Math.Max(area.Left, Math.Min(Left, area.Right - w));
            Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - hgt));
        }
    }
}
