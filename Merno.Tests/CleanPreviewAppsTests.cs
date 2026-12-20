// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Text.Json;
using Merno.Core;

namespace Merno.Tests;

public class CleanPreviewAppsTests
{
    private static List<InstalledApp> SampleApps() => new()
    {
        new()
        {
            Name = "Visual Studio Code",
            Publisher = "Microsoft Corporation",
            Version = "1.95.0",
            Size = "350 МБ",
            Bytes = 350L << 20,
            InstallDate = new DateTime(2026, 5, 10),
            Source = "Программа"
        },
        new()
        {
            Name = "Test <script>alert(\"xss\")</script> & App",
            Publisher = "Evil & Co \"Ltd\" <tag>",
            Version = "2.0 & <b>beta</b>",
            Size = "12 МБ",
            Bytes = 12L << 20,
            InstallDate = null,
            Source = "Приложение Windows"
        }
    };

    [Fact]
    public void BuildSearchUrl_EncodesAppNameAndPublisher_AndUsesHttps()
    {
        string url = InstalledAppsExport.BuildSearchUrl("Мой Браузер & Co", "Издатель #1?test");
        Assert.NotNull(url);
        Assert.StartsWith("https://", url, StringComparison.OrdinalIgnoreCase);
        Assert.True(InstalledAppsExport.IsSafeHttpsUrl(url));
        Assert.Contains(Uri.EscapeDataString("Мой Браузер & Co Издатель #1?test"), url);
        Assert.DoesNotContain(" ", url);
    }

    [Fact]
    public void BuildSearchUrl_DeduplicatesPublisherWhenAlreadyInName()
    {
        string url = InstalledAppsExport.BuildSearchUrl("Microsoft Edge", "Microsoft");
        Assert.NotNull(url);
        Assert.Equal("https://www.google.com/search?q=" + Uri.EscapeDataString("Microsoft Edge"), url);
    }

    [Fact]
    public void BuildSearchUrl_ReturnsNullForEmptyInputs()
    {
        Assert.Null(InstalledAppsExport.BuildSearchUrl(null, null));
        Assert.Null(InstalledAppsExport.BuildSearchUrl("   ", "\t\r\n"));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("http://example.com/search?q=test", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://www.google.com/search?q=ok\r\nInjected", false)]
    [InlineData("https://www.google.com/search?q=valid", true)]
    public void IsSafeHttpsUrl_ValidatesSchemeAndCharacters(string url, bool expected)
    {
        Assert.Equal(expected, InstalledAppsExport.IsSafeHttpsUrl(url));
    }

    [Fact]
    public void FormatTxt_ContainsExpectedFieldsAndNoEmDash()
    {
        var stamp = new DateTime(2026, 12, 20, 14, 30, 0);
        string txt = InstalledAppsExport.Format(SampleApps(), InstalledAppsExportFormat.Txt, stamp);

        Assert.Contains("Список установленных программ (Merno)", txt);
        Assert.Contains("20.12.2026 14:30", txt);
        Assert.Contains("Всего программ: 2", txt);
        Assert.Contains("Visual Studio Code", txt);
        Assert.Contains("Microsoft Corporation", txt);
        Assert.Contains("1.95.0", txt);
        Assert.Contains("10.05.2026", txt);
        Assert.DoesNotContain("—", txt);
    }

    [Fact]
    public void FormatHtml_EscapesSpecialCharsAndPreventsXss()
    {
        var stamp = new DateTime(2026, 12, 20, 14, 30, 0);
        string html = InstalledAppsExport.Format(SampleApps(), InstalledAppsExportFormat.Html, stamp);

        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.DoesNotContain("<script>alert", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(&quot;xss&quot;)&lt;/script&gt; &amp; App", html);
        Assert.Contains("Evil &amp; Co &quot;Ltd&quot; &lt;tag&gt;", html);
        Assert.Contains("2.0 &amp; &lt;b&gt;beta&lt;/b&gt;", html);
        Assert.DoesNotContain("—", html);
    }

    [Fact]
    public void FormatJson_ProducesValidParseableJson()
    {
        var stamp = new DateTime(2026, 12, 20, 14, 30, 0);
        string json = InstalledAppsExport.Format(SampleApps(), InstalledAppsExportFormat.Json, stamp);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(2, root.GetProperty("count").GetInt32());

        var apps = root.GetProperty("apps");
        Assert.Equal(JsonValueKind.Array, apps.ValueKind);
        Assert.Equal(2, apps.GetArrayLength());

        var first = apps[0];
        Assert.Equal("Test <script>alert(\"xss\")</script> & App", first.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("installDate").ValueKind);

        var second = apps[1];
        Assert.Equal("Visual Studio Code", second.GetProperty("name").GetString());
        Assert.Equal("2026-05-10", second.GetProperty("installDate").GetString());
        Assert.Equal(350L << 20, second.GetProperty("bytes").GetInt64());
    }

    [Theory]
    [InlineData("C:\\temp\\apps.json", InstalledAppsExportFormat.Json)]
    [InlineData("C:\\temp\\apps.JSON", InstalledAppsExportFormat.Json)]
    [InlineData("C:\\temp\\apps.html", InstalledAppsExportFormat.Html)]
    [InlineData("C:\\temp\\apps.htm", InstalledAppsExportFormat.Html)]
    [InlineData("C:\\temp\\apps.txt", InstalledAppsExportFormat.Txt)]
    [InlineData("C:\\temp\\apps", InstalledAppsExportFormat.Txt)]
    public void FormatFromExtension_MapsExpectedFormat(string path, InstalledAppsExportFormat expected)
    {
        Assert.Equal(expected, InstalledAppsExport.FormatFromExtension(path));
    }

    [Fact]
    public void CleanPreview_BuildFromEntries_SortsTotalsAndCaps()
    {
        var entries = new[]
        {
            new CleanPreviewItem(@"C:\temp\small.tmp", 100, false),
            new CleanPreviewItem(@"C:\temp\huge.tmp", 5000, false),
            new CleanPreviewItem(@"C:\temp\mid.tmp", 1000, false),
            new CleanPreviewItem(@"C:\temp\blank.tmp", 0, false),
            new CleanPreviewItem("   ", 9999, false)
        };

        var result = CleanPreview.BuildFromEntries("tmp", "Временные файлы", entries, maxItems: 2);

        Assert.Equal("tmp", result.TargetId);
        Assert.Equal(4, result.TotalCount);
        Assert.Equal(6100, result.TotalBytes);
        Assert.True(result.Truncated);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(@"C:\temp\huge.tmp", result.Items[0].Path);
        Assert.Equal(@"C:\temp\mid.tmp", result.Items[1].Path);
    }

    [Fact]
    public void CleanPreview_Preview_UnknownTargetReturnsSafeEmptyResult()
    {
        var result = CleanPreview.Preview(new CleanTarget { Id = "does_not_exist", Name = "Evil", Paths = new[] { @"C:\Windows\System32" } });

        Assert.Equal(0, result.TotalCount);
        Assert.Equal(0, result.TotalBytes);
        Assert.Empty(result.Items);
        Assert.False(result.Truncated);
        Assert.False(string.IsNullOrWhiteSpace(result.Note));
    }
}
