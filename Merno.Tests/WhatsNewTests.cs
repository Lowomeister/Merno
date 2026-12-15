// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO;

namespace Merno.Tests;

public class WhatsNewTests
{
    [Fact]
    public void ReadSeenWhatsNewVersionPrefersHighestParsedVersionAcrossUserAndCommonDirs()
    {
        string dir = Path.Combine(Path.GetTempPath(), "merno-wn-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string userFile = Path.Combine(dir, "user", "whatsnew-seen.txt");
            string commonFile = Path.Combine(dir, "common", "whatsnew-seen.txt");

            // Missing files return empty string.
            Assert.Equal("", MainWindow.ReadSeenWhatsNewVersion(userFile, commonFile));

            // Legacy common file only (e.g. from older admin run).
            MainWindow.WriteSeenWhatsNewVersion(commonFile, "1.0.1");
            Assert.Equal("1.0.1", MainWindow.ReadSeenWhatsNewVersion(userFile, commonFile));

            // Newer version written to per-user writable dir wins over older common file.
            MainWindow.WriteSeenWhatsNewVersion(userFile, "2.0.0");
            Assert.Equal("2.0.0", MainWindow.ReadSeenWhatsNewVersion(userFile, commonFile));

            // Newer version in common dir also wins over older user dir.
            MainWindow.WriteSeenWhatsNewVersion(commonFile, "2.0.1");
            Assert.Equal("2.0.1", MainWindow.ReadSeenWhatsNewVersion(userFile, commonFile));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
