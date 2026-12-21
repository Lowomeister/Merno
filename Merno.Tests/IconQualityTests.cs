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

        var (f4, i4) = FileIcons.Parse($"\"{notepad},0\"");
        Assert.Equal(notepad, f4, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(0, i4);

        var (f5, i5) = FileIcons.Parse($"@\"{notepad}\",-2");
        Assert.Equal(notepad, f5, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(-2, i5);

        var (f6, i6) = FileIcons.Parse("shell32.dll,-4");
        Assert.NotNull(f6);
        Assert.EndsWith("shell32.dll", f6, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(-4, i6);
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

    [Theory]
    [InlineData("explorer.exe,0")]
    [InlineData("imageres.dll,-25")]
    [InlineData("imageres.dll,-1022")]
    [InlineData("ncpa.cpl,0")]
    [InlineData("rstrui.exe,0")]
    [InlineData("msconfig.exe,0")]
    [InlineData("msinfo32.exe,0")]
    [InlineData("taskmgr.exe")]
    [InlineData("perfmon.exe")]
    public void MaintenanceTileIconSpecsResolveAsSystemPathsAndLoadBitmap(string spec)
    {
        var (file, _) = FileIcons.Parse(spec);
        // Windows Server CI runners do not ship optional client binaries such as rstrui.exe.
        string rawName = spec.Split(',')[0].Trim();
        if (string.IsNullOrEmpty(file) && string.Equals(rawName, "rstrui.exe", StringComparison.OrdinalIgnoreCase) &&
            !File.Exists(Path.Combine(Environment.SystemDirectory, rawName)))
            return;

        Assert.False(string.IsNullOrEmpty(file), $"Spec '{spec}' did not resolve to a file.");
        Assert.True(File.Exists(file), $"Resolved file '{file}' for '{spec}' does not exist.");
        Assert.True(Helper.IsSystemPath(file), $"Resolved file '{file}' for '{spec}' must be a system path for admin mode.");

        var img = FileIcons.Get(spec) as BitmapSource;
        Assert.NotNull(img);
        Assert.True(img!.PixelWidth >= 16 && img.PixelHeight >= 16, $"Icon '{spec}' has invalid size {img.PixelWidth}x{img.PixelHeight}.");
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

    [Fact]
    public void AppxLogoHandlesLeadingBackslashSubfoldersAndStrictWildcard()
    {
        var dir = Path.Combine(Path.GetTempPath(), "merno-logo-sub-" + Guid.NewGuid().ToString("N"));
        var assets = Path.Combine(dir, "Assets");
        var scale200 = Path.Combine(assets, "scale-200");
        Directory.CreateDirectory(scale200);
        try
        {
            File.WriteAllBytes(Path.Combine(assets, "AppBackground.png"), new byte[] { 1, 2, 3 });
            Assert.Null(FileIcons.AppxLogo(dir, @"\Assets\App.png"));

            File.WriteAllBytes(Path.Combine(scale200, "App.scale-200.png"), new byte[] { 1, 2, 3 });
            var picked = FileIcons.AppxLogo(dir, @"\Assets\App.png");
            Assert.NotNull(picked);
            Assert.EndsWith("App.scale-200.png", picked, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void SafeFsAllowsSafeNonSymlinkReparseTagsAndRejectsSymlinks()
    {
        Assert.True(SafeFs.IsSafeReparseTag(0xA0000003)); // IO_REPARSE_TAG_MOUNT_POINT
        Assert.True(SafeFs.IsSafeReparseTag(0x80000017)); // IO_REPARSE_TAG_WOF
        Assert.True(SafeFs.IsSafeReparseTag(0x8000001B)); // IO_REPARSE_TAG_APPEXECLINK
        Assert.True(SafeFs.IsSafeReparseTag(0x9000001A)); // IO_REPARSE_TAG_CLOUD
        Assert.True(SafeFs.IsSafeReparseTag(0x9000301A)); // IO_REPARSE_TAG_CLOUD_*

        Assert.False(SafeFs.IsSafeReparseTag(0xA000000C)); // IO_REPARSE_TAG_SYMLINK
        Assert.False(SafeFs.IsSafeReparseTag(0x12345678)); // unknown tag
    }

    [Fact]
    public void SafeRedirectUriAllowsPublicHttpsAndBlocksHttpAndPrivateHosts()
    {
        Assert.True(Apps.IsSafeRedirectUri(new Uri("https://example.com/icon.png")));
        Assert.False(Apps.IsSafeRedirectUri(new Uri("http://example.com/icon.png")));
        Assert.False(Apps.IsSafeRedirectUri(new Uri("https://localhost/icon.png")));
        Assert.False(Apps.IsSafeRedirectUri(new Uri("https://127.0.0.1/icon.png")));
        Assert.False(Apps.IsSafeRedirectUri(new Uri("https://10.0.0.1/icon.png")));
        Assert.False(Apps.IsSafeRedirectUri(new Uri("https://172.16.0.1/icon.png")));
        Assert.False(Apps.IsSafeRedirectUri(new Uri("https://192.168.1.1/icon.png")));
        Assert.False(Apps.IsSafeRedirectUri(new Uri("https://169.254.169.254/latest")));
        Assert.False(Apps.IsSafeRedirectUri(new Uri("https://[::1]/icon.png")));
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
