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

    [Fact]
    public void MeasureDirectFiles_CountsOnlyDirectFilesIgnoringSubfolders()
    {
        using var area = new TestArea();
        area.WriteBytes("a.bin", 120);
        area.WriteBytes("b.bin", 80);
        area.WriteBytes(Path.Combine("nested", "big.bin"), 5000);

        Assert.Equal(200, DiskAnalyzer.MeasureDirectFiles(area.Root));
        Assert.Equal(5200, DiskAnalyzer.MeasureFolder(area.Root, CancellationToken.None));
    }

    [Fact]
    public void ScanFolderContents_DeepNestedDrillDownMeasuresEachLevelAccurately()
    {
        using var area = new TestArea();
        area.WriteBytes("root-loose.bin", 100);
        area.WriteBytes(Path.Combine("level1", "l1.bin"), 200);
        area.WriteBytes(Path.Combine("level1", "other", "o.bin"), 150);
        area.WriteBytes(Path.Combine("level1", "level2", "l2.bin"), 300);
        area.WriteBytes(Path.Combine("level1", "level2", "level3", "l3.bin"), 400);
        area.WriteBytes(Path.Combine("level1", "level2", "level3", "level4", "l4.bin"), 900);

        DiskFolderContents rootContents = DiskAnalyzer.ScanFolderContents(area.Root);
        Assert.Equal(100, rootContents.DirectFilesBytes);
        DiskFolderInfo level1Item = Assert.Single(rootContents.Subfolders);
        Assert.Equal("level1", level1Item.Label);
        Assert.Equal(200 + 150 + 300 + 400 + 900, level1Item.Bytes);

        DiskFolderContents level1Contents = DiskAnalyzer.ScanFolderContents(level1Item.Path);
        Assert.Equal(200, level1Contents.DirectFilesBytes);
        Assert.Equal(2, level1Contents.Subfolders.Count);
        Assert.Equal("level2", level1Contents.Subfolders[0].Label);
        Assert.Equal(300 + 400 + 900, level1Contents.Subfolders[0].Bytes);
        Assert.Equal("other", level1Contents.Subfolders[1].Label);
        Assert.Equal(150, level1Contents.Subfolders[1].Bytes);

        DiskFolderContents level2Contents = DiskAnalyzer.ScanFolderContents(level1Contents.Subfolders[0].Path);
        Assert.Equal(300, level2Contents.DirectFilesBytes);
        DiskFolderInfo level3Item = Assert.Single(level2Contents.Subfolders);
        Assert.Equal("level3", level3Item.Label);
        Assert.Equal(400 + 900, level3Item.Bytes);

        DiskFolderContents level3Contents = DiskAnalyzer.ScanFolderContents(level3Item.Path);
        Assert.Equal(400, level3Contents.DirectFilesBytes);
        DiskFolderInfo level4Item = Assert.Single(level3Contents.Subfolders);
        Assert.Equal("level4", level4Item.Label);
        Assert.Equal(900, level4Item.Bytes);

        DiskFolderContents level4Contents = DiskAnalyzer.ScanFolderContents(level4Item.Path);
        Assert.Equal(900, level4Contents.DirectFilesBytes);
        Assert.Empty(level4Contents.Subfolders);
    }

    [Fact]
    public void ScanFolderContents_MeasuresLooseFilesAndSkipsEmptySubfolders()
    {
        using var area = new TestArea();
        area.WriteBytes("archive.bin", 3000);
        area.WriteBytes("notes.txt", 500);
        area.WriteBytes("empty.dat", 0);
        area.WriteBytes(Path.Combine("SmallSub", "s.bin"), 250);
        area.WriteBytes(Path.Combine("LargeSub", "l.bin"), 900);
        Directory.CreateDirectory(Path.Combine(area.Root, "EmptySub"));

        DiskFolderContents contents = DiskAnalyzer.ScanFolderContents(area.Root);

        Assert.Equal(Path.GetFullPath(area.Root), contents.FolderPath);
        Assert.Equal(3500, contents.DirectFilesBytes);
        Assert.Equal(2, contents.Subfolders.Count);
        Assert.Equal("LargeSub", contents.Subfolders[0].Label);
        Assert.Equal(900, contents.Subfolders[0].Bytes);
        Assert.Equal("SmallSub", contents.Subfolders[1].Label);
        Assert.Equal(250, contents.Subfolders[1].Bytes);
    }

    [Fact]
    public void ScanFolderContents_AndScanSubfolders_ReturnUnlimitedSortedSubfoldersBeyondFifteen()
    {
        using var area = new TestArea();
        for (int i = 1; i <= 35; i++)
            area.WriteBytes(Path.Combine($"Sub_{i:D2}", "payload.bin"), i * 100);
        Directory.CreateDirectory(Path.Combine(area.Root, "EmptyOne"));

        DiskFolderContents contents = DiskAnalyzer.ScanFolderContents(area.Root);
        List<DiskFolderInfo> unlimited = DiskAnalyzer.ScanSubfolders(area.Root);

        Assert.Equal(35, contents.Subfolders.Count);
        Assert.Equal(35, unlimited.Count);
        Assert.Equal("Sub_35", contents.Subfolders[0].Label);
        Assert.Equal(3500, contents.Subfolders[0].Bytes);
        Assert.Equal("Sub_01", contents.Subfolders[^1].Label);
        Assert.Equal(100, contents.Subfolders[^1].Bytes);

        for (int i = 1; i < contents.Subfolders.Count; i++)
            Assert.True(contents.Subfolders[i - 1].Bytes >= contents.Subfolders[i].Bytes);
    }

    [Fact]
    public void ScanFolderContents_HandlesEdgeCasesAndSkippedDirectories()
    {
        using var area = new TestArea();

        // Empty folder
        DiskFolderContents emptyResult = DiskAnalyzer.ScanFolderContents(area.Root);
        Assert.Equal(0, emptyResult.DirectFilesBytes);
        Assert.Empty(emptyResult.Subfolders);

        // Missing, blank, file-not-directory, and UNC paths
        string missing = Path.Combine(area.Root, "does-not-exist");
        string filePath = Path.Combine(area.Root, "single.bin");
        area.WriteBytes("single.bin", 123);
        Assert.Empty(DiskAnalyzer.ScanFolderContents(missing).Subfolders);
        Assert.Equal(0, DiskAnalyzer.ScanFolderContents(missing).DirectFilesBytes);
        Assert.Empty(DiskAnalyzer.ScanFolderContents("   ").Subfolders);
        Assert.Empty(DiskAnalyzer.ScanFolderContents(filePath).Subfolders);
        Assert.Equal(0, DiskAnalyzer.ScanFolderContents(filePath).DirectFilesBytes);
        Assert.Empty(DiskAnalyzer.ScanFolderContents(@"\\server\share\folder").Subfolders);
        Assert.Equal(0, DiskAnalyzer.MeasureDirectFiles(@"\\server\share\folder"));

        // Skipped system directories
        string recycle = Path.Combine(area.Root, "$Recycle.Bin");
        area.WriteBytes(Path.Combine("$Recycle.Bin", "deleted.bin"), 4096);
        DiskFolderContents skippedResult = DiskAnalyzer.ScanFolderContents(recycle);
        Assert.Equal(0, skippedResult.DirectFilesBytes);
        Assert.Empty(skippedResult.Subfolders);
    }

    [Fact]
    public void ScanFolderContents_SkipsReparsePointsAndRejectsJunctionRoot()
    {
        using var area = new TestArea();
        string parent = Path.Combine(area.Root, "parent");
        string external = Path.Combine(area.Root, "external");
        Directory.CreateDirectory(parent);
        Directory.CreateDirectory(external);

        area.WriteBytes(Path.Combine("parent", "direct.bin"), 150);
        area.WriteBytes(Path.Combine("parent", "real-sub", "s.bin"), 250);
        area.WriteBytes(Path.Combine("external", "secret.bin"), 5000);

        string junction = Path.Combine(parent, "ext-junction");
        area.CreateJunction(junction, external);

        DiskFolderContents parentContents = DiskAnalyzer.ScanFolderContents(parent);
        Assert.Equal(150, parentContents.DirectFilesBytes);
        DiskFolderInfo onlySub = Assert.Single(parentContents.Subfolders);
        Assert.Equal("real-sub", onlySub.Label);
        Assert.Equal(250, onlySub.Bytes);

        DiskFolderContents junctionContents = DiskAnalyzer.ScanFolderContents(junction);
        Assert.Equal(0, junctionContents.DirectFilesBytes);
        Assert.Empty(junctionContents.Subfolders);
    }

    [Fact]
    public void ScanFolderContents_AndMeasureDirectFiles_RespectCancellation()
    {
        using var area = new TestArea();
        area.WriteBytes(Path.Combine("Sub", "file.bin"), 512);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => DiskAnalyzer.ScanFolderContents(area.Root, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => DiskAnalyzer.MeasureDirectFiles(area.Root, cts.Token));
    }

    [Fact]
    public void FindDuplicates_GroupsIdenticalFilesAndCalculatesReclaimableBytes()
    {
        using var area = new TestArea();
        byte[] contentA = Enumerable.Range(0, 2048).Select(i => (byte)(i % 251)).ToArray();
        byte[] contentB = Enumerable.Range(0, 512).Select(i => (byte)((i * 7) % 256)).ToArray();
        byte[] unique = Enumerable.Range(0, 512).Select(i => (byte)((i * 13) % 256)).ToArray();

        string a1 = area.WriteContent(Path.Combine("dir1", "copy1.bin"), contentA);
        string a2 = area.WriteContent(Path.Combine("dir2", "copy2.bin"), contentA);
        string a3 = area.WriteContent(Path.Combine("dir2", "nested", "copy3.bin"), contentA);
        string b1 = area.WriteContent("small1.bin", contentB);
        string b2 = area.WriteContent(Path.Combine("dir1", "small2.bin"), contentB);
        area.WriteContent("unique.bin", unique);

        DuplicateScanResult result = DiskAnalyzer.FindDuplicates(area.Root);

        Assert.Equal(6, result.ScannedFilesCount);
        Assert.Equal(0, result.SkippedFilesCount);
        Assert.Equal(2, result.Groups.Count);
        Assert.Equal(2048L * 2 + 512L, result.TotalReclaimableBytes);

        // Sorted by reclaimable bytes descending.
        DuplicateFileGroup largeGroup = result.Groups[0];
        Assert.Equal(2048, largeGroup.FileSize);
        Assert.Equal(2048L * 2, largeGroup.ReclaimableBytes);
        Assert.Equal(3, largeGroup.FilePaths.Count);
        Assert.Contains(a1, largeGroup.FilePaths);
        Assert.Contains(a2, largeGroup.FilePaths);
        Assert.Contains(a3, largeGroup.FilePaths);

        DuplicateFileGroup smallGroup = result.Groups[1];
        Assert.Equal(512, smallGroup.FileSize);
        Assert.Equal(512L, smallGroup.ReclaimableBytes);
        Assert.Equal(2, smallGroup.FilePaths.Count);
        Assert.Contains(b1, smallGroup.FilePaths);
        Assert.Contains(b2, smallGroup.FilePaths);
    }

    [Fact]
    public void FindDuplicates_SameSizeDifferentContent_AndPartialHashCollision_AreNotDuplicates()
    {
        using var area = new TestArea();
        int size = DiskAnalyzer.PartialHashChunkBytes * 4;
        byte[] first = Enumerable.Range(0, size).Select(i => (byte)(i % 253)).ToArray();
        byte[] second = (byte[])first.Clone();
        // Keep first and last chunks identical so stage 2 (partial hash) collides,
        // and mutate only a byte in the middle so stage 3 (full SHA-256) rejects it.
        second[size / 2] ^= 0xFF;

        area.WriteContent("alpha.bin", first);
        area.WriteContent("beta.bin", second);

        DuplicateScanResult result = DiskAnalyzer.FindDuplicates(area.Root);

        Assert.Equal(2, result.ScannedFilesCount);
        Assert.Empty(result.Groups);
        Assert.Equal(0, result.TotalReclaimableBytes);
    }

    [Fact]
    public void FindDuplicates_SkipsEmptyFiles()
    {
        using var area = new TestArea();
        area.WriteBytes("empty1.txt", 0);
        area.WriteBytes(Path.Combine("sub", "empty2.txt"), 0);
        area.WriteBytes("empty3.txt", 0);

        DuplicateScanResult result = DiskAnalyzer.FindDuplicates(area.Root);

        Assert.Equal(3, result.ScannedFilesCount);
        Assert.Empty(result.Groups);
        Assert.Equal(0, result.TotalReclaimableBytes);
    }

    [Fact]
    public void FindDuplicates_SkipsReparsePointsAndRejectsJunctionRoot()
    {
        using var area = new TestArea();
        string scanned = Path.Combine(area.Root, "scanned");
        string external = Path.Combine(area.Root, "external");
        Directory.CreateDirectory(scanned);
        Directory.CreateDirectory(external);

        byte[] payload = Enumerable.Range(0, 1024).Select(i => (byte)(i % 251)).ToArray();
        area.WriteContent(Path.Combine("scanned", "real.bin"), payload);
        area.WriteContent(Path.Combine("external", "duplicate-outside.bin"), payload);

        string junction = Path.Combine(scanned, "ext-link");
        area.CreateJunction(junction, external);

        DuplicateScanResult scannedResult = DiskAnalyzer.FindDuplicates(scanned);
        Assert.Equal(1, scannedResult.ScannedFilesCount);
        Assert.Empty(scannedResult.Groups);

        DuplicateScanResult junctionRootResult = DiskAnalyzer.FindDuplicates(junction);
        Assert.Equal(0, junctionRootResult.ScannedFilesCount);
        Assert.Empty(junctionRootResult.Groups);
    }

    [Fact]
    public void FindDuplicates_RespectsCancellationAndInvalidInputs()
    {
        using var area = new TestArea();
        byte[] payload = new byte[128];
        area.WriteContent("a.bin", payload);
        area.WriteContent("b.bin", payload);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => DiskAnalyzer.FindDuplicates(area.Root, cts.Token));
        Assert.Empty(DiskAnalyzer.FindDuplicates(Path.Combine(area.Root, "missing")).Groups);
        Assert.Empty(DiskAnalyzer.FindDuplicates(@"\\server\share\folder").Groups);
        Assert.Empty(DiskAnalyzer.FindDuplicates("   ").Groups);
    }

    [Fact]
    public void MoveFileToRecycleBin_RejectsInvalidPathsAndDirectories()
    {
        using var area = new TestArea();
        Assert.False(DiskAnalyzer.MoveFileToRecycleBin(""));
        Assert.False(DiskAnalyzer.MoveFileToRecycleBin(@"\\server\share\file.txt"));
        Assert.False(DiskAnalyzer.MoveFileToRecycleBin(Path.Combine(area.Root, "does-not-exist.txt")));
        Assert.False(DiskAnalyzer.MoveFileToRecycleBin(area.Root));
    }

    private sealed class TestArea : IDisposable
    {
        private readonly List<string> _junctions = new();

        internal string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "merno-disk-analyzer-" + Guid.NewGuid().ToString("N"));

        internal TestArea() => Directory.CreateDirectory(Root);

        internal void WriteBytes(string relativePath, int size) =>
            WriteContent(relativePath, new byte[size]);

        internal string WriteContent(string relativePath, byte[] content)
        {
            string fullPath = Path.GetFullPath(Path.Combine(Root, relativePath));
            if (!fullPath.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Path escapes test root.", nameof(relativePath));

            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllBytes(fullPath, content);
            return fullPath;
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
