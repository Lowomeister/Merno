// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class ForcedUninstallTests
{
    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\Windows", true)]
    [InlineData(@"C:\Windows\System32", true)]
    [InlineData(@"C:\Windows\System32\drivers", true)]
    [InlineData(@"D:\Windows", true)]
    [InlineData(@"D:\Windows\System32\kernel32.dll", true)]
    [InlineData(@"C:\Program Files", true)]
    [InlineData(@"C:\Program Files (x86)", true)]
    [InlineData(@"C:\Program Files\WindowsApps", true)]
    [InlineData(@"C:\Program Files\WindowsApps\SomePkg", true)]
    [InlineData(@"C:\Program Files\Windows Defender", true)]
    [InlineData(@"C:\Program Files\Windows NT", true)]
    [InlineData(@"C:\Program Files\Common Files\Microsoft Shared", true)]
    [InlineData(@"C:\Program Files (x86)\Common Files\Microsoft Shared\DAO", true)]
    [InlineData(@"C:\ProgramData", true)]
    [InlineData(@"C:\ProgramData\Microsoft", true)]
    [InlineData(@"C:\ProgramData\Microsoft\Windows", true)]
    [InlineData(@"C:\Users", true)]
    [InlineData(@"C:\Users\SomeOtherAccount_12345\Documents", true)]
    [InlineData(@"\\server\share\App", true)]
    [InlineData(@"relative\path\App", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData(@"C:\Program Files\AcmeDemoApp", false)]
    [InlineData(@"D:\Games\MyCustomGame", false)]
    public void IsProtectedSystemPathBlocksSystemAndRootPaths(string path, bool expected)
    {
        Assert.Equal(expected, SafeFs.IsProtectedSystemPath(path));
    }

    [Theory]
    [InlineData("Microsoft", true)]
    [InlineData("Microsoft Corporation", true)]
    [InlineData("Google", true)]
    [InlineData("Google LLC", true)]
    [InlineData("Windows", true)]
    [InlineData("Apple", true)]
    [InlineData("Apple Inc.", true)]
    [InlineData("Adobe", true)]
    [InlineData("NVIDIA", true)]
    [InlineData("Intel", true)]
    [InlineData("AMD", true)]
    [InlineData("Realtek", true)]
    [InlineData("Oracle", true)]
    [InlineData("Common Files", true)]
    [InlineData("Merno", true)]
    [InlineData("AcmeStudio", false)]
    [InlineData("MyCoolApp", false)]
    public void IsProtectedVendorRootProtectsSharedVendors(string name, bool expected)
    {
        Assert.Equal(expected, Leftovers.IsProtectedVendorRoot(name));
    }

    [Theory]
    [InlineData("HKLM", @"SOFTWARE\Microsoft", null, false)]
    [InlineData("HKCU", @"SOFTWARE\Microsoft\MyApp", null, false)]
    [InlineData("HKLM", @"SOFTWARE\Google", null, false)]
    [InlineData("HKCU", @"SOFTWARE\Google\Chrome", null, false)]
    [InlineData("HKLM", @"SOFTWARE\Windows", null, false)]
    [InlineData("HKLM", @"SOFTWARE\Apple\Mobile Device Support", null, false)]
    [InlineData("HKLM", @"SOFTWARE\Adobe\Photoshop", null, false)]
    [InlineData("HKLM", @"SOFTWARE\NVIDIA", null, false)]
    [InlineData("HKLM", @"SOFTWARE\Acme\MyApp\TooDeep", null, false)]
    [InlineData("HKCU", @"SOFTWARE\Acme\..\Microsoft", null, false)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", null, false)]
    [InlineData("HKCU", @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", null, false)]
    [InlineData("HKCU", @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", @"C:\Program Files\Acme\app.exe.FriendlyAppName", true)]
    [InlineData("HKLM", @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", @"C:\Program Files\Acme\app.exe.FriendlyAppName", false)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\acmeapp.exe", null, true)]
    [InlineData("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\acmeapp.exe", null, true)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\acmeapp.exe\Nested", null, false)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\readme.txt", null, false)]
    [InlineData("HKCU", @"SOFTWARE\Acme\MyCoolApp", null, true)]
    [InlineData("HKLM", @"SOFTWARE\Acme\MyCoolApp", null, true)]
    [InlineData("HKLM", @"SOFTWARE\WOW6432Node\Acme\MyCoolApp", null, true)]
    [InlineData("HKCU", @"SOFTWARE\WOW6432Node\Acme\MyCoolApp", null, false)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MyCoolApp", null, true)]
    public void IsSafeDeepLeftoverRegistryPathEnforcesStrictRules(string hive, string path, string valueName, bool expected)
    {
        Assert.Equal(expected, Leftovers.IsSafeDeepLeftoverRegistryPath(hive, path, valueName));
    }

    [Theory]
    [InlineData("MyCoolApp", "MyCoolApp", null, ForcedMatchKind.Exact)]
    [InlineData("MyCoolApp", "MyCoolApp 2.4.1", null, ForcedMatchKind.Exact)]
    [InlineData("MyCoolApp", "MyCoolApp (64-bit)", null, ForcedMatchKind.Exact)]
    [InlineData("Acme MyCoolApp", "MyCoolApp", "Acme", ForcedMatchKind.Exact)]
    [InlineData("MyCoolAppHelper", "MyCoolApp", "Acme", ForcedMatchKind.Ambiguous)]
    [InlineData("MyCoolApp Beta", "MyCoolApp", null, ForcedMatchKind.Ambiguous)]
    [InlineData("OtherThing", "MyCoolApp", null, ForcedMatchKind.Ambiguous)]
    public void ClassifyLeftoverMatchDistinguishesExactAndAmbiguous(string candidate, string appName, string publisher, ForcedMatchKind expected)
    {
        Assert.Equal(expected, Leftovers.ClassifyLeftoverMatch(candidate, appName, publisher));
    }

    [Fact]
    public void ForcedUninstallItemDefaultsExactCheckedAndAmbiguousUnchecked()
    {
        var exact = new ForcedUninstallItem
        {
            Kind = ForcedItemKind.LeftoverDir,
            Target = @"C:\Users\Test\AppData\Roaming\MyCoolApp",
            DisplayName = "MyCoolApp",
            MatchKind = ForcedMatchKind.Exact
        };
        var ambiguous = new ForcedUninstallItem
        {
            Kind = ForcedItemKind.LeftoverDir,
            Target = @"C:\Users\Test\AppData\Roaming\MyCoolAppOld",
            DisplayName = "MyCoolAppOld",
            MatchKind = ForcedMatchKind.Ambiguous
        };

        Assert.True(exact.SelectedByDefault);
        Assert.False(ambiguous.SelectedByDefault);
    }

    [Fact]
    public void IsValidPendingDeletePathAcceptsFixedNonSystemWithoutReparsePoints()
    {
        Assert.True(SafeFs.IsValidPendingDeletePath(
            @"C:\Program Files\AcmeApp\locked.dll",
            driveType: _ => DriveType.Fixed,
            isSystemPath: _ => false,
            hasReparsePoint: _ => false));
    }

    [Theory]
    [InlineData(DriveType.Network)]
    [InlineData(DriveType.Removable)]
    [InlineData(DriveType.CDRom)]
    [InlineData(DriveType.Unknown)]
    [InlineData(DriveType.NoRootDirectory)]
    public void IsValidPendingDeletePathRejectsNonFixedDrives(DriveType type)
    {
        Assert.False(SafeFs.IsValidPendingDeletePath(
            @"E:\Apps\AcmeApp\locked.dll",
            driveType: _ => type,
            isSystemPath: _ => false,
            hasReparsePoint: _ => false));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\kernel32.dll")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\")]
    [InlineData(@"\\server\share\file.dll")]
    [InlineData(@"C:\Apps\AcmeApp\file.dll:stream")]
    [InlineData(@"C:\Apps\AcmeApp\..\Windows\file.dll")]
    [InlineData(@"C:\Apps\AcmeApp\trailing.\file.dll")]
    [InlineData(@"C:\Apps\AcmeApp\trailing \file.dll")]
    [InlineData(@"relative\file.dll")]
    [InlineData("")]
    public void IsValidPendingDeletePathRejectsUnsafePaths(string path)
    {
        Assert.False(SafeFs.IsValidPendingDeletePath(
            path,
            driveType: _ => DriveType.Fixed,
            isSystemPath: SafeFs.IsProtectedSystemPath,
            hasReparsePoint: _ => false));
    }

    [Fact]
    public void IsValidPendingDeletePathRejectsSymlinksAndReparsePoints()
    {
        Assert.False(SafeFs.IsValidPendingDeletePath(
            @"C:\Program Files\AcmeApp\symlink.dll",
            driveType: _ => DriveType.Fixed,
            isSystemPath: _ => false,
            hasReparsePoint: _ => true));
    }

    [Fact]
    public void RestorePointPolicyRequiresRestorePointForForcedUninstall()
    {
        Assert.True(RestorePointPolicy.ShouldCreate(RestorePointOperation.ForcedUninstall));
    }

    [Fact]
    public void ShouldOfferForcedUninstallOnlyWhenStandardRemovalDidNotSucceed()
    {
        Assert.False(Uninstall.ShouldOfferForcedUninstall(true, "\"C:\\App\\unins.exe\"", null));
        Assert.True(Uninstall.ShouldOfferForcedUninstall(false, "", null));
        Assert.True(Uninstall.ShouldOfferForcedUninstall(false, "\"C:\\App\\missing.exe\"", "Не найден файл удаления"));
    }

    [Fact]
    public void IsProtectedSystemPathBlocksUserProfileRootFolders()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.True(SafeFs.IsProtectedSystemPath(Path.Combine(profile, "Desktop")));
        Assert.True(SafeFs.IsProtectedSystemPath(Path.Combine(profile, "Documents")));
        Assert.True(SafeFs.IsProtectedSystemPath(Path.Combine(profile, "Downloads")));
        Assert.True(SafeFs.IsProtectedSystemPath(Path.Combine(profile, "AppData")));
    }

    [Theory]
    [InlineData(@"C:\ProgramData\Microsoft")]
    [InlineData(@"C:\Program Files\AcmeDemoApp")]
    [InlineData(@"C:\Windows\Temp\AcmeDemoApp")]
    public void IsAllowedDeepLeftoverDirRejectsNonLeftoverAndVendorDirs(string path)
    {
        Assert.False(Leftovers.IsAllowedDeepLeftoverDir(path));
    }

    [Fact]
    public void RebootRequiredNoticeMatchesSpecificationAndHasNoEmDash()
    {
        Assert.Equal("Требуется перезагрузка для завершения удаления", Uninstall.RebootRequiredNotice);
        Assert.DoesNotContain('—', Uninstall.RebootRequiredNotice);
    }
}
