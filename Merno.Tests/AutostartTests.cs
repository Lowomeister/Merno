// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Проверка чтения задания автозапуска Merno без запуска PowerShell (COM Schedule.Service + запасной разбор XML schtasks).
/// </summary>
public class AutostartTests
{
    private const string SampleTaskXml = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>Запуск Merno в трее при входе в Windows</Description>
          </RegistrationInfo>
          <Actions Context="Author">
            <Exec>
              <Command>"C:\Program Files\Merno\Merno.exe"</Command>
              <Arguments>--tray</Arguments>
              <WorkingDirectory>C:\Program Files\Merno</WorkingDirectory>
            </Exec>
          </Actions>
        </Task>
        """;

    [Fact]
    public void ParseTaskCommandXmlExtractsQuotedAndEscapedCommand()
    {
        Assert.Equal(@"C:\Program Files\Merno\Merno.exe", Autostart.ParseTaskCommandXml(SampleTaskXml));

        string withBomAndEntity = "\uFEFF" + SampleTaskXml.Replace(
            @"""C:\Program Files\Merno\Merno.exe""",
            @"  &quot;C:\Program Files\A &amp; B\Merno.exe&quot;  ");
        Assert.Equal(@"C:\Program Files\A & B\Merno.exe", Autostart.ParseTaskCommandXml(withBomAndEntity));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not xml at all")]
    [InlineData("<Task><Actions></Actions></Task>")]
    [InlineData("<Task><Actions><Exec><Command>   \"\"  </Command></Exec></Actions></Task>")]
    [InlineData("<!DOCTYPE foo [<!ENTITY xxe 'bad'>]><Task><Actions><Exec><Command>&xxe;</Command></Exec></Actions></Task>")]
    public void ParseTaskCommandXmlRejectsInvalidOrEmptyInput(string xml)
    {
        Assert.Null(Autostart.ParseTaskCommandXml(xml));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  \"\"  ", null)]
    [InlineData(" \"C:\\Program Files\\Merno\\Merno.exe\" ", @"C:\Program Files\Merno\Merno.exe")]
    [InlineData(@"C:\Program Files\Merno\Merno.exe", @"C:\Program Files\Merno\Merno.exe")]
    public void NormalizeTaskCommandTrimsWhitespaceAndQuotes(string raw, string expected)
    {
        Assert.Equal(expected, Autostart.NormalizeTaskCommand(raw));
    }

    [Fact]
    public void TaskCommandFromUsesComResultWithoutRunningSchtasks()
    {
        int schtasksCalls = 0;

        string found = Autostart.TaskCommandFrom(
            () => (true, "\"C:\\Program Files\\Merno\\Merno.exe\""),
            () => { schtasksCalls++; return (0, SampleTaskXml); });

        Assert.Equal(@"C:\Program Files\Merno\Merno.exe", found);
        Assert.Equal(0, schtasksCalls);

        string missing = Autostart.TaskCommandFrom(
            () => (true, null),
            () => { schtasksCalls++; return (0, SampleTaskXml); });

        Assert.Null(missing);
        Assert.Equal(0, schtasksCalls);
    }

    [Fact]
    public void TaskCommandFromFallsBackToSchtasksOnlyWhenComFails()
    {
        int schtasksCalls = 0;

        string fallbackOk = Autostart.TaskCommandFrom(
            () => (false, null),
            () => { schtasksCalls++; return (0, SampleTaskXml); });

        Assert.Equal(@"C:\Program Files\Merno\Merno.exe", fallbackOk);
        Assert.Equal(1, schtasksCalls);

        string fallbackErr = Autostart.TaskCommandFrom(
            () => (false, null),
            () => { schtasksCalls++; return (1, "ERROR: The system cannot find the file specified."); });

        Assert.Null(fallbackErr);
        Assert.Equal(2, schtasksCalls);
    }

    [Fact]
    public void ComQueryReportsMissingTaskAsHandledNull()
    {
        var (handled, cmd) = Autostart.TryReadTaskCommandCom("Merno_Test_Missing_" + Guid.NewGuid().ToString("N"));
        Assert.True(handled);
        Assert.Null(cmd);
    }

    [Fact]
    public void AutostartSourceDoesNotInvokePowerShell()
    {
        string root = null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Merno.csproj"))) { root = d.FullName; break; }
        Assert.NotNull(root);

        string src = File.ReadAllText(Path.Combine(root, "Core", "Autostart.cs"));
        Assert.DoesNotContain("Sh.PS(", src, StringComparison.Ordinal);
        Assert.DoesNotContain("Get-ScheduledTask", src, StringComparison.OrdinalIgnoreCase);
    }
}
