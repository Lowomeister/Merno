// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

/// <summary>
/// Native Windows shell icon specs for built-in Quick Access items and shared async icon loader.
/// Each spec resolves safely through <see cref="FileIcons.GetAsync"/> (cache, STA thread, elevation-safe helper).
/// </summary>
public partial class MainWindow
{
    private const string FolderIconSpec = "imageres.dll,-3";
    private const double NativeIconImageSize = 24;

    /// <summary>Maps all 44 built-in QuickPanel IDs to verified Windows icon resources.</summary>
    private static readonly Dictionary<string, string> WinIconSpec = new(StringComparer.OrdinalIgnoreCase)
    {
        // System (13)
        ["devmgmt"] = "devmgr.dll,-201",
        ["diskmgmt"] = "dmdskres.dll,0",
        ["services"] = "filemgmt.dll,0",
        ["taskmgr"] = "taskmgr.exe,0",
        ["msconfig"] = "msconfig.exe,0",
        ["eventvwr"] = "eventvwr.exe,0",
        ["ncpa"] = "ncpa.cpl,0",
        ["mmsys"] = "mmsys.cpl,0",
        ["powercfg"] = "powercpl.dll,0",
        ["appwiz"] = "appwiz.cpl,0",
        ["control"] = "control.exe,0",
        ["envvars"] = "sysdm.cpl,0",
        ["sysprops"] = "SystemPropertiesAdvanced.exe,0",

        // Tools (11)
        ["regedit"] = "regedit.exe,0",
        ["taskschd"] = "mstask.dll,0",
        ["gpedit"] = "gpedit.dll,0",
        ["wf"] = "FirewallControlPanel.dll,0",
        ["resmon"] = "perfmon.exe,0",
        ["msinfo"] = "msinfo32.exe,0",
        ["features"] = "optionalfeatures.exe,0",
        ["netplwiz"] = "netplwiz.exe,0",
        ["rstrui"] = "rstrui.exe,0",
        ["cleanmgr"] = "cleanmgr.exe,0",
        ["cmdadmin"] = "cmd.exe,0",

        // Settings (20)
        ["display"] = "display.dll,0",
        ["sound"] = "SndVol.exe,1",
        ["power"] = "powercpl.dll,-1",
        ["network"] = "imageres.dll,-25",
        ["bluetooth"] = "bthprops.cpl,2",
        ["mouse"] = "main.cpl,0",
        ["defaultapps"] = "imageres.dll,-5308",
        ["windowsupdate"] = "shell32.dll,-16739",
        ["privacy"] = "imageres.dll,-59",
        ["gamemode"] = "GamePanel.exe,0",
        ["graphics"] = "imageres.dll,-1008",
        ["display-adv"] = "imageres.dll,-149",
        ["storage"] = "imageres.dll,-36",
        ["startupapps"] = "imageres.dll,-150",
        ["defender"] = "imageres.dll,-106",
        ["recovery"] = "imageres.dll,-1022",
        ["activation"] = "slui.exe,0",
        ["about"] = "imageres.dll,-81",
        ["nightlight"] = "imageres.dll,-101",
        ["mic"] = "SndVol.exe,0",
    };

    private Style? NativeIconTileStyle() =>
        TryFindResource("IconTileNative") as Style ?? TryFindResource("IconTile") as Style;

    private void ApplyNativeIconImage(Border box, ImageSource src)
    {
        if (NativeIconTileStyle() is Style st)
            box.Style = st;
        var image = new Image
        {
            Source = src,
            Width = NativeIconImageSize,
            Height = NativeIconImageSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        box.Child = image;
    }

    /// <summary>Asynchronously loads a Windows shell icon via <see cref="FileIcons.GetAsync"/> and displays it on an IconTileNative border.</summary>
    public void SetWinIcon(Border box, string spec)
    {
        if (box == null || string.IsNullOrWhiteSpace(spec)) return;
        if (FileIcons.TryGetCached(spec, out var cached))
        {
            if (cached != null) ApplyNativeIconImage(box, cached);
            return;
        }
        _ = FileIcons.GetAsync(spec).ContinueWith(t =>
        {
            if (t.Status != TaskStatus.RanToCompletion || t.Result == null) return;
            ApplyNativeIconImage(box, t.Result);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
