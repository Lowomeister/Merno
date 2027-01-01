// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable annotations

using Merno.Core;

namespace Merno.Tests;

public class LeftoversOrphanTests
{
    static readonly HashSet<char> FixedC = new() { 'C' };

    [Theory]
    [InlineData("\"C:\\Program Files (x86)\\My App\\unins000.exe\" /VERYSILENT", @"C:\Program Files (x86)\My App\unins000.exe")]
    [InlineData("C:\\Program Files\\My App\\Uninstall.exe /S", @"C:\Program Files\My App\Uninstall.exe")]
    [InlineData("C:\\Tools\\MyApp\\remove.exe", @"C:\Tools\MyApp\remove.exe")]
    [InlineData("\"%ProgramFiles%\\Sample App\\unins000.exe\" /SILENT", @"C:\Program Files\Sample App\unins000.exe")]
    [InlineData("%LOCALAPPDATA%\\Programs\\Demo\\uninstall.exe /quiet", @"C:\Users\Test\AppData\Local\Programs\Demo\uninstall.exe")]
    [InlineData("\"C:\\Program Files\\App\\app.exe\",0", @"C:\Program Files\App\app.exe")]
    [InlineData("\"C:\\Program Files\\App\\unclosed.exe", null)]
    [InlineData("steam://uninstall/730", null)]
    [InlineData("https://example.com/uninstall", null)]
    [InlineData("winget uninstall --product-code Test.App", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void ExtractExecutablePathHandlesQuotesArgsEnvVarsAndSchemes(string cmd, string? expected)
    {
        static string Expand(string s) => s
            .Replace("%ProgramFiles%", @"C:\Program Files", StringComparison.OrdinalIgnoreCase)
            .Replace("%LOCALAPPDATA%", @"C:\Users\Test\AppData\Local", StringComparison.OrdinalIgnoreCase);

        Assert.Equal(expected, Leftovers.ExtractExecutablePath(cmd, Expand));
    }

    [Theory]
    [InlineData("MsiExec.exe /X{12345678-1234-1234-1234-123456789012}", "MsiExec.exe", true)]
    [InlineData("\"C:\\Windows\\System32\\msiexec.exe\" /I{12345678-1234-1234-1234-123456789012}", @"C:\Windows\System32\msiexec.exe", true)]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe", true)]
    [InlineData("cmd.exe /c echo uninstall", "cmd.exe", true)]
    [InlineData("powershell.exe -Command Remove-Item", "powershell.exe", true)]
    [InlineData("pwsh.exe -File remove.ps1", "pwsh.exe", true)]
    [InlineData("wscript.exe remove.vbs", "wscript.exe", true)]
    [InlineData("cscript.exe remove.js", "cscript.exe", true)]
    [InlineData("regsvr32.exe /u foo.dll", "regsvr32.exe", true)]
    [InlineData("mshta.exe remove.hta", "mshta.exe", true)]
    [InlineData("C:\\Windows\\System32\\customuninst.exe /S", @"C:\Windows\System32\customuninst.exe", true)]
    [InlineData("\"C:\\Program Files\\MyApp\\unins000.exe\" /VERYSILENT", @"C:\Program Files\MyApp\unins000.exe", false)]
    public void IsSystemOrHostCommandProtectsSystemTools(string cmd, string exe, bool expected)
    {
        Assert.Equal(expected, Leftovers.IsSystemOrHostCommand(cmd, exe));
    }

    [Fact]
    public void OrphanDetectedWhenExeInstallLocationAndIconAreMissing()
    {
        var candidate = new UninstallCandidate
        {
            DisplayName = "Removed Demo App",
            UninstallString = "\"C:\\Program Files\\Removed Demo App\\unins000.exe\" /VERYSILENT",
            QuietUninstallString = "\"C:\\Program Files\\Removed Demo App\\unins000.exe\" /SILENT",
            InstallLocation = @"C:\Program Files\Removed Demo App",
            DisplayIcon = @"C:\Program Files\Removed Demo App\app.exe,0"
        };

        bool isOrphan = Leftovers.IsOrphanCandidate(
            candidate,
            FixedC,
            fileExists: _ => false,
            dirExists: _ => false,
            expandEnv: s => s,
            isLocalNoLinks: _ => true);

        Assert.True(isOrphan);
    }

    [Fact]
    public void ExistingUninstallerIsNotOrphan()
    {
        var candidate = new UninstallCandidate
        {
            DisplayName = "Installed App",
            UninstallString = "\"C:\\Program Files\\Installed App\\unins000.exe\" /S"
        };

        Assert.False(Leftovers.IsOrphanCandidate(
            candidate,
            FixedC,
            fileExists: p => p.EndsWith("unins000.exe", StringComparison.OrdinalIgnoreCase),
            dirExists: _ => false,
            expandEnv: s => s,
            isLocalNoLinks: _ => true));
    }

    [Fact]
    public void ExistingInstallLocationPreventsOrphanFlag()
    {
        var candidate = new UninstallCandidate
        {
            DisplayName = "Half Removed App",
            UninstallString = "\"C:\\Program Files\\Half\\unins000.exe\"",
            InstallLocation = @"C:\Program Files\Half"
        };

        Assert.False(Leftovers.IsOrphanCandidate(
            candidate,
            FixedC,
            fileExists: _ => false,
            dirExists: p => p.Equals(@"C:\Program Files\Half", StringComparison.OrdinalIgnoreCase),
            expandEnv: s => s,
            isLocalNoLinks: _ => true));
    }

    [Fact]
    public void ExistingQuietUninstallerPreventsOrphanFlag()
    {
        var candidate = new UninstallCandidate
        {
            DisplayName = "Dual Command App",
            UninstallString = "\"C:\\Program Files\\Dual\\missing.exe\"",
            QuietUninstallString = "\"C:\\Program Files\\Dual\\quiet.exe\" /S"
        };

        Assert.False(Leftovers.IsOrphanCandidate(
            candidate,
            FixedC,
            fileExists: p => p.EndsWith("quiet.exe", StringComparison.OrdinalIgnoreCase),
            dirExists: _ => false,
            expandEnv: s => s,
            isLocalNoLinks: _ => true));
    }

    [Fact]
    public void ExistingDisplayIconPreventsOrphanFlag()
    {
        var candidate = new UninstallCandidate
        {
            DisplayName = "Icon Exists App",
            UninstallString = "\"C:\\Program Files\\IconApp\\missing.exe\"",
            DisplayIcon = @"C:\Program Files\IconApp\icon.exe,0"
        };

        Assert.False(Leftovers.IsOrphanCandidate(
            candidate,
            FixedC,
            fileExists: p => p.EndsWith("icon.exe", StringComparison.OrdinalIgnoreCase),
            dirExists: _ => false,
            expandEnv: s => s,
            isLocalNoLinks: _ => true));
    }

    [Fact]
    public void EnvVarExpandedToExistingFileIsNotOrphan()
    {
        var candidate = new UninstallCandidate
        {
            DisplayName = "EnvVar App",
            UninstallString = "\"%ProgramFiles%\\EnvApp\\unins000.exe\" /S"
        };

        Assert.False(Leftovers.IsOrphanCandidate(
            candidate,
            FixedC,
            fileExists: p => p.Equals(@"C:\Program Files\EnvApp\unins000.exe", StringComparison.OrdinalIgnoreCase),
            dirExists: _ => false,
            expandEnv: s => s.Replace("%ProgramFiles%", @"C:\Program Files", StringComparison.OrdinalIgnoreCase),
            isLocalNoLinks: _ => true));
    }

    [Fact]
    public void RemovableOrDisconnectedDriveIsNeverOrphan()
    {
        var candidate = new UninstallCandidate
        {
            DisplayName = "External App",
            UninstallString = "\"E:\\Games\\External\\unins000.exe\""
        };

        Assert.False(Leftovers.IsOrphanCandidate(
            candidate,
            FixedC,
            fileExists: _ => false,
            dirExists: _ => false,
            expandEnv: s => s,
            isLocalNoLinks: _ => true));
    }

    [Theory]
    [InlineData("MsiExec.exe /X{12345678-1234-1234-1234-123456789012}")]
    [InlineData("rundll32.exe setupapi.dll,InstallHinfSection")]
    [InlineData("cmd.exe /c del foo")]
    [InlineData("powershell.exe -NoProfile -Command Exit")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"C:\\ProgramData\\Package Cache\\{ABC}\\setup.exe\" /uninstall")]
    [InlineData("steam://uninstall/570")]
    public void HostEmptyPackageCacheAndUriCommandsAreNeverOrphan(string uninstallCmd)
    {
        var candidate = new UninstallCandidate
        {
            DisplayName = "Protected App",
            UninstallString = uninstallCmd
        };

        Assert.False(Leftovers.IsOrphanCandidate(
            candidate,
            FixedC,
            fileExists: _ => false,
            dirExists: _ => false,
            expandEnv: s => s,
            isLocalNoLinks: _ => true));
    }

    [Fact]
    public void SystemAppxBundleAndRuntimeEntriesAreNeverOrphan()
    {
        string missing = "\"C:\\Program Files\\SomePkg\\unins000.exe\"";
        var cases = new[]
        {
            new UninstallCandidate { DisplayName = "Store App", UninstallString = missing, IsAppx = true },
            new UninstallCandidate { DisplayName = "Hidden Comp", UninstallString = missing, SystemComponent = 1 },
            new UninstallCandidate { DisplayName = "MSI App", UninstallString = missing, WindowsInstaller = 1 },
            new UninstallCandidate { DisplayName = "Patch Update", UninstallString = missing, ParentKeyName = "BaseApp" },
            new UninstallCandidate { DisplayName = "Hotfix", UninstallString = missing, ReleaseType = "Security Update" },
            new UninstallCandidate { DisplayName = "WiX Bundle", UninstallString = missing, BundleVersion = "1.0.0" },
            new UninstallCandidate { DisplayName = "Microsoft Visual C++ 2022", UninstallString = missing },
            new UninstallCandidate { DisplayName = "Microsoft .NET Runtime 8.0", UninstallString = missing },
            new UninstallCandidate { DisplayName = "Merno", UninstallString = missing }
        };

        foreach (var c in cases)
        {
            Assert.False(Leftovers.IsOrphanCandidate(
                c,
                FixedC,
                fileExists: _ => false,
                dirExists: _ => false,
                expandEnv: s => s,
                isLocalNoLinks: _ => true));
        }
    }

    [Theory]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MyApp", true)]
    [InlineData("HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{1234}", true)]
    [InlineData("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\UserApp", true)]
    [InlineData("HKCU", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\UserApp", false)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\", false)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\App\Nested", false)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\..\Run", false)]
    [InlineData("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Evil", false)]
    [InlineData("HKCR", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MyApp", false)]
    [InlineData(null, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MyApp", false)]
    public void IsAllowedUninstallKeyStrictlyValidatesRoots(string? hive, string? path, bool expected)
    {
        Assert.Equal(expected, Leftovers.IsAllowedUninstallKey(hive, path));
    }

    [Theory]
    [InlineData("Discord", true)]
    [InlineData("Obsidian", true)]
    [InlineData("MyCoolApp", true)]
    [InlineData("Microsoft", false)]
    [InlineData("Windows", false)]
    [InlineData("System32", false)]
    [InlineData("Temp", false)]
    [InlineData("Cache", false)]
    [InlineData("App", false)]
    [InlineData("a", false)]
    [InlineData("..", false)]
    [InlineData("Foo\\Bar", false)]
    [InlineData("", false)]
    public void IsSafeAppFolderNameRejectsGenericAndUnsafeNames(string name, bool expected)
    {
        Assert.Equal(expected, Leftovers.IsSafeAppFolderName(name));
    }

    [Theory]
    [InlineData("MyCoolApp", true)]
    [InlineData("Acme\\MyCoolApp", true)]
    [InlineData("Microsoft\\MyCoolApp", false)]
    [InlineData("Google\\Chrome", false)]
    [InlineData("Windows", false)]
    [InlineData("Classes\\CLSID", false)]
    [InlineData("Vendor\\App\\TooDeep", false)]
    [InlineData("Vendor\\..\\Other", false)]
    public void IsSafeAppRegistrySubKeyRejectsSystemAndDeepKeys(string subKey, bool expected)
    {
        Assert.Equal(expected, Leftovers.IsSafeAppRegistrySubKey(subKey));
    }
}
