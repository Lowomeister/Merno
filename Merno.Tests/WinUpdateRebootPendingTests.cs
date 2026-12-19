// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class WinUpdateRebootPendingTests
{
    [Fact]
    public void HasPendingFileReplacement_ReturnsFalseForNullOrEmpty()
    {
        Assert.False(WinUpdate.HasPendingFileReplacement(null));
        Assert.False(WinUpdate.HasPendingFileReplacement(Array.Empty<string>()));
    }

    [Fact]
    public void HasPendingFileReplacement_ReturnsFalseForSingleDelayedDelete()
    {
        // Exact EdgeUpdate entry observed in Windows PendingFileRenameOperations
        string[] edgeUpdate =
        [
            @"*1\??\C:\Program Files (x86)\Microsoft\EdgeUpdate\1.3.327.25",
            ""
        ];
        Assert.False(WinUpdate.HasPendingFileReplacement(edgeUpdate));

        string[] whitespaceDest =
        [
            @"\??\C:\Windows\Temp\cleanup.tmp",
            "   "
        ];
        Assert.False(WinUpdate.HasPendingFileReplacement(whitespaceDest));
    }

    [Fact]
    public void HasPendingFileReplacement_ReturnsFalseForMultipleDelayedDeletes()
    {
        string[] ops =
        [
            @"*1\??\C:\Program Files (x86)\Microsoft\EdgeUpdate\1.3.327.25",
            "",
            @"\??\C:\Users\Test\AppData\Local\Temp\old.tmp",
            "",
            @"\??\C:\ProgramData\Updater\stale.bin",
            ""
        ];
        Assert.False(WinUpdate.HasPendingFileReplacement(ops));
    }

    [Fact]
    public void HasPendingFileReplacement_ReturnsTrueForRealFileReplacement()
    {
        string[] renameWithoutBang =
        [
            @"\??\C:\Windows\Temp\new.dll",
            @"\??\C:\Program Files\App\target.dll"
        ];
        Assert.True(WinUpdate.HasPendingFileReplacement(renameWithoutBang));

        string[] overwriteWithLeadingBang =
        [
            @"\??\C:\Windows\Temp\new.dll",
            @"!\??\C:\Program Files\App\target.dll"
        ];
        Assert.True(WinUpdate.HasPendingFileReplacement(overwriteWithLeadingBang));
    }

    [Fact]
    public void HasPendingFileReplacement_ReturnsTrueForMixedDeletesAndReplacement()
    {
        string[] ops =
        [
            @"*1\??\C:\Program Files (x86)\Microsoft\EdgeUpdate\1.3.327.25",
            "",
            @"\??\C:\Windows\Temp\staged.sys",
            @"!\??\C:\Windows\System32\drivers\staged.sys",
            @"\??\C:\Windows\Temp\cleanup2.tmp",
            ""
        ];
        Assert.True(WinUpdate.HasPendingFileReplacement(ops));
    }

    [Fact]
    public void HasPendingFileReplacement_ReturnsFalseForOddLengthTrailingSourceWithoutDestination()
    {
        string[] singleOrphan =
        [
            @"\??\C:\Windows\Temp\orphan.tmp"
        ];
        Assert.False(WinUpdate.HasPendingFileReplacement(singleOrphan));

        string[] deleteThenOrphan =
        [
            @"*1\??\C:\Program Files (x86)\Microsoft\EdgeUpdate\1.3.327.25",
            "",
            @"\??\C:\Windows\Temp\orphan.tmp"
        ];
        Assert.False(WinUpdate.HasPendingFileReplacement(deleteThenOrphan));

        string[] emptySourceWithDest =
        [
            "",
            @"\??\C:\Windows\Temp\dest.dll"
        ];
        Assert.False(WinUpdate.HasPendingFileReplacement(emptySourceWithDest));
    }
}
