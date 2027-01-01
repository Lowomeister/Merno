// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class WingetSetupStopTests
{
    [Fact]
    public void CancelBeforeInstallDoesNotStartSetup()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        bool started = false;
        var exception = Assert.Throws<OperationCanceledException>(() =>
            WingetSetup.Install(_ => started = true, stop.Token));
        Assert.False(started);
        Assert.Equal(stop.Token, exception.CancellationToken);
    }

    [Fact]
    public void StopFromFirstProgressCallbackPrecedesNetworkAndFileAccess()
    {
        using var stop = new CancellationTokenSource();
        int calls = 0;
        var exception = Assert.Throws<OperationCanceledException>(() =>
            WingetSetup.Install(_ => { calls++; stop.Cancel(); }, stop.Token));
        Assert.Equal(stop.Token, exception.CancellationToken);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void InstallScriptChecksStopInsideDependencyLoopAndBeforeBundle()
    {
        const string guard = "if ($mernoStop -and $mernoStop.WaitOne(0)) { 'STOP:0:0'; return }";
        string script = WingetSetup.InstallScript(["first.appx", "user's.msix"], "user's.msixbundle");
        var pieces = script.Split(guard);
        Assert.Equal(3, pieces.Length);
        Assert.Contains("foreach ($d in @('first.appx','user''s.msix')) {", pieces[0]);
        Assert.DoesNotContain("Add-AppxPackage", pieces[0]);
        Assert.Contains("Add-AppxPackage -Path $d", pieces[1]);
        Assert.Contains("Add-AppxPackage -Path 'user''s.msixbundle'", pieces[2]);
        Assert.DoesNotContain("$_.Exception.Message", script);
    }

    [Fact]
    public void CancelledReadinessWaitDoesNotLaunchVersionCheck()
    {
        var stop = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() =>
            WingetSetup.WaitUntilReady(stop, () => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellationDuringVersionCheckPreventsRetryOrFalseSuccess(bool ready)
    {
        using var stop = new CancellationTokenSource();
        int calls = 0;
        Assert.Throws<OperationCanceledException>(() => WingetSetup.WaitUntilReady(stop.Token, () =>
        {
            calls++;
            stop.Cancel();
            return ready;
        }));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void FirstSuccessfulCheckCompletesWithoutExtraQuery()
    {
        int calls = 0;
        Assert.True(WingetSetup.WaitUntilReady(CancellationToken.None, () => ++calls == 1));
        Assert.Equal(1, calls);
    }
}
