// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Merno;

/// <summary>Нативный значок в области уведомлений Windows (Shell_NotifyIconW) без зависимости от WinForms.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const int WmCallback = 0x8000 + 1; // WM_APP + 1
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int NinBalloonUserClick = 0x0405;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const uint NiifInfo = 0x00000001;

    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;

    private readonly HwndSource _hwndSource;
    private readonly uint _taskbarCreatedMsg;
    private IntPtr _icon;
    private bool _ownsIcon;
    private string _tip;
    private bool _added;
    private bool _disposed;

    public event Action? LeftClick;
    public event Action? RightClick;
    public event Action? DoubleClick;
    public event Action? BalloonClick;

    public TrayIcon(string tip, IntPtr hIcon, bool ownsIcon)
    {
        _tip = tip ?? "Merno";
        _icon = hIcon;
        _ownsIcon = ownsIcon;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        var parameters = new HwndSourceParameters("MernoTrayHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        AddIcon();
    }

    public static int SmallIconWidth => Math.Max(16, GetSystemMetrics(SmCxSmIcon));
    public static int SmallIconHeight => Math.Max(16, GetSystemMetrics(SmCySmIcon));

    public void SetIcon(IntPtr hIcon, bool ownsIcon)
    {
        if (_disposed || hIcon == IntPtr.Zero) return;
        IntPtr old = _icon;
        bool oldOwned = _ownsIcon;
        _icon = hIcon;
        _ownsIcon = ownsIcon;

        var data = CreateData(NifIcon);
        Shell_NotifyIconW(_added ? NimModify : NimAdd, ref data);
        _added = true;

        if (oldOwned && old != IntPtr.Zero && old != hIcon) DestroyIcon(old);
    }

    public void ShowBalloon(string title, string text)
    {
        if (_disposed || !_added) return;
        var data = CreateData(NifInfo);
        data.szInfoTitle = Truncate(title ?? "Merno", 63);
        data.szInfo = Truncate(text ?? "", 255);
        data.dwInfoFlags = NiifInfo;
        Shell_NotifyIconW(NimModify, ref data);
    }

    private void AddIcon()
    {
        var data = CreateData(NifMessage | NifIcon | NifTip);
        _added = Shell_NotifyIconW(NimAdd, ref data);
    }

    private NotifyIconData CreateData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwndSource.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = WmCallback,
        hIcon = _icon,
        szTip = Truncate(_tip, 127),
        szInfo = "",
        szInfoTitle = ""
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmCallback)
        {
            int code = unchecked((int)(lParam.ToInt64() & 0xFFFF));
            switch (code)
            {
                case WmLButtonUp: LeftClick?.Invoke(); break;
                case WmRButtonUp: RightClick?.Invoke(); break;
                case WmLButtonDblClk: DoubleClick?.Invoke(); break;
                case NinBalloonUserClick: BalloonClick?.Invoke(); break;
            }
            handled = true;
        }
        else if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            AddIcon();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_added)
        {
            try
            {
                var data = CreateData(0);
                Shell_NotifyIconW(NimDelete, ref data);
            }
            catch { }
            _added = false;
        }
        try { _hwndSource.RemoveHook(WndProc); _hwndSource.Dispose(); } catch { }
        if (_ownsIcon && _icon != IntPtr.Zero)
        {
            try { DestroyIcon(_icon); } catch { }
            _icon = IntPtr.Zero;
        }
    }

    /// <summary>Создаёт Win32 HICON из WPF BitmapSource (нужно освобождать через DestroyIcon).</summary>
    public static IntPtr CreateIconFromBitmap(BitmapSource source, int width, int height)
    {
        if (source == null || width <= 0 || height <= 0) return IntPtr.Zero;
        var scaled = new TransformedBitmap(source, new ScaleTransform(width / (double)source.PixelWidth, height / (double)source.PixelHeight));
        var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        int stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        var bmi = new BitmapV5Header
        {
            bV5Size = (uint)Marshal.SizeOf<BitmapV5Header>(),
            bV5Width = width,
            bV5Height = -height, // top-down DIB
            bV5Planes = 1,
            bV5BitCount = 32,
            bV5Compression = 3, // BI_BITFIELDS
            bV5RedMask = 0x00FF0000,
            bV5GreenMask = 0x0000FF00,
            bV5BlueMask = 0x000000FF,
            bV5AlphaMask = 0xFF000000
        };

        IntPtr hColor = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hColor == IntPtr.Zero || bits == IntPtr.Zero) return IntPtr.Zero;
        IntPtr hMask = CreateBitmap(width, height, 1, 1, IntPtr.Zero);
        try
        {
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            var info = new IconInfo { fIcon = true, hbmColor = hColor, hbmMask = hMask };
            return CreateIconIndirect(ref info);
        }
        finally
        {
            DeleteObject(hColor);
            if (hMask != IntPtr.Zero) DeleteObject(hMask);
        }
    }

    /// <summary>Загружает значок приложения из текущего exe или системный по умолчанию.</summary>
    public static (IntPtr Icon, bool Owns) LoadDefaultIcon(string? exePath)
    {
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var small = new IntPtr[1];
            if (ExtractIconExW(exePath, 0, null, small, 1) > 0 && small[0] != IntPtr.Zero)
                return (small[0], true);
        }
        return (LoadIconW(IntPtr.Zero, new IntPtr(32512)), false); // IDI_APPLICATION
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapV5Header
    {
        public uint bV5Size;
        public int bV5Width;
        public int bV5Height;
        public ushort bV5Planes;
        public ushort bV5BitCount;
        public uint bV5Compression;
        public uint bV5SizeImage;
        public int bV5XPelsPerMeter;
        public int bV5YPelsPerMeter;
        public uint bV5ClrUsed;
        public uint bV5ClrImportant;
        public uint bV5RedMask;
        public uint bV5GreenMask;
        public uint bV5BlueMask;
        public uint bV5AlphaMask;
        public uint bV5CSType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 9)] public int[]? bV5Endpoints;
        public uint bV5GammaRed;
        public uint bV5GammaGreen;
        public uint bV5GammaBlue;
        public uint bV5Intent;
        public uint bV5ProfileData;
        public uint bV5ProfileSize;
        public uint bV5Reserved;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref IconInfo piconinfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapV5Header pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, IntPtr lpBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}
