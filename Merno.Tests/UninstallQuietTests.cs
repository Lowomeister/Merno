// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class UninstallQuietTests
{
    [Fact]
    public void MsiGetsQuietAndNoRestartArguments()
    {
        string args = Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Msi, @"/X{12345678-1234-1234-1234-123456789012}");

        Assert.EndsWith("/qn /norestart", args);
        Assert.Contains(@"/X{12345678-1234-1234-1234-123456789012}", args);
    }

    [Fact]
    public void AlreadySilentArgumentsAreNotDuplicated()
    {
        Assert.Equal("/X{GUID} /qn /norestart",
            Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Msi, "/X{GUID} /qn /norestart"));
        string inno = Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.InnoSetup, @"""C:\x\unins000.exe"" /SILENT");
        Assert.DoesNotContain("/SILENT", inno);
        Assert.Contains("/VERYSILENT", inno);
        Assert.Contains("/SUPPRESSMSGBOXES", inno);
        Assert.Equal("/S", Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Nsis, "/S"));
        Assert.Equal("--uninstall --silent",
            Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Squirrel, "--uninstall --silent"));
    }

    [Fact]
    public void InnoNsisAndSquirrelGetTheirOwnSilentSwitches()
    {
        Assert.Contains("/VERYSILENT", Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.InnoSetup, ""));
        Assert.Contains("/SUPPRESSMSGBOXES", Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.InnoSetup, ""));

        Assert.Equal("/S", Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Nsis, "").Trim());
        Assert.Equal("--uninstall --silent",
            Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Squirrel, "--uninstall"));
    }

    [Fact]
    public void UnknownInstallerArgumentsAreLeftAlone()
    {
        Assert.Equal("/custom value", Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Unknown, " /custom value"));
    }

    [Fact]
    public void CustomUninstallerNamedUninstallExeIsNotMistakenForNsis()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-test-family-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string exe = Path.Combine(dir, "uninstall.exe");
            File.WriteAllText(exe, "custom uninstaller without installer markers");

            Assert.Equal(Uninstall.UninstallerFamily.Unknown, Uninstall.DetectUninstallerFamily(exe, "/silent"));
            Assert.Equal("/silent", Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Unknown, "/silent"));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void NsisMarkerInFileIsRecognizedWithoutTrustingItsName()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-test-family-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string exe = Path.Combine(dir, "custom-name.exe");
            File.WriteAllText(exe, "MZ fake installer with Nullsoft Install System marker");

            Assert.Equal(Uninstall.UninstallerFamily.Nsis, Uninstall.DetectUninstallerFamily(exe, ""));
            Assert.Equal("/S", Uninstall.AddSilentArguments(Uninstall.UninstallerFamily.Nsis, "").Trim());
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void InnoSidecarDatAndMarkerWinOverNsisSubstring()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-test-family-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string exe = Path.Combine(dir, "unins000.exe");
            File.WriteAllText(exe, "MZ fake Inno Setup uninstaller with Nullsoft stub text");
            File.WriteAllText(Path.Combine(dir, "unins000.dat"), "");

            Assert.Equal(Uninstall.UninstallerFamily.InnoSetup, Uninstall.DetectUninstallerFamily(exe, ""));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Theory]
    [InlineData(true, true, false, true)]   // тихая команда отличалась, программа осталась → пробуем обычное окно
    [InlineData(false, true, false, false)] // уже обычный запуск — второй раз не надо
    [InlineData(true, false, false, false)] // тихий вариант не отличался от обычного — повтор бессмысленен
    [InlineData(true, true, true, false)]   // программа уже удалена
    public void InteractiveRetryOnlyWhenQuietInvocationChangedAndFailed(bool quiet, bool changed, bool removed, bool expected) =>
        Assert.Equal(expected, Uninstall.ShouldRetryInteractive(quiet, changed, removed));

    [Theory]
    [InlineData("steam://uninstall/730", true)]
    [InlineData(" STEAM://UNINSTALL/108600 ", true)]
    [InlineData("https://store.steampowered.com/", false)]
    [InlineData("steam://uninstall/730 & calc", false)]
    [InlineData("steam://run/730", false)]
    [InlineData("", false)]
    public void OnlyExactSteamUninstallUrlsUseTheSteamDelegation(string args, bool expected) =>
        Assert.Equal(expected, Uninstall.IsSteamUninstallArgs(args));

    [Theory]
    [InlineData("Microsoft.LanguageExperiencePackru-RU", true)]
    [InlineData("Microsoft.Ink.Handwriting.Main.en-US.1.0.1", true)]
    [InlineData("Microsoft.WinAppRuntime.DDLM.5001.373.1736.0-x6", true)]
    [InlineData("MicrosoftCorporationII.WinAppRuntime.Singleton", true)]
    [InlineData("Microsoft.WidgetsPlatformRuntime", true)]
    [InlineData("Microsoft.XboxIdentityProvider", true)]
    [InlineData("Microsoft.Xbox.TCUI", true)]
    [InlineData("Microsoft.HEVCVideoExtension", true)]
    [InlineData("Microsoft.GamingApp", false)]        // встроенный Xbox удаляется своей вкладкой
    [InlineData("Microsoft.WindowsNotepad", false)]  // Блокнот можно удалить из «Приложений Windows»
    [InlineData("Claude", false)]
    public void SystemAppxComponentsAreProtectedFromGenericUninstall(string package, bool expected) =>
        Assert.Equal(expected, Uninstall.IsProtectedAppx(package));

    [Fact]
    public void MsiAndSquirrelAreRecognizedByTheirCommandLine()
    {
        Assert.Equal(Uninstall.UninstallerFamily.Msi, Uninstall.DetectUninstallerFamily("msiexec.exe", "/X{GUID}"));
        Assert.Equal(Uninstall.UninstallerFamily.Squirrel, Uninstall.DetectUninstallerFamily(@"C:\App\Update.exe", "--uninstall"));
        Assert.Equal(Uninstall.UninstallerFamily.Unknown, Uninstall.DetectUninstallerFamily(@"C:\App\Update.exe", "--processStart"));
    }

    [Fact]
    public void SameUninstallerFromTwoRegistryViewsIsLaunchedOnlyOnce()
    {
        var entries = new[]
        {
            new InstalledApp { Name = "Brave", UninstallCmd = @"""C:\Users\me\AppData\Local\BraveSoftware\Update.exe"" --uninstall" },
            new InstalledApp { Name = "Brave", UninstallCmd = @"""c:\users\me\appdata\local\bravesoftware\update.exe""  --uninstall",
                QuietUninstallCmd = @"""C:\Users\me\AppData\Local\BraveSoftware\Update.exe"" --uninstall --silent" },
            new InstalledApp { Name = "Brave Beta", UninstallCmd = @"""C:\Users\me\AppData\Local\BraveSoftware\Update.exe"" --uninstall-beta" }
        };

        var targets = Apps.DeduplicateUninstallTargets(entries);

        Assert.Equal(2, targets.Count);
        Assert.Equal("Brave", targets[0].Name);
        Assert.Contains("--silent", targets[0].QuietUninstallCmd);
        Assert.Equal("Brave Beta", targets[1].Name);
    }

    [Theory]
    [InlineData("unins000.exe", true)]
    [InlineData("uninstall.exe", true)]
    [InlineData("Au_.exe", true)]
    [InlineData("_iu14D2N.tmp", true)]
    [InlineData("chrome.exe", false)]
    [InlineData("Discord.exe", false)]
    public void UninstallerNamesAreRecognized(string name, bool expected) =>
        Assert.Equal(expected, Uninstall.LooksLikeUninstaller(name));

    [Fact]
    public void FolderWithOnlyUninstallerLeftoverDoesNotCountAsInstalledApp()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-test-diskdetect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "unins000.exe"), "leftover");
            Assert.False(Apps.HasApplicationExecutable(dir));

            File.WriteAllText(Path.Combine(dir, "notepad++.exe"), "app");
            Assert.True(Apps.HasApplicationExecutable(dir));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    [Fact]
    public void ShortcutToDeletedExecutableIsNotCountedAsInstalledApp()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-test-shortcut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, "app.exe");
        string lnk = Path.Combine(dir, "App.lnk");
        try
        {
            File.WriteAllText(target, "test");
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;   // WSH отсутствует — проверять нечего
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(lnk);
            shortcut.TargetPath = target;
            shortcut.Save();

            Assert.True(Apps.ShortcutTargetExists(lnk));
            File.Delete(target);
            Assert.False(Apps.ShortcutTargetExists(lnk));
        }
        finally
        {
            try { if (File.Exists(lnk)) File.Delete(lnk); } catch { }
            try { if (File.Exists(target)) File.Delete(target); } catch { }
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
