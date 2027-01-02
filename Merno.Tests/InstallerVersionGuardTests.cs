// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;

namespace Merno.Tests;

// Контракт скрипта Inno Setup. Проверяем точки входа без запуска установщика с правами администратора.
public sealed class InstallerVersionGuardTests
{
    private static string Section(string from, string to)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Merno.sln"))) root = root.Parent;
        Assert.NotNull(root);
        string script = File.ReadAllText(Path.Combine(root.FullName, "tools", "installer", "Merno.iss"));
        int start = script.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, from);
        int end = script.IndexOf(to, start + from.Length, StringComparison.Ordinal);
        Assert.True(end > start, to);
        return script[start..end];
    }

    [Fact]
    public void BundledInstallChecksBothDirectoriesEvenInSilentMode()
    {
        var prepare = Section("function PrepareToInstall(", "function NextButtonClick(");
        Assert.Contains("CheckInstallVersion(ExpandConstant('{app}'), '{#MernoVer}')", prepare);
        Assert.DoesNotContain("ShouldCheckOnline", prepare);
        Assert.DoesNotContain("WizardSilent", prepare);

        var guard = Section("function CheckInstallVersion(", "function TryInstallLatestOnline(");
        Assert.Contains("CheckDirectoryVersion(TargetDir, Candidate)", guard);
        Assert.Contains("CheckDirectoryVersion(OldDir, Candidate)", guard);
        var compare = Section("function CheckDirectoryVersion(", "function CheckInstallVersion(");
        Assert.Contains(@"\current.txt", compare);
        Assert.Contains("ComparePackedVersion(InstalledPacked, CandidatePacked) > 0", compare);
        Assert.Contains("CustomMessage('VersionUnknown')", compare);
    }

    [Fact]
    public void DownloadedInstallerCannotFallBackAfterLaunchAttempt()
    {
        var before = Section("function TryInstallLatestOnline(", "if Exec(LatestExe,");
        Assert.Contains("CheckInstallVersion(TargetDir, LatestVer)", before);
        Assert.Contains("Result := OnlineFailed;", before);
        var after = Section("if Exec(LatestExe,", "function ParamValue(");
        Assert.DoesNotContain("Result := UseBundled", after);
        Assert.Contains("Result := OnlineInstalled;", after);
        var failed = Section("if Outcome = OnlineFailed then", "if CancelRequested then");
        Assert.Contains("Result := False;", failed);
        Assert.Contains("exit;", failed);
    }
}
