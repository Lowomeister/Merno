// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Merno.Core;

namespace Merno.Tests;

/// <summary>Повышенный helper принимает job/result только из временной папки пользователя.</summary>
public class ElevationTests
{
    [Fact]
    public void JobFilesAreAllowedOnlyInTemp()
    {
        string temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", "merno-job.json");
        Assert.True(ElevatedJobRunner.AllowedPath(temp));
        Assert.False(ElevatedJobRunner.AllowedPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "merno-job.json")));
        Assert.False(ElevatedJobRunner.AllowedPath(@"\\server\share\job.json"));
    }

    [Fact]
    public void EmptyJobIsRejected()
    {
        var r = ElevatedJobRunner.Execute(null);
        Assert.False(r.Ok);
    }

    [Fact]
    public void JobContractRoundTripsThroughJson()
    {
        var job = new ElevatedJob
        {
            Apply = new() { "gamemode" },
            Clean = new() { "tmp_user" },
            InstallApps = new() { "Google Chrome" },
            UninstallApps = new() { "Old App" },
            CloseAppsBeforeUninstall = true,
            InstallDriverUpdates = true,
            MuteGpuSound = true,
            WindowsUpdates = true,
            WindowsUpdateIds = new() { "12345678-1234-1234-1234-123456789012" },
            HideMenu = new() { "Поделиться|Файлы" },
            HideMenuItems = new() { "Создать|Фон папки" },
            ShowMenuItems = new() { "Открыть|Папки" },
            HideMenuJunk = true,
            ClassicMenu = true,
            RestoreMenu = true,
            RestartExplorer = true,
            Tool = "netreset",
            SoundDevices = new() { new() { Instance = "HDAUDIO\\1", Enabled = false } },
            SoundParts = new() { new() { Instance = "HDAUDIO\\1", Endpoint = "{1}", Capture = true, Enabled = false } },
            RemoveStartup = new() { new() { Kind = "Registry", Hive = "HKCU", RunKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Run", Name = "Old", Command = "C:\\Old\\old.exe" } },
            AutostartOn = true,
            RestorePoint = true
        };

        var copy = JsonSerializer.Deserialize<ElevatedJob>(JsonSerializer.Serialize(job));

        Assert.NotNull(copy);
        Assert.Equal(job.Apply, copy.Apply);
        Assert.Equal(job.Clean, copy.Clean);
        Assert.Equal(job.InstallApps, copy.InstallApps);
        Assert.Equal(job.UninstallApps, copy.UninstallApps);
        Assert.True(copy.CloseAppsBeforeUninstall);
        Assert.Equal(job.WindowsUpdateIds, copy.WindowsUpdateIds);
        Assert.Equal(job.HideMenu, copy.HideMenu);
        Assert.Equal(job.HideMenuItems, copy.HideMenuItems);
        Assert.Equal(job.ShowMenuItems, copy.ShowMenuItems);
        Assert.True(copy.HideMenuJunk && copy.RestoreMenu && copy.RestartExplorer);
        Assert.True(copy.ClassicMenu);
        Assert.Equal("netreset", copy.Tool);
        Assert.Equal("HDAUDIO\\1", copy.SoundDevices.Single().Instance);
        Assert.False(copy.SoundDevices.Single().Enabled);
        Assert.True(copy.SoundParts.Single().Capture);
        Assert.Equal("{1}", copy.SoundParts.Single().Endpoint);
        Assert.Equal("HKCU", copy.RemoveStartup.Single().Hive);
        Assert.Equal("Old", copy.RemoveStartup.Single().Name);
        Assert.Equal("C:\\Old\\old.exe", copy.RemoveStartup.Single().Command);
        Assert.True(copy.InstallDriverUpdates && copy.MuteGpuSound && copy.WindowsUpdates && copy.RestorePoint);
        Assert.True(copy.AutostartOn);
    }

    [Fact]
    public void PipeNameValidationAcceptsOnlyRandomMernoJobNames()
    {
        string valid = ElevatedJobRunner.NewPipeName();
        Assert.True(ElevatedJobRunner.IsValidPipeName(valid));
        Assert.False(ElevatedJobRunner.IsValidPipeName(""));
        Assert.False(ElevatedJobRunner.IsValidPipeName("Merno.Job.short"));
        Assert.False(ElevatedJobRunner.IsValidPipeName(@"..\Merno.Job.0123456789abcdef0123456789abcdef"));
        Assert.False(ElevatedJobRunner.IsValidPipeName("Other.Pipe.0123456789abcdef0123456789abcdef"));
    }

    [Fact]
    public async Task PipeExchangeStreamsStatusAndResult()
    {
        string pipeName = ElevatedJobRunner.NewPipeName();
        var statuses = new List<string>();
        var job = new ElevatedJob { Apply = new() { "gamemode", "power_high" }, Clean = new() { "tmp_user" } };

        using var server = NamedPipeServerStreamAcl.Create(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, Elevation.CreatePipeSecurity());

        var clientTask = Task.Run(() =>
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None);
            client.Connect(5_000);
            ElevatedJobRunner.RunPipeSession(client, isPrivileged: true, (received, report) =>
            {
                Assert.Equal(job.Apply, received.Apply);
                Assert.Equal(job.Clean, received.Clean);
                report?.Invoke("Применяю: Игровой режим…");
                report?.Invoke("Очищаю: Временные файлы…");
                return new ElevatedResult { Ok = true, Applied = 2, Freed = 4096 };
            });
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await server.WaitForConnectionAsync(cts.Token);
        var result = Elevation.RunPipeServerExchange(server, job, s => statuses.Add(s), null, cts.Token);
        await clientTask;

        Assert.True(result.Ok);
        Assert.Equal(2, result.Applied);
        Assert.Equal(4096, result.Freed);
        Assert.Equal(new[] { "Применяю: Игровой режим…", "Очищаю: Временные файлы…" }, statuses);
    }

    [Fact]
    public async Task PipeSessionRejectsUnprivilegedClient()
    {
        string pipeName = ElevatedJobRunner.NewPipeName();
        bool executed = false;

        using var server = NamedPipeServerStreamAcl.Create(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536, Elevation.CreatePipeSecurity());

        var clientTask = Task.Run(() =>
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.None);
            client.Connect(5_000);
            ElevatedJobRunner.RunPipeSession(client, isPrivileged: false, (_, _) =>
            {
                executed = true;
                return new ElevatedResult { Ok = true };
            });
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await server.WaitForConnectionAsync(cts.Token);
        var result = Elevation.RunPipeServerExchange(server, new ElevatedJob { Tool = "netreset" }, null, null, cts.Token);
        await clientTask;

        Assert.False(executed);
        Assert.False(result.Ok);
        Assert.Contains("прав", result.Message ?? "", StringComparison.OrdinalIgnoreCase);
    }
}
