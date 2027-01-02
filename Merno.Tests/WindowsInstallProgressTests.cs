// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

[Collection("System operation")]
public class WindowsInstallProgressTests
{
    [Fact]
    public void ConfirmedListCannotExpandWhenWindowsFindsNewUpdates()
    {
        var one = new WinPending { Id = Guid.NewGuid().ToString(), Title = "First" };
        var two = new WinPending { Id = Guid.NewGuid().ToString(), Title = "Second" };
        var list = new List<WinPending>
        {
            one, two, new() { Id = "missing" }, new() { Id = Guid.NewGuid().ToString(), IsHidden = true }
        };
        var all = WinUpdate.SnapshotVisible(list);
        var selected = WinUpdate.SnapshotVisible(list, [two.Id]);
        list.Add(new WinPending { Id = Guid.NewGuid().ToString() });
        one.Title = "Changed";
        Assert.Equal(2, all.Count);
        Assert.Equal("First", all[0].Title);
        Assert.Equal(two.Id, Assert.Single(selected).Id);
        Assert.Empty(WinUpdate.SnapshotVisible(list, []));
    }

    [Theory]
    [InlineData("TOTAL:1\nRES:1:0", 1)]
    [InlineData("TOTAL:1\nRES:1:0", -1)]
    [InlineData("TOTAL:1\nRES:1:maybe", 0)]
    [InlineData("TOTAL:1\nRES:2:0", 0)]
    [InlineData("TOTAL:0\nRES:1:0", 0)]
    [InlineData("TOTAL:0\nRES:invalid:0", 0)]
    [InlineData("TOTAL:1\nSTATE:1:1\nRES:1:0", 0)]
    [InlineData("TOTAL:1\nRES:1:0\nRES:1:0", 0)]
    [InlineData("TOTAL:1\nERR:private\nRES:1:0", 0)]
    [InlineData("RES:1:0", 0)]
    public void ProcessFailuresAndInvalidRepliesDoNotReportSuccess(string output, int exitCode)
    {
        var result = WinUpdate.ParseInstallOutput(output, false, psCode: exitCode);
        Assert.NotNull(result.Error);
        Assert.DoesNotContain("private", result.Error);
    }

    [Fact]
    public void TimeoutAndLostProcessPreserveConfirmedWorkAndRestart()
    {
        var stream = new WinUpdate.InstallProgress(null);
        stream.Accept("TOTAL:2");
        stream.Accept("STATE:1:1");
        stream.Accept("STATE:2:");
        var timeout = WinUpdate.ParseInstallOutput(Sh.TimedOut, false, psCode: -1, lastState: stream.LastState);
        Assert.Equal(1, timeout.Installed);
        Assert.True(timeout.Reboot);
        Assert.Contains("ожидания", timeout.Error);
        var error = WinUpdate.ParseInstallOutput("TOTAL:2\nSTATE:1:1\nERR:private", false);
        Assert.Equal(1, error.Installed);
        Assert.True(error.Reboot);
        Assert.NotNull(error.Error);
        Assert.DoesNotContain("private", error.Error);
    }

    [Fact]
    public void CancelBeforeSearchDoesNotOpenSession()
    {
        Assert.Throws<OperationCanceledException>(() =>
            WinUpdate.InstallAll(null, stop: new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task TimeoutDoesNotReleaseTheGateWhileTheChildFinishes()
    {
        using var signal = new UpdateStop(CancellationToken.None);
        // The child only waits for an event. No COM session or Windows changes.
        var (code, output) = Sh.PSInstall(signal,
            "if ($mernoStop.WaitOne(10000)) { [Threading.Thread]::Sleep(400) }", 1);
        Assert.Equal(-1, code);
        Assert.Equal(Sh.TimedOut, output);
        using var blocked = SystemOperation.TryEnter();
        Assert.Null(blocked);
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (SystemOperation.InstallerFinishing) await Task.Delay(20, wait.Token);
        using var available = SystemOperation.TryEnter();
        Assert.NotNull(available);
    }

    [Theory]
    [InlineData(120, 10000)]
    [InlineData(0, 120)]
    public async Task SilentInstallerSurvivesIdleAndTotalTimeout(int idle, int total)
    {
        // A harmless stand-in for a silent installer. Its natural exit signals completion.
        var name = @"Local\MernoSilent-" + Guid.NewGuid().ToString("N");
        using var completed = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var result = Sh.RunStream(Sh.Sys32(@"WindowsPowerShell\v1.0\powershell.exe"),
            $"-NoProfile -NonInteractive -Command \"Start-Sleep -Milliseconds 800; [Threading.EventWaitHandle]::OpenExisting('{name}').Set()\"",
            null, total, CancellationToken.None, installerStarted: () => true, idleTimeoutMs: idle);
        Assert.Equal((-1, Sh.TimedOut), result);
        using (var blocked = SystemOperation.TryEnter()) Assert.Null(blocked);
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (SystemOperation.InstallerFinishing) await Task.Delay(20, wait.Token);
        Assert.True(completed.WaitOne(0));
        using var available = SystemOperation.TryEnter();
        Assert.NotNull(available);
    }

    [Fact]
    public async Task CancellingStreamWaitKeepsStartedInstallerAndBlocksOtherOperations()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int started = 0;
        var (code, output) = Sh.RunStream(Sh.Sys32(@"WindowsPowerShell\v1.0\powershell.exe"),
            "-NoProfile -NonInteractive -Command \"Write-Output 'installer-started'; Start-Sleep -Seconds 3\"",
            line =>
            {
                if (line != "installer-started") return;
                Volatile.Write(ref started, 1);
                stop.Cancel();
            }, 15_000, stop.Token, installerStarted: () => Volatile.Read(ref started) == 1);

        Assert.Equal(-1, code);
        Assert.Equal(Sh.InstallerWaitCancelled, output);
        using (var blocked = SystemOperation.TryEnter()) Assert.Null(blocked);
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (SystemOperation.InstallerFinishing) await Task.Delay(20, wait.Token);
        using var available = SystemOperation.TryEnter();
        Assert.NotNull(available);
    }

    // Only the loop is run. No Windows Update session, COM objects or actual installers.
    private const string FakeSession = """
        $ErrorActionPreference = 'Stop'
        function New-MernoUpdateCollection { return ,([System.Collections.ArrayList]::new()) }
        $list = @(
          [pscustomobject]@{ Title='First'; EulaAccepted=$true; IsDownloaded=$false },
          [pscustomobject]@{ Title='Second'; EulaAccepted=$true; IsDownloaded=$true }
        )
        $s = [pscustomobject]@{}
        $s | Add-Member ScriptMethod CreateUpdateDownloader {
          $d = [pscustomobject]@{ Updates=$null }
          $d | Add-Member ScriptMethod Download {
            if ($cancelDownload) { [void]$mernoStop.Set() }
            $r = [pscustomobject]@{ ResultCode=3 }
            $r | Add-Member ScriptMethod GetUpdateResult { [pscustomobject]@{ ResultCode=2 } }
            return $r
          }
          return $d
        }
        $s | Add-Member ScriptMethod CreateUpdateInstaller {
          $i = [pscustomobject]@{ Updates=$null }
          $i | Add-Member ScriptMethod Install {
            $r = [pscustomobject]@{ ResultCode=2; RebootRequired=$true }
            $r | Add-Member ScriptMethod GetUpdateResult { [pscustomobject]@{ ResultCode=2 } }
            return $r
          }
          return $i
        }
        """;

    [Fact]
    public void FakeDownloaderFailureCannotEmitDoneOrStartInstallation()
    {
        using var stop = new UpdateStop(CancellationToken.None);
        var events = new List<WinProgress>();
        var progress = new WinUpdate.InstallProgress(events.Add);
        Assert.DoesNotContain("-ComObject", WinUpdate.InstallLoop);
        var (code, output) = Sh.PSInstall(stop, FakeSession + "\n" + WinUpdate.InstallLoop, 20000, progress.Accept);
        Assert.True(code == 0, output);
        var result = WinUpdate.ParseInstallOutput(output, false, psCode: code);
        Assert.Equal(1, result.Installed);
        Assert.True(result.Reboot);
        Assert.NotNull(result.Error);
        Assert.Contains(events, e => e.Index == 1 && e.Stage == WinStage.Failed && e.Note != null);
        Assert.DoesNotContain(events, e => e.Index == 1 && e.Stage is WinStage.Installing or WinStage.Done);
        Assert.Equal(2, Assert.Single(events, e => e.Stage == WinStage.Done).Index);
    }

    [Fact]
    public void FakeDownloadCanStopBeforeInstallerStarts()
    {
        using var signal = new UpdateStop(CancellationToken.None);
        var script = FakeSession + "\n$cancelDownload=$true; $list[0].IsDownloaded=$true\n" + WinUpdate.InstallLoop;
        Assert.DoesNotContain("-ComObject", script);
        var (code, output) = Sh.PSInstall(signal, script, 20000);
        Assert.True(code == 0, output);
        Assert.Contains("STOP:0:0", output);
        Assert.DoesNotContain("STAGE:install", output);
        Assert.DoesNotContain("DONE:", output);
        Assert.DoesNotContain("ITEM:2", output);
    }
}
