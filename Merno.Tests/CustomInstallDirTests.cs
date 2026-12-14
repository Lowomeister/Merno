// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class CustomInstallDirTests
{
    [Fact]
    public void ResolveInstallDirFromFallsBackToDefaultWhenMissingOrInvalid()
    {
        const string fallback = @"C:\Program Files\Merno";
        Assert.Equal(fallback, ProtectedCode.ResolveInstallDirFrom(null, fallback));
        Assert.Equal(fallback, ProtectedCode.ResolveInstallDirFrom("", fallback));
        Assert.Equal(fallback, ProtectedCode.ResolveInstallDirFrom("   ", fallback));
        Assert.Equal(fallback, ProtectedCode.ResolveInstallDirFrom(@"C:\", fallback));
        Assert.Equal(fallback, ProtectedCode.ResolveInstallDirFrom(@"\\server\share\Merno", fallback));
        Assert.Equal(fallback, ProtectedCode.ResolveInstallDirFrom(Environment.GetFolderPath(Environment.SpecialFolder.Windows), fallback));
        Assert.Equal(fallback, ProtectedCode.ResolveInstallDirFrom(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), fallback));
    }

    [Fact]
    public void ResolveInstallDirFromAcceptsAndNormalizesValidCustomPath()
    {
        const string fallback = @"C:\Program Files\Merno";
        string drive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        string custom = Path.Combine(drive, "Apps", "Merno");

        Assert.Equal(custom, ProtectedCode.ResolveInstallDirFrom(custom, fallback));
        Assert.Equal(custom, ProtectedCode.ResolveInstallDirFrom($"  \"{custom}\\\"  ", fallback));
    }

    [Fact]
    public void IsValidCustomInstallDirRejectsUnsafeTargets()
    {
        string drive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? users = Directory.GetParent(profile)?.FullName;

        Assert.False(ProtectedCode.IsValidCustomInstallDir(null));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(""));
        Assert.False(ProtectedCode.IsValidCustomInstallDir("Merno"));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(drive));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(@"\\server\share\Merno"));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(win));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(Path.Combine(win, "Merno")));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(pf));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(pf86));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(pd));
        Assert.False(ProtectedCode.IsValidCustomInstallDir(profile));
        if (!string.IsNullOrEmpty(users))
            Assert.False(ProtectedCode.IsValidCustomInstallDir(users));

        // Valid subfolders on local drive are accepted
        Assert.True(ProtectedCode.IsValidCustomInstallDir(Path.Combine(drive, "Programs", "Merno")));
        Assert.True(ProtectedCode.IsValidCustomInstallDir(Path.Combine(pf, "Merno")));
    }

    [Fact]
    public void IsTrustedInstalledFileRejectsUntrustedTempDirAndOutsideFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "merno-custom-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string exe = Path.Combine(tempDir, "Merno.exe");
        try
        {
            File.WriteAllText(exe, "stub");
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            // User-writable temp folder must never pass protected ACL check
            Assert.False(ProtectedCode.IsTrustedInstalledFile(exe, tempDir, pf));
            Assert.False(ProtectedCode.IsTrustedInstalledFile(null, tempDir, pf));

            // Trusted system root with protected ACL (C:\Windows) accepts its own trusted file
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string notepad = Path.Combine(win, "notepad.exe");
            if (File.Exists(notepad))
            {
                Assert.True(ProtectedCode.IsTrustedInstalledFile(notepad, win, pf));
                // File outside the configured installDir must be rejected even if the file itself is trusted
                Assert.False(ProtectedCode.IsTrustedInstalledFile(notepad, Path.Combine(pf, "Merno"), pf));
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }
}
