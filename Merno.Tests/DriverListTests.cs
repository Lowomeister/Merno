// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// «Драйверы»: ответ PowerShell со списком драйверов (Drivers.ListAnswerOk). Пусто при коде 0 — драйверов
/// не от Microsoft нет (норма для чистой Windows); текст ошибки или пусто при ошибке — список не получен, страница
/// показывает «Повторить», а не пустоту.
/// </summary>
public class DriverListTests
{
    [Theory]
    [InlineData(0, "", true)]
    [InlineData(0, "   ", true)]
    [InlineData(1, "", false)]
    [InlineData(-1, "", false)]
    [InlineData(0, "[{\"DeviceName\":\"NVIDIA GeForce RTX 4060\"}]", true)]
    [InlineData(0, "{\"DeviceName\":\"Realtek Audio\"}", true)]
    [InlineData(-1, "Вывод процесса неполный или превышает допустимый размер.", false)]
    [InlineData(1, "Get-CimInstance : Отказано в доступе", false)]
    public void Ответ_со_списком_драйверов(int code, string output, bool ok) =>
        Assert.Equal(ok, Drivers.ListAnswerOk(code, output));

    [Fact]
    public void Каталог_драйверов_загружается_и_проверяет_хорошие_и_проблемные_версии()
    {
        Assert.True(Drivers.IsGood("617.42"));
        Assert.True(Drivers.IsGood("596.36"));
        Assert.True(Drivers.IsGood("591.86"));
        Assert.False(Drivers.IsGood("566.36"));

        Assert.NotNull(Drivers.BadFor("621.01", "NVIDIA GeForce RTX 5080"));
        Assert.Null(Drivers.BadFor("621.01", "NVIDIA GeForce RTX 4070"));
        Assert.NotNull(Drivers.BadFor("595.59", "NVIDIA GeForce RTX 3060"));
    }

    [Fact]
    public void Подбор_игровых_драйверов_учитывает_серию_и_расширенный_режим()
    {
        var rtx30Basic = Drivers.GameDrivers("NVIDIA GeForce RTX 3060", laptop: false, expert: false);
        var nv581 = Assert.Single(rtx30Basic, d => d.Version == "581.94");
        Assert.Equal("https://international.download.nvidia.com/Windows/581.94hf/581.94-desktop-notebook-win10-win11-64bit-international-dch.hf.exe", nv581.Url);
        Assert.DoesNotContain(rtx30Basic, d => d.Version == "596.36");
        Assert.DoesNotContain(rtx30Basic, d => d.Version == "566.36");

        var rtx40Basic = Drivers.GameDrivers("NVIDIA GeForce RTX 4070", laptop: false, expert: false);
        Assert.Contains(rtx40Basic, d => d.Version == "596.36");
        Assert.DoesNotContain(rtx40Basic, d => d.Version == "581.94");
        Assert.DoesNotContain(rtx40Basic, d => d.Version == "566.36");

        var rtx30Expert = Drivers.GameDrivers("NVIDIA GeForce RTX 3060", laptop: false, expert: true);
        Assert.Contains(rtx30Expert, d => d.Version == "566.36");

        var rtx50Expert = Drivers.GameDrivers("NVIDIA GeForce RTX 5080", laptop: false, expert: true);
        Assert.DoesNotContain(rtx50Expert, d => d.Version == "566.36");
        Assert.DoesNotContain(rtx50Expert, d => d.Version == "581.94");

        var embedded = Drivers.LoadEmbeddedCatalog();
        Assert.NotNull(embedded);

        var amdBasic = Drivers.AmdGameDrivers(embedded!, "AMD Radeon RX 7800 XT", expert: false);
        Assert.Contains(amdBasic, d => d.Version == "26.12.1");
        Assert.DoesNotContain(amdBasic, d => d.Version == "26.3.1");

        var amdExpert = Drivers.AmdGameDrivers(embedded!, "AMD Radeon RX 7800 XT", expert: true);
        Assert.Contains(amdExpert, d => d.Version == "26.3.1");

        var polarisBasic = Drivers.AmdGameDrivers(embedded!, "AMD Radeon RX 480", expert: false);
        Assert.Contains(polarisBasic, d => d.Version == "26.11.2");
        Assert.DoesNotContain(polarisBasic, d => d.Version == "26.5.2");

        var polarisExpert = Drivers.AmdGameDrivers(embedded!, "AMD Radeon RX 480", expert: true);
        Assert.Contains(polarisExpert, d => d.Version == "26.5.2");
    }

    [Theory]
    [InlineData("https://www.amd.com/en/support/download/drivers.html", true)]
    [InlineData("https://international.download.nvidia.com/Windows/581.94hf/581.94-desktop-notebook-win10-win11-64bit-international-dch.hf.exe", true)]
    [InlineData("https://us.download.nvidia.com/Windows/566.36/566.36-desktop.exe", true)]
    [InlineData("http://www.amd.com/drivers", false)]
    [InlineData("https://evil.example/driver.exe", false)]
    public void Проверка_доверенных_ссылок_драйверов(string url, bool expected) =>
        Assert.Equal(expected, Drivers.IsTrustedDriverUrl(url));

    [Theory]
    [InlineData(@"PCI\VEN_10DE&DEV_2684&SUBSYS_123410DE&REV_A1\4&1234&0&0008", "Display", "Microsoft Basic Display Adapter", true)]
    [InlineData(@"PCI\VEN_1002&DEV_744C&SUBSYS_00001002&REV_C8\6&1234&0&00000008", "", "Video Controller (VGA Compatible)", true)]
    [InlineData(@"PCI\VEN_10DE&DEV_2484&SUBSYS_00000000&REV_A1\4&1234&0&0008", "", "Видеоконтроллер (VGA-совместимый)", true)]
    [InlineData(@"ROOT\BASICDISPLAY\0000", "Display", "Microsoft Basic Display Adapter", false)]
    [InlineData(@"PCI\VEN_10DE&DEV_2684&SUBSYS_123410DE&REV_A1\4&1234&0&0008", "Display", "Parsec Virtual Display Adapter", false)]
    [InlineData(@"PCI\VEN_10DE&DEV_22BA&SUBSYS_123410DE&REV_A1\4&1234&0&0009", "System", "High Definition Audio Controller", false)]
    public void Определение_физической_видеокарты_после_DDU(string deviceId, string pnpClass, string name, bool expected) =>
        Assert.Equal(expected, Drivers.IsPhysicalDisplayDevice(deviceId, pnpClass, name));

    [Theory]
    [InlineData("Microsoft Basic Display Adapter", "", true)]
    [InlineData("Базовый видеоадаптер (Майкрософт)", "", true)]
    [InlineData("Видеоконтроллер (VGA-совместимый)", "BasicDisplay", true)]
    [InlineData("Видеоконтроллер (VGA-совместимый)", "", false)]
    public void Определение_базового_видеодрайвера(string name, string service, bool expected) =>
        Assert.Equal(expected, Drivers.IsBasicDisplayAdapter(name, service));

    [Fact]
    public void Производитель_и_имя_видеокарты_определяются_по_DeviceId_без_драйвера()
    {
        const string nvId = @"PCI\VEN_10DE&DEV_2684&SUBSYS_00000000&REV_A1\4&1234&0&0008";
        const string amdId = @"PCI\VEN_1002&DEV_744C&SUBSYS_00000000&REV_C8\6&1234&0&00000008";
        const string intelId = @"PCI\VEN_8086&DEV_56A0&SUBSYS_00000000&REV_08\4&1234&0&0008";

        Assert.Equal("NVIDIA (без драйвера)", Drivers.FormatFallbackGpuName("Видеоконтроллер (VGA-совместимый)", nvId, false));
        Assert.Equal("AMD (базовый драйвер)", Drivers.FormatFallbackGpuName("Microsoft Basic Display Adapter", amdId, true));
        Assert.Equal("Intel (без драйвера)", Drivers.FormatFallbackGpuName("Video Controller", intelId, false));

        Assert.Equal("NVIDIA", Drivers.GpuVendor("Видеоконтроллер (VGA-совместимый)", nvId).Vendor);
        Assert.Equal("AMD", Drivers.GpuVendor("Microsoft Basic Display Adapter", amdId).Vendor);
        Assert.Equal("Intel", Drivers.GpuVendor("", intelId).Vendor);
    }

    [Fact]
    public void Описание_обновления_драйвера_по_категориям()
    {
        var display = Drivers.DescribeDriverUpdate(new DriverUpdate
        {
            Class = "Display",
            Manufacturer = "NVIDIA",
            Title = "NVIDIA: драйвер видеокарты",
            Raw = "NVIDIA - Display - 32.0.15.6094"
        });
        Assert.Contains("Видеокарта (NVIDIA)", display.What);
        Assert.Contains("моргнуть", display.Impact);

        var audio = Drivers.DescribeDriverUpdate(new DriverUpdate
        {
            Class = "MEDIA",
            Manufacturer = "Realtek Semiconductor Corp.",
            Title = "Realtek: драйвер звука",
            Raw = "Realtek Semiconductor Corp. - MEDIA - 6.0.9239.1"
        });
        Assert.Contains("Аудиоустройство (Realtek)", audio.What);
        Assert.Contains("звук", audio.Impact);

        var net = Drivers.DescribeDriverUpdate(new DriverUpdate
        {
            Class = "Net",
            Manufacturer = "Intel Corporation",
            Title = "Intel: Wi-Fi 6 AX201",
            Raw = "Intel - Net - 23.10.0.8"
        });
        Assert.Contains("Сетевой адаптер (Intel)", net.What);
        Assert.Contains("интернет", net.Impact);

        var unknown = Drivers.DescribeDriverUpdate(new DriverUpdate
        {
            Class = "CustomDevice",
            Title = "Generic Device",
            Description = "Исправление работы датчика.",
            Raw = "Vendor - CustomDevice - 1.0"
        });
        Assert.Contains("Драйвер устройства", unknown.What);
        Assert.Contains("Исправление работы датчика.", unknown.Impact);
    }

    [Fact]
    public void ParseAllPendingOutput_читает_дополнительные_поля_драйвера()
    {
        const string json = """
            [{"Kind":"D","Id":"11111111-1111-1111-1111-111111111111","Title":"NVIDIA - Display - 32.0.15.6094","Class":"Display","Date":"15.08.2026","Size":612.5,"Hidden":false,"Desc":"NVIDIA Display driver update.","Maker":"NVIDIA","Model":"GeForce RTX 4060","Provider":"NVIDIA","Ver":"32.0.15.6094"}]
            """;
        var (software, drivers, err) = WinUpdate.ParseAllPendingOutput(0, json);
        Assert.Null(err);
        Assert.Empty(software);
        var drv = Assert.Single(drivers);
        Assert.Equal("NVIDIA Display driver update.", drv.Description);
        Assert.Equal("NVIDIA", drv.Manufacturer);
        Assert.Equal("GeForce RTX 4060", drv.Model);
        Assert.Equal("NVIDIA", drv.Provider);
        Assert.Equal("32.0.15.6094", drv.Version);
    }
}
