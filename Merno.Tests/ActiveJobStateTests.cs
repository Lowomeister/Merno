// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class ActiveJobStateTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), "merno-test-activejob-" + Guid.NewGuid().ToString("N"), "active-job.json");

    [Fact]
    public void WriteReadClear_RoundTripsAliveState()
    {
        string path = TempFile();
        try
        {
            var info = new ActiveJobInfo
            {
                JobId = "job-123",
                HelperPid = 4242,
                Title = "Установка программ",
                CurrentStep = "Устанавливаю 7-Zip…",
                Done = 1,
                Total = 3,
                StartedUtc = DateTime.UtcNow.AddSeconds(-5),
                UpdatedUtc = DateTime.UtcNow
            };
            ActiveJobState.Write(info, path);

            var read = ActiveJobState.TryReadAlive(path, pid => pid == 4242);
            Assert.NotNull(read);
            Assert.Equal("job-123", read!.JobId);
            Assert.Equal(4242, read.HelperPid);
            Assert.Equal("Установка программ", read.Title);
            Assert.Equal("Устанавливаю 7-Zip…", read.CurrentStep);
            Assert.Equal(1, read.Done);
            Assert.Equal(3, read.Total);

            ActiveJobState.Clear("other-job", path);
            Assert.True(File.Exists(path)); // different jobId must not wipe active job

            ActiveJobState.Clear("job-123", path);
            Assert.False(File.Exists(path));
        }
        finally
        {
            var dir = Path.GetDirectoryName(path);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TryReadAlive_DeadPid_ReturnsNullAndCleansStaleFile()
    {
        string path = TempFile();
        try
        {
            ActiveJobState.Write(new ActiveJobInfo
            {
                JobId = "stale-1",
                HelperPid = 999999,
                Title = "Очистка диска",
                CurrentStep = "Временные файлы"
            }, path);
            Assert.True(File.Exists(path));

            var read = ActiveJobState.TryReadAlive(path, _ => false);
            Assert.Null(read);
            Assert.False(File.Exists(path));
        }
        finally
        {
            var dir = Path.GetDirectoryName(path);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void UpdateStep_DoesNotInflateDoneCount_AndItemsTrackRealCompletion()
    {
        var info = new ActiveJobInfo
        {
            JobId = "job-upgrade-28",
            HelperPid = 4242,
            Title = "Обновление программ",
            CurrentStep = "Запуск…",
            Done = 0,
            Total = 28,
            StartedUtc = DateTime.UtcNow.AddSeconds(-20),
            UpdatedUtc = DateTime.UtcNow,
            Items = Enumerable.Range(1, 28)
                .Select(i => new ActiveJobItem { Name = $"App {i}", State = "Wait" })
                .ToList()
        };

        info.MarkItemNow("App 1");
        for (int i = 0; i < 50; i++)
            info.UpdateStep($"App 1: скачиваю — {i} МБ");

        Assert.Equal(0, info.Done);
        Assert.Equal(28, info.Total);
        Assert.Equal("Now", info.Items[0].State);
        Assert.Equal("App 1: скачиваю — 49 МБ", info.CurrentStep);

        info.MarkItemResult("App 1", "Done");
        info.MarkItemNow("App 2");
        Assert.Equal(1, info.Done);
        Assert.Equal("Done", info.Items[0].State);
        Assert.Equal("Now", info.Items[1].State);

        info.MarkItemResult("App 2", "Failed", "Ошибка winget");
        Assert.Equal(2, info.Done);
        Assert.Equal("Failed", info.Items[1].State);
        Assert.Equal("Ошибка winget", info.Items[1].Note);
    }

    [Fact]
    public void WriteRead_RoundTripsItems_AndLegacyJsonWithoutItemsLoadsSafely()
    {
        string path = TempFile();
        try
        {
            var info = new ActiveJobInfo
            {
                JobId = "job-items",
                HelperPid = 1234,
                Title = "Обновление программ",
                CurrentStep = "Обновляю 7-Zip…",
                Done = 1,
                Total = 2,
                StartedUtc = DateTime.UtcNow.AddSeconds(-10),
                UpdatedUtc = DateTime.UtcNow,
                Items =
                [
                    new ActiveJobItem { Name = "7-Zip", State = "Done" },
                    new ActiveJobItem { Name = "Git", State = "Now" }
                ]
            };
            ActiveJobState.Write(info, path);

            var read = ActiveJobState.TryReadAlive(path, pid => pid == 1234);
            Assert.NotNull(read);
            Assert.Equal(2, read!.Items.Count);
            Assert.Equal("7-Zip", read.Items[0].Name);
            Assert.Equal("Done", read.Items[0].State);
            Assert.Equal("Git", read.Items[1].Name);
            Assert.Equal("Now", read.Items[1].State);

            // Legacy active-job.json without Items field must still deserialize cleanly.
            File.WriteAllText(path, """{"JobId":"legacy","HelperPid":1234,"Title":"Обновление программ","CurrentStep":"Шаг","Done":28,"Total":28}""");
            var legacy = ActiveJobState.TryReadAlive(path, pid => pid == 1234);
            Assert.NotNull(legacy);
            Assert.Empty(legacy!.Items);
            Assert.Equal(28, legacy.Done);
        }
        finally
        {
            var dir = Path.GetDirectoryName(path);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void BuildJobItems_UpgradeApps_MatchesQueuedCount()
    {
        var job = new ElevatedJob
        {
            UpgradeApps = Enumerable.Range(1, 28)
                .Select(i => new WingetUpgradeCommand { Id = $"Vendor.App{i}", Name = $"App {i}" })
                .ToList()
        };

        var items = ElevatedJobRunner.BuildJobItems(job);
        Assert.Equal(28, items.Count);
        Assert.All(items, it => Assert.Equal("Wait", it.State));
        Assert.Equal("App 1", items[0].Name);
        Assert.Equal("App 28", items[27].Name);
    }
}
