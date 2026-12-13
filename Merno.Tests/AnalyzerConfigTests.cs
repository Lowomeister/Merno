// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;

namespace Merno.Tests;

public class AnalyzerConfigTests
{
    private static string RepoFile(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Merno.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string path = Path.Combine(dir!.FullName, name);
        Assert.True(File.Exists(path), $"{name} не найден в корне репозитория");
        return path;
    }

    [Fact]
    public void MinimalAnalyzerRulesStayEnabled()
    {
        string editorconfig = File.ReadAllText(RepoFile(".editorconfig"));

        foreach (var rule in new[] { "CA1001", "CA2000", "CA2213", "CA5350", "CA5351", "CA5364", "CA5394" })
            Assert.Contains($"dotnet_diagnostic.{rule}.severity = warning", editorconfig);
    }

    [Fact]
    public void HighValueAnalyzerFindingsFailTheBuild()
    {
        string props = File.ReadAllText(RepoFile("Directory.Build.props"));

        Assert.Contains("<EnableNETAnalyzers>true</EnableNETAnalyzers>", props);
        Assert.Contains("<WarningsAsErrors>", props);
        foreach (var rule in new[] { "CA1001", "CA2000", "CA2213", "CA5350", "CA5351", "CA5364", "CA5394" })
            Assert.Contains(rule, props);
    }
}
