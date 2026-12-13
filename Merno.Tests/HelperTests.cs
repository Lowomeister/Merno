// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

/// <summary>Администратор разбирает значки/описания только из защищённых папок; остальное — helper без прав.</summary>
public class HelperTests
{
    [Fact]
    public void SystemFoldersAreParsedByAdmin()
    {
        Assert.True(Helper.IsSystemPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "App", "app.exe")));
        Assert.True(Helper.IsSystemPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe")));
    }

    [Fact]
    public void UserFolderAndLookalikeAreNotSystem()
    {
        Assert.False(Helper.IsSystemPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "App", "app.exe")));
        Assert.False(Helper.IsSystemPath(Path.Combine(Path.GetTempPath(), "app.exe")));
        Assert.False(Helper.IsSystemPath(@"C:\Program FilesEvil\app.exe"));
        Assert.False(Helper.IsSystemPath(@"app.exe"));
        Assert.False(Helper.IsSystemPath(null));
    }
}
