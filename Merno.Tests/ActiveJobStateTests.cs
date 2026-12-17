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
}
