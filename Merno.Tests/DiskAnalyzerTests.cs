// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Diagnostics;
using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class DiskAnalyzerTests
{
    [Fact]
    public void MeasureFolder_SumsNestedFilesAccurately()
    {
        using var area = new TestArea();
        area.WriteBytes("root.bin", 120);
        area.WriteBytes(Path.Combine("sub1", "a.bin"), 250);
        area.WriteBytes(Path.Combine("sub1", "deep", "b.bin"), 630);
        Directory.CreateDirectory(Path.Combine(area.Root, "empty-sub"));

        long total = DiskAnalyzer.MeasureFolder(area.Root, CancellationToken.None);

        Assert.Equal(1000, total);
    }

    [Fact]
    public void MeasureFolder_ReturnsZeroForMissingOrEmptyFolder()
    {
        using var area = new TestArea();
        string missing = Path.Combine(area.Root, "does-not-exist");

        Assert.Equal(0, DiskAnalyzer.MeasureFolder(area.Root, CancellationToken.None));
        Assert.Equal(0, DiskAnalyzer.MeasureFolder(missing, CancellationToken.None));
        Assert.Equal(0, DiskAnalyzer.MeasureFolder("   ", CancellationToken.None));
    }

    [Fact]
    public void MeasureFolder_SkipsWinSxSAndSystemFolders()
    {
        using var area = new TestArea();
        area.WriteBytes(Path.Combine("Windows", "System32", "keep.bin"), 300);
        area.WriteBytes(Path.Combine("Windows", "WinSxS", "skip.bin"), 4096);
        area.WriteBytes(Path.Combine("$Recycle.Bin", "deleted.bin"), 2048);
        area.WriteBytes(Path.Combine("System Volume Information", "tracking.bin"), 1024);

        long total = DiskAnalyzer.MeasureFolder(area.Root, CancellationToken.None);

        Assert.Equal(300, total);
    }

    [Fact]
    public void MeasureFolder_SkipsReparsePointsAndCycles()
    {
        using var area = new TestArea();
        string scanned = Path.Combine(area.Root, "scanned");
        string external = Path.Combine(area.Root, "external");
        Directory.CreateDirectory(scanned);
        Directory.CreateDirectory(external);

        area.WriteBytes(Path.Combine("scanned", "real.bin"), 150);
        area.WriteBytes(Path.Combine("external", "elsewhere.bin"), 900);

        area.CreateJunction(Path.Combine(scanned, "external-link"), external);
        area.CreateJunction(Path.Combine(scanned, "self-loop"), scanned);

        long total = DiskAnalyzer.MeasureFolder(scanned, CancellationToken.None);

        Assert.Equal(150, total);
    }

    [Fact]
    public void ScanTopFolders_SortsDescendingAndSkipsEmptyFolders()
    {
        using var area = new TestArea();
        area.WriteBytes(Path.Combine("Small", "s.bin"), 100);
        area.WriteBytes(Path.Combine("Large", "nested", "l1.bin"), 800);
        area.WriteBytes(Path.Combine("Large", "l2.bin"), 400);
        area.WriteBytes(Path.Combine("Medium", "m.bin"), 500);
        Directory.CreateDirectory(Path.Combine(area.Root, "Empty"));

        List<DiskFolderInfo> results = DiskAnalyzer.ScanTopFolders(area.Root, maxResults: 10);

        Assert.Equal(3, results.Count);
        Assert.Equal("Large", results[0].Label);
        Assert.Equal(1200, results[0].Bytes);
        Assert.Equal(Path.Combine(area.Root, "Large"), results[0].Path);

        Assert.Equal("Medium", results[1].Label);
        Assert.Equal(500, results[1].Bytes);

        Assert.Equal("Small", results[2].Label);
        Assert.Equal(100, results[2].Bytes);
    }

    [Fact]
    public void ScanTopFolders_RespectsMaxResults()
    {
        using var area = new TestArea();
        area.WriteBytes(Path.Combine("FolderA", "a.bin"), 400);
        area.WriteBytes(Path.Combine("FolderB", "b.bin"), 900);
        area.WriteBytes(Path.Combine("FolderC", "c.bin"), 700);
        area.WriteBytes(Path.Combine("FolderD", "d.bin"), 200);

        List<DiskFolderInfo> topTwo = DiskAnalyzer.ScanTopFolders(area.Root, maxResults: 2);

        Assert.Equal(2, topTwo.Count);
        Assert.Equal(900, topTwo[0].Bytes);
        Assert.Equal(700, topTwo[1].Bytes);
    }

    [Fact]
    public void ScanTopFolders_ReturnsEmptyForInvalidInputs()
    {
        using var area = new TestArea();
        area.WriteBytes(Path.Combine("SomeFolder", "f.bin"), 256);

        Assert.Empty(DiskAnalyzer.ScanTopFolders(Path.Combine(area.Root, "missing"), maxResults: 5));
        Assert.Empty(DiskAnalyzer.ScanTopFolders(area.Root, maxResults: 0));
        Assert.Empty(DiskAnalyzer.ScanTopFolders(area.Root, maxResults: -1));
        Assert.Empty(DiskAnalyzer.ScanTopFolders("  ", maxResults: 5));
    }

    [Fact]
    public void CancellationToken_CancelsMeasureFolderAndScanTopFolders()
    {
        using var area = new TestArea();
        area.WriteBytes(Path.Combine("Folder", "file.bin"), 512);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => DiskAnalyzer.MeasureFolder(area.Root, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => DiskAnalyzer.ScanTopFolders(area.Root, 10, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => DiskAnalyzer.AnalyzeDriveBreakdown(area.Root, cts.Token));
    }

    [Fact]
    public void AnalyzeDriveBreakdown_SeparatesSystemAndAppsFromUserData()
    {
        using var area = new TestArea();
        area.WriteBytes("pagefile.sys", 500);
        area.WriteBytes(Path.Combine("Windows", "System32", "kernel.bin"), 700);
        area.WriteBytes(Path.Combine("Program Files", "App", "app.bin"), 1200);
        area.WriteBytes(Path.Combine("MySteam", "steamapps", "game.bin"), 800);
        area.WriteBytes(Path.Combine("Photos", "vacation.jpg"), 950);

        DriveStorageBreakdown breakdown = DiskAnalyzer.AnalyzeDriveBreakdown(area.Root);

        Assert.Equal(1200, breakdown.SystemBytes);
        Assert.Equal(2000, breakdown.AppsBytes);
    }

    [Fact]
    public void AnalyzeDriveBreakdown_ReturnsZeroForMissingOrInvalidInput()
    {
        using var area = new TestArea();
        Assert.Equal(new DriveStorageBreakdown(0, 0), DiskAnalyzer.AnalyzeDriveBreakdown("  "));
        Assert.Equal(new DriveStorageBreakdown(0, 0), DiskAnalyzer.AnalyzeDriveBreakdown(Path.Combine(area.Root, "missing")));
    }

    private sealed class TestArea : IDisposable
    {
        private readonly List<string> _junctions = new();

        internal string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "merno-disk-analyzer-" + Guid.NewGuid().ToString("N"));

        internal TestArea() => Directory.CreateDirectory(Root);

        internal void WriteBytes(string relativePath, int size)
        {
            string fullPath = Path.GetFullPath(Path.Combine(Root, relativePath));
            if (!fullPath.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Path escapes test root.", nameof(relativePath));

            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllBytes(fullPath, new byte[size]);
        }

        internal void CreateJunction(string aliasPath, string targetPath)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Arguments = $"/d /c mklink /J \"{aliasPath}\" \"{targetPath}\""
            };

            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Failed to start cmd.exe for mklink.");
            if (!process.WaitForExit(10_000))
            {
                process.Kill(true);
                throw new TimeoutException("Junction creation timed out.");
            }

            Assert.Equal(0, process.ExitCode);
            _junctions.Add(aliasPath);
        }

        public void Dispose()
        {
            foreach (string junction in _junctions)
            {
                try
                {
                    if (Directory.Exists(junction))
                        Directory.Delete(junction, recursive: false);
                }
                catch
                {
                    // Игнорируем ошибки очистки временного junction.
                }
            }

            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch
            {
                // Игнорируем ошибки очистки временной папки.
            }
        }
    }
}
