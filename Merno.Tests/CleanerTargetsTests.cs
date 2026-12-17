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
}
