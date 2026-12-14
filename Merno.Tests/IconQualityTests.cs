// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Merno.Core;

namespace Merno.Tests;

public class IconQualityTests
{
    [Fact]
    public void ParseExtractsQuotedAndUnquotedExePathsWithArguments()
    {
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
        if (!File.Exists(notepad)) return;

        var (f1, i1) = FileIcons.Parse($"\"{notepad}\" /A");
        Assert.Equal(notepad, f1, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(0, i1);

        var (f2, i2) = FileIcons.Parse($"{notepad} --silent");
        Assert.Equal(notepad, f2, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(0, i2);

        var (f3, i3) = FileIcons.Parse($"\"{notepad}\",-101");
        Assert.Equal(notepad, f3, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(-101, i3);
    }

    [Fact]
    public void FileIconsGetReturnsHighResBitmapForSystemExe()
    {
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
        if (!File.Exists(notepad)) return;

        var img = FileIcons.Get(notepad) as BitmapSource;
        Assert.NotNull(img);
        Assert.True(img!.PixelWidth >= 48, $"Expected >= 48px icon, got {img.PixelWidth}x{img.PixelHeight}");
    }

    [Fact]
    public void AppxLogoPrefers48To64UnplatedOverTiny16()
    {
        var dir = Path.Combine(Path.GetTempPath(), "merno-logo-" + Guid.NewGuid().ToString("N"));
        var assets = Path.Combine(dir, "Assets");
        Directory.CreateDirectory(assets);
        try
        {
            foreach (var name in new[]
            {
                "AppList.targetsize-16.png",
                "AppList.targetsize-24.png",
                "AppList.targetsize-48.png",
                "AppList.targetsize-48_altform-unplated.png",
                "AppList.targetsize-48_contrast-black.png",
                "AppList.targetsize-256.png"
            })
            {
                File.WriteAllBytes(Path.Combine(assets, name), new byte[] { 1, 2, 3 });
            }

            var picked = FileIcons.AppxLogo(dir, @"Assets\AppList.png");
            Assert.NotNull(picked);
            Assert.EndsWith("AppList.targetsize-48_altform-unplated.png", picked, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ToHighResPngRejectsTiny16x16AndAccepts64x64()
    {
        var tiny = MakePng(16, 16);
        Assert.Null(Apps.ToHighResPng(tiny, minSize: 32));

        var hd = MakePng(64, 64);
        var result = Apps.ToHighResPng(hd, minSize: 32);
        Assert.NotNull(result);

        using var ms = new MemoryStream(result!);
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Assert.Equal(64, dec.Frames[0].PixelWidth);
    }

    static byte[] MakePng(int w, int h)
    {
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, new byte[w * h * 4], w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
