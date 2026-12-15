// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Журнал установленных обновлений Windows (WinUpdate.ParseHistoryEntries и помощники):
/// извлечение KB, безопасная ссылка на Microsoft Support, разбор дат WMI/US/ISO/FILETIME,
/// русские категории, сортировка от новых к старым, дедупликация и устойчивость к пустым/битым входам.
/// </summary>
public class WinUpdateHistoryTests
{
    [Theory]
    [InlineData("KB5048667", null, "KB5048667")]
    [InlineData("kb 5048667", null, "KB5048667")]
    [InlineData("  kb890830  ", null, "KB890830")]
    [InlineData(null, "2026-12 Обновление для системы безопасности (KB5143579) (26300.10251)", "KB5143579")]
    [InlineData("", "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.465.72.0)", "KB2267602")]
    [InlineData("KB5007651", "Другое название (KB9999999)", "KB5007651")]
    [InlineData("KB123", null, "")]
    [InlineData(null, "Microsoft Corporation AudioProcessingObject Driver Update (1.0.4.55794)", "")]
    [InlineData("", "", "")]
    [InlineData(null, null, "")]
    public void Извлечение_кода_KB(string rawKb, string title, string expected) =>
        Assert.Equal(expected, WinUpdate.ExtractKb(rawKb, title));

    [Theory]
    [InlineData("KB5048667", "https://support.microsoft.com/search/results?query=KB5048667")]
    [InlineData("  kb890830 ", "https://support.microsoft.com/search/results?query=KB890830")]
    [InlineData("KB5048667&evil=1", null)]
    [InlineData("KB5048667/../../x", null)]
    [InlineData("https://evil.example/KB5048667", null)]
    [InlineData("KB123", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Безопасная_ссылка_Microsoft_Support(string kb, string expected) =>
        Assert.Equal(expected, WinUpdate.BuildKbSupportUrl(kb));

    [Theory]
    [InlineData("https://support.microsoft.com/help/5048667", "https://support.microsoft.com/help/5048667")]
    [InlineData("http://support.microsoft.com/help/5048667", "https://support.microsoft.com/help/5048667")]
    [InlineData("http://go.microsoft.com/fwlink/?LinkId=2110541", "https://go.microsoft.com/fwlink/?LinkId=2110541")]
    [InlineData("https://learn.microsoft.com/en-us/windows/release-health/", "https://learn.microsoft.com/en-us/windows/release-health/")]
    [InlineData("http://catalog.update.microsoft.com/v7/site/ScopedViewInline.aspx?updateid=1", "https://catalog.update.microsoft.com/v7/site/ScopedViewInline.aspx?updateid=1")]
    [InlineData("https://www.catalog.update.microsoft.com/Search.aspx?q=KB5048667", "https://www.catalog.update.microsoft.com/Search.aspx?q=KB5048667")]
    [InlineData("https://microsoft.com/security", "https://microsoft.com/security")]
    [InlineData("http://www.microsoft.com/download/details.aspx?id=1", "https://www.microsoft.com/download/details.aspx?id=1")]
    [InlineData("https://evil.example/help/5048667", null)]
    [InlineData("https://support.microsoft.com.evil.com/help/5048667", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", null)]
    [InlineData("https://user@support.microsoft.com/help/5048667", null)]
    [InlineData("https://support.microsoft.com:8080/help/5048667", null)]
    [InlineData("https://support.microsoft.com", null)]
    [InlineData("https://support.microsoft.com/", null)]
    [InlineData("https://support.microsoft.com/help", null)]
    [InlineData("https://support.microsoft.com/kb/0", null)]
    [InlineData("https://support.microsoft.com/help/0", null)]
    [InlineData("https://support.microsoft.com/en-us/help/0", null)]
    [InlineData("https://go.microsoft.com/fwlink/?LinkId=0", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Проверка_и_нормализация_SupportUrl(string rawUrl, string expected) =>
        Assert.Equal(expected, WinUpdate.NormalizeSupportUrl(rawUrl));

    [Theory]
    [InlineData("KB5048667", "http://support.microsoft.com/help/5048667", "2026-12 Cumulative Update (KB5048667)", "https://support.microsoft.com/help/5048667")]
    [InlineData("KB2267602", "http://go.microsoft.com/fwlink/?LinkId=2110541", "Security Intelligence Update - KB2267602", "https://go.microsoft.com/fwlink/?LinkId=2110541")]
    [InlineData("KB2267602", "https://support.microsoft.com/help/2267602", "Security Intelligence Update for Microsoft Defender Antivirus - KB2267602", "https://support.microsoft.com/search/results?query=KB2267602")]
    [InlineData("KB890830", "https://support.microsoft.com/help/890830", "Windows Malicious Software Removal Tool - KB890830", "https://support.microsoft.com/search/results?query=KB890830")]
    [InlineData("KB5043080", "https://support.microsoft.com/help/5043080", "2026-12 Servicing Stack Update for Windows 11 (KB5043080)", "https://www.catalog.update.microsoft.com/Search.aspx?q=KB5043080")]
    [InlineData("KB5045555", null, "2026-12 Dynamic Update for Windows 11 (KB5045555)", "https://www.catalog.update.microsoft.com/Search.aspx?q=KB5045555")]
    [InlineData("KB5049999", "https://support.microsoft.com/help/5049999", "2026-12 .NET 10.0 Preview Update (KB5049999)", "https://support.microsoft.com/search/results?query=KB5049999")]
    [InlineData("KB5048667", "https://evil.example/kb/5048667", "2026-12 Cumulative Update (KB5048667)", "https://support.microsoft.com/search/results?query=KB5048667")]
    public void Ссылка_поддержки_учитывает_COM_URL_и_обходит_404_категории(string kb, string rawUrl, string title, string expected) =>
        Assert.Equal(expected, WinUpdate.BuildKbSupportUrl(kb, rawUrl, title));

    [Theory]
    [InlineData("12/10/2026", 2026, 12, 10)]
    [InlineData("4/7/2025", 2025, 4, 7)]
    [InlineData("10/27/2026 12:00:00 AM", 2026, 10, 27)]
    [InlineData("2026-12-10", 2026, 12, 10)]
    [InlineData("20261210", 2026, 12, 10)]
    [InlineData("10.12.2026", 2026, 12, 10)]
    [InlineData("5.3.2026 14:25:00", 2026, 3, 5)]
    public void Разбор_дат_установки_из_US_ISO_и_RU_форматов(string raw, int year, int month, int day)
    {
        var parsed = WinUpdate.ParseInstalledDate(raw);
        Assert.NotNull(parsed);
        Assert.Equal(year, parsed.Value.Year);
        Assert.Equal(month, parsed.Value.Month);
        Assert.Equal(day, parsed.Value.Day);
    }

    [Fact]
    public void Разбор_WMI_DMTF_и_hex_FILETIME()
    {
        var dmtf = WinUpdate.ParseInstalledDate("20261210000000.000000+000");
        Assert.NotNull(dmtf);
        Assert.Equal(2026, dmtf.Value.Year);
        Assert.Equal(12, dmtf.Value.Month);

        var expectedUtc = new DateTime(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
        string hexFileTime = expectedUtc.ToFileTimeUtc().ToString("x16");
        var fromHex = WinUpdate.ParseInstalledDate(hexFileTime);
        Assert.NotNull(fromHex);
        Assert.Equal(expectedUtc.ToLocalTime().Date, fromHex.Value.Date);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("не дата")]
    [InlineData("1601-01-01")]
    [InlineData("0000000000000000")]
    [InlineData("99/99/2026")]
    public void Битые_и_пустые_даты_дают_null(string raw) =>
        Assert.Null(WinUpdate.ParseInstalledDate(raw));

    [Theory]
    [InlineData("Security Update", null, "Обновление безопасности")]
    [InlineData("Update", null, "Обновление системы")]
    [InlineData("Hotfix", null, "Исправление")]
    [InlineData(null, "2026-12 Обновление для системы безопасности (KB5143579)", "Обновление безопасности")]
    [InlineData(null, "Обновление механизма обнаружения угроз для Microsoft Defender Antivirus — KB2267602", "Защита Windows")]
    [InlineData(null, "2026-12 .NET Framework Cumulative Update (KB5137299)", "Обновление .NET")]
    [InlineData(null, "Средство удаления вредоносных программ для платформы x64 (KB890830)", "Защита Windows")]
    [InlineData("", "", "Обновление системы")]
    public void Русские_категории_обновлений(string description, string title, string expected) =>
        Assert.Equal(expected, WinUpdate.NormalizeCategory(description, title));

    [Fact]
    public void Сортировка_от_новых_к_старым_и_ограничение_maxCount()
    {
        var raw = new[]
        {
            new RawWinUpdateHistory("KB5000001", null, "Update", "10/01/2026"),
            new RawWinUpdateHistory("KB5000002", null, "Security Update", "12/10/2026"),
            new RawWinUpdateHistory("KB5000003", null, "Hotfix", "11/15/2026"),
            new RawWinUpdateHistory("KB5000004", null, "Update", "")
        };

        var result = WinUpdate.ParseHistoryEntries(raw, maxCount: 3);

        Assert.Equal(3, result.Count);
        Assert.Equal(new[] { "KB5000002", "KB5000003", "KB5000001" }, result.Select(x => x.Kb).ToArray());
        Assert.Equal("10.12.2026", result[0].DateText);
        Assert.Equal("Обновление безопасности", result[0].Description);
        Assert.Equal("Исправление", result[1].Description);
        Assert.Equal("Обновление системы", result[2].Description);
    }

    [Fact]
    public void Дедупликация_по_KB_предпочитает_подробный_заголовок_и_свежую_дату()
    {
        var raw = new[]
        {
            // COM-запись с подробным названием
            new RawWinUpdateHistory(null, "2026-12 Обновление для системы безопасности (KB5143579) (26300.10251)", null, null, new DateTime(2026, 12, 11, 18, 59, 0)),
            // WMI-запись того же KB без подробного названия, но с датой следующего дня
            new RawWinUpdateHistory("kb5143579", null, "Security Update", "12/12/2026"),
            // Повторяющиеся сигнатуры Defender: должна остаться самая свежая запись
            new RawWinUpdateHistory(null, "Обновление механизма обнаружения угроз для Microsoft Defender Antivirus — KB2267602 (канал 1)", null, null, new DateTime(2026, 12, 12, 12, 0, 0)),
            new RawWinUpdateHistory(null, "Обновление механизма обнаружения угроз для Microsoft Defender Antivirus — KB2267602 (канал 2)", null, null, new DateTime(2026, 12, 13, 11, 6, 0))
        };

        var result = WinUpdate.ParseHistoryEntries(raw, maxCount: 12);

        Assert.Equal(2, result.Count);
        Assert.Equal("KB2267602", result[0].Kb);
        Assert.Contains("канал 2", result[0].Title);
        Assert.DoesNotContain("KB2267602", result[0].Title);
        Assert.Equal("Защита Windows", result[0].Description);
        Assert.Equal("13.12.2026", result[0].DateText);

        Assert.Equal("KB5143579", result[1].Kb);
        Assert.Contains("26300.10251", result[1].Title);
        Assert.DoesNotContain("KB5143579", result[1].Title);
        Assert.Equal("Обновление безопасности", result[1].Description);
        Assert.Equal("12.12.2026", result[1].DateText);
        Assert.Equal("https://support.microsoft.com/search/results?query=KB5143579", result[1].SupportUrl);
    }

    [Fact]
    public void Дедупликация_сохраняет_валидный_COM_SupportUrl()
    {
        var raw = new[]
        {
            new RawWinUpdateHistory(null, "2026-12 Обновление безопасности (KB5143579)", null, null, new DateTime(2026, 12, 11), "http://go.microsoft.com/fwlink/?LinkId=12345"),
            new RawWinUpdateHistory("KB5143579", null, "Security Update", "12/12/2026", null, null),
            new RawWinUpdateHistory("KB2267602", "Security Intelligence Update - KB2267602", null, null, new DateTime(2026, 12, 13), "https://support.microsoft.com/help/2267602")
        };

        var result = WinUpdate.ParseHistoryEntries(raw, maxCount: 12);

        Assert.Equal(2, result.Count);
        Assert.Equal("KB2267602", result[0].Kb);
        Assert.Equal("https://support.microsoft.com/search/results?query=KB2267602", result[0].SupportUrl);
        Assert.Equal("KB5143579", result[1].Kb);
        Assert.Equal("https://go.microsoft.com/fwlink/?LinkId=12345", result[1].SupportUrl);
    }

    [Fact]
    public void Пустые_null_и_некорректные_записи_не_падают()
    {
        Assert.Empty(WinUpdate.ParseHistoryEntries(null));
        Assert.Empty(WinUpdate.ParseHistoryEntries(Array.Empty<RawWinUpdateHistory>()));
        Assert.Empty(WinUpdate.ParseHistoryEntries(new[] { new RawWinUpdateHistory("KB5048667", null, "Update", "12/10/2026") }, maxCount: 0));

        var dirty = new RawWinUpdateHistory[]
        {
            null,
            new RawWinUpdateHistory("", "", "", ""),
            new RawWinUpdateHistory("   ", "Driver Update without KB", "Driver", "invalid-date"),
            new RawWinUpdateHistory("KB5048667", "KB5048667", "Hotfix", "not-a-date")
        };

        var result = WinUpdate.ParseHistoryEntries(dirty, maxCount: 12);
        var item = Assert.Single(result);
        Assert.Equal("KB5048667", item.Kb);
        Assert.Equal("Исправление", item.Title);
        Assert.Equal("Исправление", item.Description);
        Assert.Equal("", item.DateText);
        Assert.Null(item.InstalledOn);
    }
}
