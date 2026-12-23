// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class DriverCleanupTests
{
    private static DriverInfo MakeDriver(
        string inf,
        string device = "Realtek High Definition Audio",
        string cls = "Звук",
        string provider = "Realtek",
        string version = "6.0.9500.1",
        string date = "01.01.2025") =>
        new()
        {
            Inf = inf,
            Device = device,
            Class = cls,
            Provider = provider,
            Version = version,
            Date = date
        };

    [Theory]
    [InlineData("oem0.inf", true)]
    [InlineData("oem42.INF", true)]
    [InlineData(" oem123.inf ", true)]
    [InlineData("hdaudio.inf", false)]
    [InlineData("oem.inf", false)]
    [InlineData("oem12.inf.bak", false)]
    [InlineData("..\\oem12.inf", false)]
    [InlineData("oem12.inf\n", false)]
    [InlineData("oem12.inf & calc", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsOemInf_ValidatesStrictly(string? inf, bool expected) =>
        Assert.Equal(expected, Drivers.IsOemInf(inf));

    [Theory]
    [InlineData("32.0.15.6636", 32, 0, 15, 6636)]
    [InlineData("v1.2.3", 1, 2, 3, 0)]
    [InlineData("10.5", 10, 5, 0, 0)]
    [InlineData("2026", 2026, 0, 0, 0)]
    public void TryParseDriverVersion_NormalizesValidVersions(string raw, int major, int minor, int build, int rev)
    {
        Assert.True(Drivers.TryParseDriverVersion(raw, out var parsed));
        Assert.Equal(new Version(major, minor, build, rev), parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.-3.4")]
    [InlineData("1.2.beta")]
    [InlineData("999999999999999.0.0.0")]
    public void TryParseDriverVersion_RejectsInvalidVersions(string raw) =>
        Assert.False(Drivers.TryParseDriverVersion(raw, out _));

    [Theory]
    [InlineData("15.08.2025", 2025, 8, 15)]
    [InlineData("2025-08-15", 2025, 8, 15)]
    [InlineData("08/15/2025", 2025, 8, 15)]
    [InlineData("8/5/2025", 2025, 8, 5)]
    public void TryParseDriverDate_ParsesSupportedFormats(string raw, int y, int m, int d)
    {
        Assert.True(Drivers.TryParseDriverDate(raw, out var dt));
        Assert.Equal(new DateTime(y, m, d), dt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("32.13.2025")]
    [InlineData("not-a-date")]
    public void TryParseDriverDate_RejectsInvalidDates(string raw) =>
        Assert.False(Drivers.TryParseDriverDate(raw, out _));

    [Fact]
    public void CompareDriverFreshness_PrefersVersionThenDateAndStaysConservative()
    {
        var newerVerOlderDate = MakeDriver("oem2.inf", version: "2.0.0.0", date: "01.01.2024");
        var olderVerNewerDate = MakeDriver("oem1.inf", version: "1.9.9.9", date: "01.01.2026");
        Assert.True(Drivers.CompareDriverFreshness(newerVerOlderDate, olderVerNewerDate) > 0);

        var sameVerNewerDate = MakeDriver("oem3.inf", version: "2.0", date: "10.05.2026");
        var sameVerOlderDate = MakeDriver("oem4.inf", version: "2.0.0.0", date: "01.05.2026");
        Assert.True(Drivers.CompareDriverFreshness(sameVerNewerDate, sameVerOlderDate) > 0);

        var badVerNewerDate = MakeDriver("oem5.inf", version: "invalid", date: "10.05.2026");
        var goodVerOlderDate = MakeDriver("oem6.inf", version: "2.0.0.0", date: "01.05.2026");
        Assert.True(Drivers.CompareDriverFreshness(badVerNewerDate, goodVerOlderDate) > 0);

        var unknownA = MakeDriver("oem7.inf", version: "n/a", date: "");
        var unknownB = MakeDriver("oem8.inf", version: "", date: "bad");
        Assert.Equal(0, Drivers.CompareDriverFreshness(unknownA, unknownB));
    }

    [Fact]
    public void AnalyzePackages_DetectsOlderInactiveDuplicatesAndProtectsActive()
    {
        var list = new List<DriverInfo>
        {
            MakeDriver("oem1.inf", version: "6.0.9000.1", date: "01.01.2024"), // old, inactive -> superseded
            MakeDriver("oem2.inf", version: "6.0.9500.1", date: "01.06.2025"), // oldest-active? no, active -> protected!
            MakeDriver("oem3.inf", version: "6.0.9800.1", date: "01.01.2026"), // newest, inactive
            MakeDriver("oem4.inf", version: "6.0.9100.1", date: "01.05.2024"), // old, inactive -> superseded
            MakeDriver("hdaudio.inf", version: "1.0.0.0", date: "01.01.2020"), // built-in Windows -> ignored
        };
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "oem2.inf" };

        var statuses = Drivers.AnalyzePackages(list, active);
        var selected = Drivers.SelectSuperseded(statuses);

        Assert.DoesNotContain(statuses, s => s.Driver.Inf == "hdaudio.inf");
        Assert.Contains(statuses, s => s.Driver.Inf == "oem2.inf" && s.IsActive && !s.IsSuperseded);
        Assert.Contains(statuses, s => s.Driver.Inf == "oem3.inf" && !s.IsActive && !s.IsSuperseded);

        var selInfs = selected.Select(s => s.Driver.Inf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "oem1.inf", "oem4.inf" }, selInfs);
        Assert.All(selected, s => Assert.Equal("oem3.inf", s.SupersededByInf));
    }

    [Fact]
    public void AnalyzePackages_DoesNotGroupDifferentDevicesProvidersOrClasses()
    {
        var list = new List<DriverInfo>
        {
            MakeDriver("oem10.inf", device: "Intel(R) Wi-Fi 6 AX201", cls: "Сеть", provider: "Intel", version: "22.100.0.1"),
            MakeDriver("oem11.inf", device: "Intel(R) Ethernet Controller I225-V", cls: "Сеть", provider: "Intel", version: "23.200.0.1"),
            MakeDriver("oem12.inf", device: "Shared Audio Name", cls: "Звук", provider: "Realtek", version: "1.0.0.1"),
            MakeDriver("oem13.inf", device: "Shared Audio Name", cls: "Звук", provider: "NVIDIA", version: "9.0.0.1"),
            MakeDriver("oem14.inf", device: "Shared Device", cls: "Звук", provider: "Realtek", version: "1.0.0.1"),
            MakeDriver("oem15.inf", device: "Shared Device", cls: "Bluetooth", provider: "Realtek", version: "9.0.0.1"),
        };

        var statuses = Drivers.AnalyzePackages(list, activeInfs: new HashSet<string>());
        Assert.Empty(Drivers.SelectSuperseded(statuses));
    }

    [Fact]
    public void AnalyzePackages_SkipsIncompleteMetadataAndTies()
    {
        var list = new List<DriverInfo>
        {
            MakeDriver("oem20.inf", device: "Same", cls: "Звук", provider: "", version: "1.0"),
            MakeDriver("oem21.inf", device: "Same", cls: "Звук", provider: "", version: "2.0"),
            MakeDriver("oem22.inf", device: "Tied", cls: "Звук", provider: "Realtek", version: "2.0.0.0", date: "01.05.2025"),
            MakeDriver("oem23.inf", device: "Tied", cls: "Звук", provider: "Realtek", version: "2.0", date: "01.05.2025"),
            MakeDriver("oem24.inf", device: "oem24.inf", cls: "Звук", provider: "Realtek", version: "1.0"),
            MakeDriver("oem25.inf", device: "oem24.inf", cls: "Звук", provider: "Realtek", version: "2.0"),
        };

        var statuses = Drivers.AnalyzePackages(list, activeInfs: new HashSet<string>());
        Assert.Empty(Drivers.SelectSuperseded(statuses));
    }

    [Fact]
    public void AnalyzePackages_DeduplicatesSameInfName()
    {
        var list = new List<DriverInfo>
        {
            MakeDriver("oem30.inf", version: "1.0.0.0", date: "01.01.2024"),
            MakeDriver("OEM30.INF", version: "1.0.0.0", date: "01.01.2024"),
            MakeDriver("oem31.inf", version: "2.0.0.0", date: "01.01.2025"),
        };

        var statuses = Drivers.AnalyzePackages(list, activeInfs: new HashSet<string> { "oem31.inf" });
        Assert.Equal(2, statuses.Count);
        var old = Assert.Single(Drivers.SelectSuperseded(statuses));
        Assert.Equal("oem30.inf", old.Driver.Inf, ignoreCase: true);
        Assert.Equal("oem31.inf", old.SupersededByInf, ignoreCase: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative\\folder")]
    [InlineData(@"\\server\share\drivers")]
    [InlineData(@"C:\Users\Test\..\Drivers")]
    [InlineData(@"C:\")]
    [InlineData("C:\\Drivers\" & calc")]
    public void ValidateBackupFolder_RejectsUnsafePaths(string? path)
    {
        var (valid, _, error) = Drivers.ValidateBackupFolder(path, _ => true);
        Assert.False(valid);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void ValidateBackupFolder_RejectsSystemFoldersAndReparsePoints()
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.False(Drivers.ValidateBackupFolder(Path.Combine(winDir, "TempBackup"), _ => true).Valid);

        string pfDir = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Assert.False(Drivers.ValidateBackupFolder(Path.Combine(pfDir, "MernoBackup"), _ => true).Valid);

        string safeDir = Path.Combine(Path.GetTempPath(), "MernoDriverBackupTest_" + Guid.NewGuid().ToString("N"));
        Assert.False(Drivers.ValidateBackupFolder(safeDir, _ => false).Valid);

        var ok = Drivers.ValidateBackupFolder(safeDir, _ => true);
        Assert.True(ok.Valid);
        Assert.Equal(Path.GetFullPath(safeDir).TrimEnd('\\'), ok.FullPath);
    }

    [Fact]
    public void DriversCachePrefersNewestValidFileAndFallsBackOnCorrupt()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-drv-cache-" + Guid.NewGuid().ToString("N"));
        string dirA = Path.Combine(root, "a");
        string dirB = Path.Combine(root, "b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        try
        {
            const string file = "drivers-catalog.json";
            Drivers.SaveCache(dirA, file, """{"nvidia":{"good":["560.94"]}}""");
            File.SetLastWriteTimeUtc(Path.Combine(dirA, file), DateTime.UtcNow.AddMinutes(-10));

            Drivers.SaveCache(dirB, file, """{"nvidia":{"good":["572.16"]}}""");
            File.SetLastWriteTimeUtc(Path.Combine(dirB, file), DateTime.UtcNow.AddMinutes(-2));

            var loaded = Drivers.LoadNewestCache(file, Drivers.ParseCatalog, dirB, dirA);
            Assert.NotNull(loaded);
            Assert.Contains("572.16", loaded!.NvGood);
            Assert.DoesNotContain("560.94", loaded.NvGood);

            Drivers.SaveCache(dirB, file, "{not-valid-json");
            File.SetLastWriteTimeUtc(Path.Combine(dirB, file), DateTime.UtcNow);
            var fallback = Drivers.LoadNewestCache(file, Drivers.ParseCatalog, dirB, dirA);
            Assert.NotNull(fallback);
            Assert.Contains("560.94", fallback!.NvGood);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void ValidateBackupFolder_RejectsProgramDataAdsAndTrailingDots()
    {
        string pdDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(pdDir))
            Assert.False(Drivers.ValidateBackupFolder(Path.Combine(pdDir, "MernoBackup"), _ => true).Valid);

        Assert.False(Drivers.ValidateBackupFolder(@"C:\Backups\Drivers:stream", _ => true).Valid);
        Assert.False(Drivers.ValidateBackupFolder(@"C:\Backups\Drivers.", _ => true).Valid);
        Assert.False(Drivers.ValidateBackupFolder(@"C:\Backups\Drivers ", _ => true).Valid);
    }

    [Fact]
    public void ParsePnpUtilEnumDrivers_ParsesEnglishAndRussianOutput()
    {
        string en = """
            Microsoft PnP Utility

            Published Name:     oem12.inf
            Original Name:      nv_dispig.inf
            Provider Name:      NVIDIA
            Class Name:         Display
            Driver Version:     01/15/2025 32.0.15.6636

            Published Name:     oem44.inf
            Original Name:      nv_dispig.inf
            Provider Name:      NVIDIA
            Class Name:         Display
            Driver Version:     04/12/2025 32.0.15.7283
            """;
        var parsedEn = Drivers.ParsePnpUtilEnumDrivers(en);
        Assert.Equal(2, parsedEn.Count);
        Assert.Equal("oem12.inf", parsedEn[0].Inf);
        Assert.Equal("nv_dispig.inf", parsedEn[0].Device);
        Assert.Equal("NVIDIA", parsedEn[0].Provider);
        Assert.Equal("Display", parsedEn[0].Class);
        Assert.Equal("01/15/2025", parsedEn[0].Date);
        Assert.Equal("32.0.15.6636", parsedEn[0].Version);

        var statuses = Drivers.AnalyzePackages(parsedEn, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "oem44.inf" });
        Assert.Single(Drivers.SelectSuperseded(statuses));
        Assert.Equal("oem12.inf", Drivers.SelectSuperseded(statuses)[0].Driver.Inf);

        string ru = """
            Служебная программа PnP Майкрософт

            Опубликованное имя:     oem5.inf
            Исходное имя:           rt640x64.inf
            Имя поставщика:         Realtek
            Имя класса:             Net
            Версия драйвера:        10.05.2024 10.71.312.2024
            """;
        var parsedRu = Drivers.ParsePnpUtilEnumDrivers(ru);
        Assert.Single(parsedRu);
        Assert.Equal("oem5.inf", parsedRu[0].Inf);
        Assert.Equal("Realtek", parsedRu[0].Provider);
        Assert.Equal("10.71.312.2024", parsedRu[0].Version);
    }
}
