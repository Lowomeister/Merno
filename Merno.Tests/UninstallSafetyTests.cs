// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Удалятор из HKCU/HKLM не должен запускаться по сетевому пути и от администратора, если он лежит
/// в папке пользователя.
/// </summary>
[Collection("System operation")]
public class UninstallSafetyTests
{
    [Theory]
    [InlineData("MsiExec.exe /I{12345678-1234-1234-1234-123456789012}", true)]
    [InlineData("\"C:\\Windows\\System32\\msiexec.exe\" /I{12345678-1234-1234-1234-123456789012}", true)]
    [InlineData("msiexec /x {12345678-1234-1234-1234-123456789012}", true)]
    [InlineData("notepad.exe /I{1234}", false)]
    [InlineData("\"C:\\Program Files\\App\\unins000.exe\" /S", false)]
    public void OnlyMsiexecGetsTheInstallToRemoveRewrite(string cmd, bool expected) =>
        Assert.Equal(expected, Uninstall.IsMsiExec(cmd));

    [Fact]
    public void SystemMsiexecIsTrustedButTempFileIsNot()
    {
        string msi = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        Assert.True(Uninstall.TrustedUninstaller(msi));

        string temp = Path.Combine(Path.GetTempPath(), "merno-uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(temp, "not a real exe");
        try { Assert.False(Uninstall.TrustedUninstaller(temp)); }
        finally { try { File.Delete(temp); } catch { } }
    }

    [Fact]
    public void NetworkUninstallerIsRejectedBeforeAnyFileAccess()
    {
        var app = new InstalledApp
        {
            Name = "Сетевая программа",
            UninstallCmd = @"\\127.0.0.1\share\uninstall.exe /S",
            PerUser = true
        };

        var (ok, error) = Uninstall.Remove(app);

        Assert.False(ok);
        Assert.Contains("сетевой", error);
    }
}
