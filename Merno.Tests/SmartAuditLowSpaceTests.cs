// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class SmartAuditLowSpaceTests
{
    private const long Gb = 1024L * 1024L * 1024L;

    [Fact]
    public void IsLowSpaceDrive_TriggersForSsdByPercentOrLowFreeGb()
    {
        var ssdByPercent = new SmartAuditDriveSnapshot('C', "System", true, 500 * Gb, 95 * Gb); // 81% used
        Assert.True(SmartAudit.IsLowSpaceDrive(ssdByPercent, out string reason1));
        Assert.False(string.IsNullOrWhiteSpace(reason1));

        var ssdByFreeGb = new SmartAuditDriveSnapshot('C', "System", true, 100 * Gb, 22 * Gb); // 78% used, < 25 GB free
        Assert.True(SmartAudit.IsLowSpaceDrive(ssdByFreeGb, out string reason2));
        Assert.False(string.IsNullOrWhiteSpace(reason2));

        var ssdHealthy = new SmartAuditDriveSnapshot('C', "System", true, 500 * Gb, 150 * Gb); // 70% used, 150 GB free
        Assert.False(SmartAudit.IsLowSpaceDrive(ssdHealthy, out string reason3));
        Assert.Null(reason3);
    }

    [Fact]
    public void IsLowSpaceDrive_TriggersForHddByPercentOrLowFreeGb()
    {
        var hddByPercent = new SmartAuditDriveSnapshot('D', "Archive", false, 1000 * Gb, 140 * Gb); // 86% used
        Assert.True(SmartAudit.IsLowSpaceDrive(hddByPercent, out _));

        var hddByFreeGb = new SmartAuditDriveSnapshot('D', "Archive", false, 100 * Gb, 18 * Gb); // 82% used, < 20 GB free
        Assert.True(SmartAudit.IsLowSpaceDrive(hddByFreeGb, out _));

        var hddHealthy = new SmartAuditDriveSnapshot('D', "Archive", false, 1000 * Gb, 180 * Gb); // 82% used, 180 GB free
        Assert.False(SmartAudit.IsLowSpaceDrive(hddHealthy, out _));
    }

    [Fact]
    public void IsLowSpaceDrive_TinyPartitionDoesNotFalseTriggerOnAbsoluteGb()
    {
        var tinyVolume = new SmartAuditDriveSnapshot('E', "Small", true, 20 * Gb, 15 * Gb); // 25% used
        Assert.False(SmartAudit.IsLowSpaceDrive(tinyVolume, out _));
    }

    [Fact]
    public void SuggestOffloadDestination_PrefersHealthyHddOverSsdAndChecksCapacity()
    {
        var drives = new List<SmartAuditDriveSnapshot>
        {
            new('C', "System", true, 500 * Gb, 20 * Gb),
            new('D', "FastSSD", true, 1000 * Gb, 600 * Gb),
            new('E', "DataHDD", false, 2000 * Gb, 500 * Gb),
            new('F', "FullHDD", false, 1000 * Gb, 10 * Gb)
        };

        var dest = SmartAudit.SuggestOffloadDestination(drives, 'C', 10 * Gb);
        Assert.NotNull(dest);
        Assert.Equal('E', dest.Letter);

        // When requesting more than DataHDD can fit, fall back to FastSSD.
        var destLarge = SmartAudit.SuggestOffloadDestination(drives, 'C', 550 * Gb);
        Assert.NotNull(destLarge);
        Assert.Equal('D', destLarge.Letter);

        // When no drive has enough space + margin, return null.
        var destNone = SmartAudit.SuggestOffloadDestination(drives, 'C', 700 * Gb);
        Assert.Null(destNone);
    }

    [Fact]
    public void BuildDefaultOffloadTargetPath_FormatsRootVsProfilePaths()
    {
        string rootMove = SmartAudit.BuildDefaultOffloadTargetPath(@"D:\", 'C', null, "Movies");
        Assert.Equal(@"D:\Movies", rootMove);

        string profileMove = SmartAudit.BuildDefaultOffloadTargetPath(@"D:\", 'c', "Загрузки", "ubuntu.iso");
        Assert.Equal(@"D:\Перенесено с C\Загрузки\ubuntu.iso", profileMove);
    }

    [Fact]
    public void IsProtectedUserFolderRoot_ProtectsStandardProfileRootsOnly()
    {
        string profile = CleanupPaths.Profile;
        Assert.True(SmartAudit.IsProtectedUserFolderRoot(profile));
        Assert.True(SmartAudit.IsProtectedUserFolderRoot(Path.Combine(profile, "Downloads")));
        Assert.True(SmartAudit.IsProtectedUserFolderRoot(Path.Combine(profile, "Videos")));
        Assert.True(SmartAudit.IsProtectedUserFolderRoot(Path.Combine(profile, "Documents")));
        Assert.True(SmartAudit.IsProtectedUserFolderRoot(Path.Combine(profile, "Desktop")));
        Assert.True(SmartAudit.IsProtectedUserFolderRoot(Path.Combine(profile, "Pictures")));
        Assert.True(SmartAudit.IsProtectedUserFolderRoot(Path.Combine(profile, "Music")));

        // Subfolders and files inside Downloads are allowed.
        Assert.False(SmartAudit.IsProtectedUserFolderRoot(Path.Combine(profile, "Downloads", "Archive.zip")));
        Assert.False(SmartAudit.IsProtectedUserFolderRoot(Path.Combine(profile, "Videos", "OBS")));
    }

    [Fact]
    public void OrderNonPathApplyItems_RunsRecycleBinBeforeDeleteToRecycleBin()
    {
        var items = new List<SmartAuditItem>
        {
            new() { Id = "del", Category = SmartAuditCategory.SsdPressure, ActionKind = SmartAuditActionKind.DeleteToRecycleBin },
            new() { Id = "move", Category = SmartAuditCategory.SsdPressure, ActionKind = SmartAuditActionKind.MoveToDrive },
            new() { Id = "ai", Category = SmartAuditCategory.LocalAiModels },
            new() { Id = "rb", Category = SmartAuditCategory.RecycleBin }
        };

        var ordered = SmartAudit.OrderNonPathApplyItems(items);
        var ids = ordered.Select(i => i.Id).ToList();

        Assert.Equal("rb", ids[0]);
        Assert.True(ids.IndexOf("move") < ids.IndexOf("del"));
        Assert.Equal("del", ids[^1]);
    }

    [Fact]
    public void CopyFileVerified_CopiesByteExactAndCleansPartialOnCancel()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "MernoSmartAuditTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string src = Path.Combine(tempDir, "source.bin");
            string dst = Path.Combine(tempDir, "dest.bin");
            byte[] payload = new byte[128 * 1024];
            for (int i = 0; i < payload.Length; i++)
                payload[i] = (byte)((i * 31 + 7) & 0xFF);
            File.WriteAllBytes(src, payload);

            bool ok = SmartAudit.CopyFileVerified(src, dst, payload.Length, CancellationToken.None, out string err);
            Assert.True(ok, err);
            Assert.Equal(payload, File.ReadAllBytes(dst));

            // Pre-canceled token must fail and clean up partial destination file.
            string dstCanceled = Path.Combine(tempDir, "canceled.bin");
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            bool canceledOk = SmartAudit.CopyFileVerified(src, dstCanceled, payload.Length, cts.Token, out _);
            Assert.False(canceledOk);
            Assert.False(File.Exists(dstCanceled));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
