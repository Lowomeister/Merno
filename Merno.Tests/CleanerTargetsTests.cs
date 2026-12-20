// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class CleanerTargetsTests
{
    [Fact]
    public void Targets_HasExactly7Categories_WithoutRemovedOnes()
    {
        var targets = Cleaner.Targets(@"C:\Users\Test", @"C:\Windows", @"C:\ProgramData");
        var ids = targets.Select(t => t.Id).ToHashSet();

        Assert.Equal(7, targets.Count);
        Assert.Contains("tmp", ids);
        Assert.Contains("wu_cache", ids);
        Assert.Contains("recycle", ids);
        Assert.Contains("browser_cache", ids);
        Assert.Contains("app_cache", ids);
        Assert.Contains("leftovers", ids);
        Assert.Contains("dumps_logs", ids);

        Assert.DoesNotContain("winsxs", ids);
        Assert.DoesNotContain("thumbs", ids);
        Assert.DoesNotContain("shader", ids);
    }

    [Fact]
    public void Targets_DefaultsAreOnlyTmpAndWuCache()
    {
        var targets = Cleaner.Targets(@"C:\Users\Test", @"C:\Windows", @"C:\ProgramData");
        var defaults = targets.Where(t => t.Default).Select(t => t.Id).OrderBy(x => x).ToArray();

        Assert.Equal(new[] { "tmp", "wu_cache" }, defaults);
    }

    [Fact]
    public void BrowserCache_IncludesPreviewChannelsForSupportedBrowsers()
    {
        const string profile = @"C:\Users\Test";
        var targets = Cleaner.Targets(profile, @"C:\Windows", @"C:\ProgramData");
        var browserPaths = targets.Single(t => t.Id == "browser_cache").Paths;

        Assert.Contains(profile + @"\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Google\Chrome Beta\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Google\Chrome Dev\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Google\Chrome SxS\User Data\Default\Cache\Cache_Data", browserPaths);

        Assert.Contains(profile + @"\AppData\Local\Microsoft\Edge\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Microsoft\Edge Beta\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Microsoft\Edge Dev\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Microsoft\Edge SxS\User Data\Default\Cache\Cache_Data", browserPaths);

        Assert.Contains(profile + @"\AppData\Local\BraveSoftware\Brave-Browser\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\BraveSoftware\Brave-Browser-Beta\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\BraveSoftware\Brave-Browser-Nightly\User Data\Default\Cache\Cache_Data", browserPaths);

        Assert.Contains(profile + @"\AppData\Local\Opera Software\Opera Stable\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Opera Software\Opera GX Stable\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Opera Software\Opera Next\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Opera Software\Opera Developer\Cache\Cache_Data", browserPaths);

        Assert.Contains(profile + @"\AppData\Local\Vivaldi\User Data\Default\Cache\Cache_Data", browserPaths);
        Assert.Contains(profile + @"\AppData\Local\Vivaldi Snapshot\User Data\Default\Cache\Cache_Data", browserPaths);

        Assert.All(browserPaths, p =>
        {
            Assert.DoesNotContain("%", p);
            Assert.NotNull(CleanupPaths.Normalize(p));
        });
    }

    [Fact]
    public void DumpsLogs_IncludesLiveKernelReports()
    {
        var targets = Cleaner.Targets(@"C:\Users\Test", @"C:\Windows", @"C:\ProgramData");
        var dumpPaths = targets.Single(t => t.Id == "dumps_logs").Paths;

        Assert.Contains(@"C:\Windows\LiveKernelReports", dumpPaths);
    }
}
