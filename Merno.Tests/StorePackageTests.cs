// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// AppxManifest.xml из HKCU Repository разбирается администратором. Читаем его только из настоящей
/// защищённой папки пакета (WindowsApps\&lt;полное имя&gt; или SystemApps\&lt;семейство&gt;).
/// </summary>
public class StorePackageTests
{
    const string Full = "Microsoft.TestApp_8wekyb3d8bbwe";
    const string Family = "Microsoft.TestApp_8wekyb3d8bbwe";

    static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static string Windows => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    [Fact]
    public void RealWindowsAppsFolderIsAllowed() =>
        Assert.True(Startup.InProtectedPackageRoot(Path.Combine(ProgramFiles, "WindowsApps", Full), Full, Family));

    [Fact]
    public void RealSystemAppsFolderIsAllowed() =>
        Assert.True(Startup.InProtectedPackageRoot(Path.Combine(Windows, "SystemApps", Family), Full, Family));

    [Fact]
    public void UserFolderIsRejected()
    {
        string fake = Path.Combine(Path.GetTempPath(), "WindowsApps", Full);
        Assert.False(Startup.InProtectedPackageRoot(fake, Full, Family));
    }

    [Fact]
    public void OtherPackageFolderIsRejected() =>
        Assert.False(Startup.InProtectedPackageRoot(Path.Combine(ProgramFiles, "WindowsApps", "Microsoft.Other_8wekyb3d8bbwe"), Full, Family));

    [Theory]
    [InlineData(@"\\server\share\WindowsApps\x")]
    [InlineData("relative\\path")]
    [InlineData(@"C:\Program Files\WindowsApps\..\..\Users\Public")]
    public void NetworkRelativeAndTraversalFoldersAreRejected(string dir) =>
        Assert.False(Startup.InProtectedPackageRoot(dir, Full, Family));

    [Fact]
    public void InvalidPackageNamesAreRejected()
    {
        string good = Path.Combine(ProgramFiles, "WindowsApps", Full);
        Assert.False(Startup.InProtectedPackageRoot(good, "..", Family));
        Assert.False(Startup.InProtectedPackageRoot(good, Full, ".."));
        Assert.False(Startup.InProtectedPackageRoot(good, "", Family));
    }
}
