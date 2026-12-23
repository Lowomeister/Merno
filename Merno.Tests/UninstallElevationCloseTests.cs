// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.IO;
using Merno.Core;

namespace Merno.Tests;

/// <summary>Закрытие запущенных программ перед удалением.</summary>
public class UninstallElevationCloseTests
{
    [Fact]
    public void ProcessNamesAreReadableWithoutDuplicates()
    {
        using var process = Process.GetCurrentProcess();

        Assert.Equal(process.ProcessName, Uninstall.ProcessNames(new[] { process, process }));
    }

    [Fact]
    public void CloseRunningClosesSpawnedAppProcess()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-close-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Process? child = null;
        try
        {
            string exe = Path.Combine(dir, "merno-close-probe.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);
            child = Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false });
            Assert.NotNull(child);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                var found = Uninstall.RunningFor("merno-close-probe");
                foreach (var p in found) p.Dispose();
                if (found.Count > 0) break;
                Thread.Sleep(100);
            }
            Assert.False(child!.HasExited);

            var (ok, error) = Uninstall.CloseRunning(new InstalledApp { Name = "merno-close-probe" });

            Assert.True(ok, error);
            Assert.True(child.WaitForExit(5000));
        }
        finally
        {
            try { if (child != null && !child.HasExited) child.Kill(true); } catch { }
            child?.Dispose();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
