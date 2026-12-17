// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>Форматирование состояния SSD/HDD (износ, ошибки SMART, наработка) для карточки температур.</summary>
public class TempsHealthTests
{
    [Fact]
    public void NormalSsdFormatsWearAndPowerOnHours()
    {
        Assert.Equal(
            "износ 4 % · наработка 1240 ч",
            Temps.FormatDiskHealth(wear: 4, readErrors: 0, writeErrors: 0, powerOnHours: 1240));

        Assert.Equal(
            "износ 0 % · наработка 10 ч",
            Temps.FormatDiskHealth(wear: 0, readErrors: null, writeErrors: null, powerOnHours: 10));

        Assert.Equal(
            "износ 79 %",
            Temps.FormatDiskHealth(wear: 79, readErrors: null, writeErrors: null, powerOnHours: null));
    }

    [Theory]
    [InlineData(80, null, "износ 80 % (пора проверить диск)")]
    [InlineData(85, 5000, "износ 85 % (пора проверить диск) · наработка 5000 ч")]
    [InlineData(100, 9999, "износ 100 % (пора проверить диск) · наработка 9999 ч")]
    public void WornSsdAddsCheckWarningAtOrAbove80Percent(int wear, int? hours, string expected) =>
        Assert.Equal(expected, Temps.FormatDiskHealth(wear, readErrors: 0, writeErrors: 0, powerOnHours: hours));

    [Fact]
    public void SmartErrorsSumReadAndWriteCounts()
    {
        Assert.Equal(
            "ошибки SMART: 5",
            Temps.FormatDiskHealth(wear: null, readErrors: 3, writeErrors: 2, powerOnHours: null));

        Assert.Equal(
            "износ 12 % · ошибки SMART: 7 · наработка 300 ч",
            Temps.FormatDiskHealth(wear: 12, readErrors: null, writeErrors: 7, powerOnHours: 300));

        Assert.Equal(
            "ошибки SMART: 4",
            Temps.FormatDiskHealth(wear: null, readErrors: 4, writeErrors: null, powerOnHours: 0));
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData(null, 0L, 0L, 0)]
    [InlineData(-1, -5L, 0L, -10)]
    [InlineData(101, 0L, 0L, 0)]
    public void EmptyNullOrInvalidInputsReturnEmptyString(int? wear, long? readErr, long? writeErr, int? hours) =>
        Assert.Equal(string.Empty, Temps.FormatDiskHealth(wear, readErr, writeErr, hours));

    [Fact]
    public void ParseNvmeHealthLogReadsTemperatureWearHoursAndErrors()
    {
        var buf = new byte[512];
        // Composite temperature = 315 K (42 C) at offset 1..2
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(1, 2), 315);
        // PercentageUsed = 7% at offset 5
        buf[5] = 7;
        // PowerOnHours = 1520 at offset 128
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(128, 8), 1520);
        // MediaErrors = 2 at offset 160
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(160, 8), 2);

        var data = SmartReader.ParseNvmeHealthLog(buf);
        Assert.NotNull(data);
        Assert.Equal(42, data!.Temperature);
        Assert.Equal(7, data.Wear);
        Assert.Equal(1520, data.PowerOnHours);
        Assert.Equal(2L, data.Errors);
    }

    [Fact]
    public void ParseAtaSmartAttributesReadsTempWearHoursAndErrors()
    {
        var buf = new byte[512];
        // Entry 0 (offset 2): ID 0xC2 (Temperature) = 38 C
        buf[2] = 0xC2;
        buf[2 + 5] = 38;
        // Entry 1 (offset 14): ID 0xE7 (SSD Life Left), Current = 92 -> Wear = 8%
        buf[14] = 0xE7;
        buf[14 + 3] = 92;
        // Entry 2 (offset 26): ID 0x09 (Power-On Hours) = 4200
        buf[26] = 0x09;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(26 + 5, 4), 4200);
        // Entry 3 (offset 38): ID 0x05 (Reallocated Sectors) = 3
        buf[38] = 0x05;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(38 + 5, 2), 3);

        var data = SmartReader.ParseAtaSmartAttributes(buf);
        Assert.NotNull(data);
        Assert.Equal(38, data!.Temperature);
        Assert.Equal(8, data.Wear);
        Assert.Equal(4200, data.PowerOnHours);
        Assert.Equal(3L, data.Errors);
    }
}
