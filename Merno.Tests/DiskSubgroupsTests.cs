// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Diagnostics;
using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class DiskSubgroupsTests
{
    [Fact]
    public void ScanSubfolders_SortsDescendingSkipsEmptyAndRespectsLimit()
    {
        using var area = new TestArea();
        area.WriteBytes(Path.Combine("Alpha", "a.bin"), 200);
        area.WriteBytes(Path.Combine("Beta", "nested", "b1.bin"), 700);
        area.WriteBytes(Path.Combine("Beta", "b2.bin"), 300);
        area.WriteBytes(Path.Combine("Gamma", "g.bin"), 600);
        area.WriteBytes("root-only.bin", 5000);
        Directory.CreateDirectory(Path.Combine(area.Root, "EmptyDir"));

        List<DiskFolderInfo> allSubs = DiskAnalyzer.ScanSubfolders(area.Root, maxResults: 15);

        Assert.Equal(3, allSubs.Count);
        Assert.Equal("Beta", allSubs[0].Label);
        Assert.Equal(1000, allSubs[0].Bytes);
        Assert.Equal(Path.Combine(area.Root, "Beta"), allSubs[0].Path);

        Assert.Equal("Gamma", allSubs[1].Label);
        Assert.Equal(600, allSubs[1].Bytes);

        Assert.Equal("Alpha", allSubs[2].Label);
        Assert.Equal(200, allSubs[2].Bytes);

        List<DiskFolderInfo> topTwo = DiskAnalyzer.ScanSubfolders(area.Root, maxResults: 2);
        Assert.Equal(2, topTwo.Count);
        Assert.Equal("Beta", topTwo[0].Label);
        Assert.Equal("Gamma", topTwo[1].Label);
    }

    [Fact]
    public void ScanSubfolders_SurfacesSteamCommonGamesDirectlyWithoutDoubleCounting()
    {
        using var area = new TestArea();
        string steamLib = Path.Combine(area.Root, "SteamLibrary");
        area.WriteBytes(Path.Combine("SteamLibrary", "steamapps", "common", "Cyberpunk 2077", "bin", "game.pak"), 2500);
        area.WriteBytes(Path.Combine("SteamLibrary", "steamapps", "common", "Hades", "hades.pak"), 1200);
        area.WriteBytes(Path.Combine("SteamLibrary", "steamapps", "workshop", "content", "mod.bin"), 800);
        area.WriteBytes(Path.Combine("SteamLibrary", "userdata", "12345", "save.dat"), 400);
        Directory.CreateDirectory(Path.Combine(steamLib, "steamapps", "common", "EmptyGame"));

        List<DiskFolderInfo> subs = DiskAnalyzer.ScanSubfolders(steamLib, maxResults: 15);

        Assert.Equal(4, subs.Count);
        Assert.DoesNotContain(subs, x => string.Equals(x.Label, "steamapps", StringComparison.OrdinalIgnoreCase));

        Assert.Equal("Cyberpunk 2077", subs[0].Label);
        Assert.Equal(2500, subs[0].Bytes);
        Assert.Equal(Path.Combine(steamLib, "steamapps", "common", "Cyberpunk 2077"), subs[0].Path);

        Assert.Equal("Hades", subs[1].Label);
        Assert.Equal(1200, subs[1].Bytes);

        Assert.Equal(Path.Combine("steamapps", "workshop"), subs[2].Label);
        Assert.Equal(800, subs[2].Bytes);

        Assert.Equal("userdata", subs[3].Label);
        Assert.Equal(400, subs[3].Bytes);
    }

    [Fact]
    public void ScanSubfolders_WhenRootIsSteamApps_SurfacesCommonGamesDirectly()
    {
        using var area = new TestArea();
        string steamApps = Path.Combine(area.Root, "Steam", "steamapps");
        area.WriteBytes(Path.Combine("Steam", "steamapps", "common", "Dota 2", "pak01.vpk"), 1800);
        area.WriteBytes(Path.Combine("Steam", "steamapps", "downloading", "temp.bin"), 350);

        List<DiskFolderInfo> subs = DiskAnalyzer.ScanSubfolders(steamApps, maxResults: 15);

        Assert.Equal(2, subs.Count);
        Assert.Equal("Dota 2", subs[0].Label);
        Assert.Equal(1800, subs[0].Bytes);
        Assert.Equal(Path.Combine(steamApps, "common", "Dota 2"), subs[0].Path);

        Assert.Equal("downloading", subs[1].Label);
        Assert.Equal(350, subs[1].Bytes);
    }

    [Fact]
    public void ScanSubfolders_SkipsReparsePointsAndCyclesIncludingSteamCommonJunction()
    {
        using var area = new TestArea();
        string library = Path.Combine(area.Root, "SteamLibrary");
        string external = Path.Combine(area.Root, "ExternalGames");
        Directory.CreateDirectory(Path.Combine(library, "steamapps"));
        Directory.CreateDirectory(external);

        area.WriteBytes(Path.Combine("ExternalGames", "LinkedGame", "big.bin"), 4000);
        area.WriteBytes(Path.Combine("SteamLibrary", "userdata", "local.bin"), 300);

        area.CreateJunction(Path.Combine(library, "steamapps", "common"), external);
        area.CreateJunction(Path.Combine(library, "loop-link"), library);

        List<DiskFolderInfo> subs = DiskAnalyzer.ScanSubfolders(library, maxResults: 15);

        Assert.Single(subs);
        Assert.Equal("userdata", subs[0].Label);
        Assert.Equal(300, subs[0].Bytes);
    }

    [Fact]
    public void ScanSubfolders_HandlesInvalidInputsAndCancellation()
    {
        using var area = new TestArea();
        area.WriteBytes(Path.Combine("Child", "file.bin"), 128);

        Assert.Empty(DiskAnalyzer.ScanSubfolders(Path.Combine(area.Root, "missing")));
        Assert.Empty(DiskAnalyzer.ScanSubfolders("   "));
        Assert.Empty(DiskAnalyzer.ScanSubfolders(area.Root, maxResults: 0));
        Assert.Empty(DiskAnalyzer.ScanSubfolders(area.Root, maxResults: -3));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => DiskAnalyzer.ScanSubfolders(area.Root, 15, cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => DiskAnalyzer.ScanFolders(area.Root, cts.Token));
    }

    [Fact]
    public void ScanFolders_ReturnsUnlimitedSortedListBeyondTopTen()
    {
        using var area = new TestArea();
        for (int i = 1; i <= 15; i++)
        {
            area.WriteBytes(Path.Combine($"Folder_{i:D2}", "data.bin"), i * 100);
        }

        List<DiskFolderInfo> top10 = DiskAnalyzer.ScanTopFolders(area.Root, maxResults: 10);
        List<DiskFolderInfo> all = DiskAnalyzer.ScanFolders(area.Root);

        Assert.Equal(10, top10.Count);
        Assert.Equal(15, all.Count);
        Assert.Equal("Folder_15", all[0].Label);
        Assert.Equal(1500, all[0].Bytes);
        Assert.Equal("Folder_01", all[^1].Label);
        Assert.Equal(100, all[^1].Bytes);

        for (int i = 1; i < all.Count; i++)
            Assert.True(all[i - 1].Bytes >= all[i].Bytes);
    }

    private sealed class TestArea : IDisposable
    {
        private readonly List<string> _junctions = new();

        internal string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "merno-disk-subgroups-" + Guid.NewGuid().ToString("N"));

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
                }
            }

            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch
            {
            }
        }
    }
}
