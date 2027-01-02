// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public sealed class WingetRequestsTests
{
    [Theory]
    [InlineData("winget.exe", "StopProcess")]
    [InlineData(@"C:\Program Files\WindowsApps\WINGET.EXE", "StopProcess")]
    [InlineData("dism.exe", "LeaveRunning")]
    [InlineData("SFC.EXE", "LeaveRunning")]
    [InlineData("diagnostic.exe", "StopTree")]
    public void TimeoutPolicyProtectsInstallersAndWindows(string file, string action) =>
        Assert.Equal(action, Sh.OnTimeout(file).ToString());

    [Theory]
    [InlineData("--version", true)]
    [InlineData("show --id Vendor.One", true)]
    [InlineData("search editor", true)]
    [InlineData("upgrade --accept-source-agreements --disable-interactivity", true)]
    [InlineData("upgrade --accept-source-agreements --disable-interactivity --source winget", true)]
    [InlineData("upgrade --accept-source-agreements --disable-interactivity --source msstore", true)]
    [InlineData("upgrade --accept-source-agreements --disable-interactivity --source winget --all", false)]
    [InlineData("upgrade --id Vendor.One", false)]
    [InlineData("install --id Vendor.One", false)]
    [InlineData("uninstall --id Vendor.One", false)]
    [InlineData("source update --name winget", false)]
    public void OnlyKnownReadsCanShareResults(string args, bool share) =>
        Assert.Equal(share, WingetRequests.IsQuery(args));

    [Fact]
    public void ThirdReadTimesOutInQueueWithoutStartingAndSlotCanBeReused()
    {
        using var requests = new WingetRequests();
        var result = requests.Run("winget.exe", "--version", 5000, false, _ =>
            requests.Run("winget.exe", "show --id B", 5000, false, _ =>
                requests.Run("winget.exe", "show --id C", 10, false, _ => throw new InvalidOperationException())));
        Assert.Equal((-1, Sh.TimedOut), result);
        Assert.Equal((0, "C"), requests.Run("winget.exe", "show --id C", 5000, false, _ => (0, "C")));
    }

    [Fact]
    public void DuplicateDoesNotStartAnotherProcessOrCancelOriginal()
    {
        using var requests = new WingetRequests();
        // Пока первый вызов не вернулся, повторный может только ждать его результат.
        var result = requests.Run("winget.exe", "--version", 100, false, _ =>
        {
            var duplicate = requests.Run("winget.exe", "--version", 100, false, _ => throw new InvalidOperationException());
            Assert.Equal((-1, Sh.TimedOut), duplicate);
            return (0, "original");
        });
        Assert.Equal((0, "original"), result);
        Assert.Equal((0, "fresh"), requests.Run("winget.exe", "--version", 100, false, _ => (0, "fresh")));
    }

    [Fact]
    public void PostInstallVerificationDoesNotJoinAnOlderQuery()
    {
        using var requests = new WingetRequests();
        var result = requests.Run("winget.exe", "--version", 5000, false, _ =>
        {
            requests.Run("winget.exe", "upgrade --id App.Installer", 5000, true, _ => (0, ""));
            return requests.Run("winget.exe", "--version", 5000, false, _ => (0, "new"));
        });
        Assert.Equal((0, "new"), result);
    }

    [Fact]
    public void QueryCoalescingIgnoresDifferentTimeoutsAndRespectsMutationGeneration()
    {
        using var requests = new WingetRequests();
        int launches = 0;
        var r1 = requests.Run("winget.exe", "show --id Vendor.One", 8000, false, _ =>
        {
            launches++;
            var dup = requests.Run("winget.exe", "show --id Vendor.One", 30000, false, _ =>
            {
                launches++;
                return (0, "duplicate");
            });
            // Same key despite different timeout -> joins active request and times out waiting on itself.
            Assert.Equal((-1, Sh.TimedOut), dup);
            return (0, "first");
        });
        Assert.Equal((0, "first"), r1);
        Assert.Equal(1, launches);

        // A query started after a mutation begins must not join a pre-mutation read.
        var afterMutationStart = requests.Run("winget.exe", "--version", 5000, false, _ =>
            requests.Run("winget.exe", "install --id Vendor.One", 5000, false, _ =>
                requests.Run("winget.exe", "--version", 5000, false, _ => (0, "fresh"))));
        Assert.Equal((0, "fresh"), afterMutationStart);
    }
}
