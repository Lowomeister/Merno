// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

public class HomeOptimizationTests
{
    private static Tweak Setting(string id) => new() { Id = id, Name = id };
    private static CleanTarget Target(string id) => new() { Id = id, Name = id, Default = true };
    private sealed class Session(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    [Fact]
    public void RechecksConfirmedItemsAndClosesBackupBeforeCleanup()
    {
        var calls = new List<string>();
        var steps = new List<(int, int)>();
        var ops = new FirstRunOps
        {
            BeginBackupSession = () => { calls.Add("begin"); return new Session(() => calls.Add("end")); },
            IsTweakApplied = t => t.Id == "already",
            ApplyTweak = t => calls.Add("apply " + t.Id),
            SaveBackup = () => calls.Add("save"),
            RefreshAppx = _ => calls.Add("refresh")
        };
        var result = HomeOptimization.RunConfirmed([Setting("already"), Setting("new")], [Target("tmp")],
            ops, c => { calls.Add("clean " + c.Id); return new(42, false, false, null); },
            (done, freed) => { calls.Add($"report {done.Single().Id} {freed}"); return "report.txt"; },
            (_, step, total) => steps.Add((step, total)), name => calls.Add("ok " + name));

        Assert.False(result.HasIssues);
        Assert.Equal("new", Assert.Single(result.Applied).Id);
        Assert.Equal(42, result.Freed);
        Assert.Equal("report.txt", result.ReportPath);
        Assert.Equal(new[] { "begin", "apply new", "ok new", "save", "end", "clean tmp", "report new 42" }, calls);
        Assert.Equal(new[] { (0, 4), (1, 4), (2, 4), (3, 4), (4, 4) }, steps);
    }

    [Fact]
    public void FailedAndSkippedStepsStayDistinctAndRawExceptionsAreNotLogged()
    {
        var logs = new List<string>();
        var ops = new FirstRunOps
        {
            ApplyTweak = t => { if (t.Id == "bad") throw new IOException("private"); },
            LogWarn = logs.Add
        };
        var result = HomeOptimization.RunConfirmed([Setting("bad"), Setting("ok")],
            [Target("busy"), Target("partial"), Target("error")], ops, c => c.Id switch
            {
                "busy" => new(0, true, false, "private"),
                "partial" => new(12, false, true, "private"),
                _ => throw new UnauthorizedAccessException("private")
            }, (_, _) => "report.txt", (_, _, _) => { }, _ => { });
        Assert.True(result.HasIssues);
        Assert.Equal("ok", Assert.Single(result.Applied).Id);
        Assert.Equal(new[] { "bad", "partial", "error" }, result.Failed);
        Assert.Equal("busy", Assert.Single(result.Skipped));
        Assert.Equal(12, result.Freed);
        Assert.Equal(2, logs.Count);
        Assert.All(logs, entry => Assert.DoesNotContain("private", entry));
    }

    [Fact]
    public void FailedBackupPreventsAnyCleanupOrReport()
    {
        bool closed = false;
        var ops = new FirstRunOps
        {
            BeginBackupSession = () => new Session(() => closed = true),
            SaveBackup = () => throw new IOException()
        };
        Assert.Throws<IOException>(() => HomeOptimization.RunConfirmed([Setting("ok")], [Target("tmp")],
            ops, _ => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException(),
            (_, _, _) => { }, _ => { }));
        Assert.True(closed);
    }

    [Fact]
    public void CancellationPropagatesAfterSavingBackupAndStopsSubsequentActions()
    {
        var attempted = new List<string>();
        bool saved = false;
        var ops = new FirstRunOps
        {
            ApplyTweak = t => { attempted.Add(t.Id); throw new OperationCanceledException(); },
            SaveBackup = () => saved = true
        };
        Assert.Throws<OperationCanceledException>(() => HomeOptimization.RunConfirmed(
            [Setting("stop"), Setting("next")], [Target("tmp")], ops, _ => throw new InvalidOperationException(),
            (_, _) => throw new InvalidOperationException(), (_, _, _) => { }, _ => { }));
        Assert.True(saved);
        Assert.Equal("stop", Assert.Single(attempted));
    }

    [Fact]
    public void NoAutomaticExecutionOfActionsWithSeparateConfirmations()
    {
        var ops = new FirstRunOps { BeginBackupSession = () => throw new IOException() };
        void Run(IReadOnlyList<Tweak> tweaks, IReadOnlyList<CleanTarget> targets) =>
            HomeOptimization.RunConfirmed(tweaks, targets, ops,
                _ => throw new IOException(), (_, _) => throw new IOException(), (_, _, _) => { }, _ => { });
        foreach (var t in new[] { new Tweak { CanRevert = false }, new Tweak { Risk = 2 }, new Tweak { Confirm = "?" } })
            Assert.Throws<InvalidOperationException>(() => Run([Setting("first"), t], []));
        foreach (var target in new[]
        {
            new CleanTarget(), new CleanTarget { Default = true, Recycle = true },
            new CleanTarget { Default = true, Dism = true }, new CleanTarget { Default = true, Leftovers = true }
        })
            Assert.Throws<InvalidOperationException>(() => Run([Setting("first")], [target]));
    }

    [Fact]
    public void MissingReportPreservesAppliedActionsButCannotReportSuccess()
    {
        var messages = new List<string>();
        var result = HomeOptimization.RunConfirmed([Setting("ok")], [], new FirstRunOps(),
            _ => throw new IOException(), (_, _) => null, (text, _, _) => messages.Add(text), _ => { });
        Assert.True(result.HasIssues);
        Assert.Null(result.ReportPath);
        Assert.Single(result.Applied);
        Assert.Equal("Есть замечания", messages[^1]);
    }
}
