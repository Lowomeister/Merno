// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Пути из реестра: известные переменные, локальный диск и отсутствие symlink в компонентах.
/// </summary>
public class TrustedPathsTests
{
    [Fact]
    public void SystemVariablesAreExpandedForExistingFile()
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        var expanded = TrustedPaths.FromSystem(@"%SystemRoot%\explorer.exe");
        Assert.Equal(Path.GetFullPath(explorer), expanded, ignoreCase: true);
    }

    [Fact]
    public void UserPathUsesOnlyKnownVariables()
    {
        Assert.NotNull(TrustedPaths.FromUser(@"%TEMP%"));
        Assert.Null(TrustedPaths.FromSystem(@"%LOCALAPPDATA%\Temp"));
        Assert.Null(TrustedPaths.FromUser(@"%NOT_A_KNOWN_VARIABLE%\file.exe"));
    }

    [Theory]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData(@"app.exe")]
    [InlineData(@"C:relative.exe")]
    [InlineData("")]
    public void NetworkRelativeAndEmptyPathsAreRejected(string path) =>
        Assert.Null(TrustedPaths.FromUser(path));

    [Fact]
    public void NormalTempPathHasNoLinks()
    {
        Assert.True(SafeFs.IsLocalNoLinks(Path.GetTempPath()));
    }

    [Fact]
    public void SymlinkInComponentsIsRejected()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-links-" + Guid.NewGuid().ToString("N"));
        string target = Path.Combine(root, "target");
        string link = Path.Combine(root, "link");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "file.txt"), "x");
        try
        {
            try { Directory.CreateSymbolicLink(link, target); }
            catch (IOException) { return; }       // нет прав на symlink — проверка не запускается
            catch (UnauthorizedAccessException) { return; }
            Assert.False(SafeFs.IsLocalNoLinks(Path.Combine(link, "file.txt")));
            Assert.Null(TrustedPaths.FromUser(Path.Combine(link, "file.txt")));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
