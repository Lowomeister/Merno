// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class UpdateCacheSafetyTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void RestoresOnlyOriginallyRunningServices(bool wu, bool bits)
    {
        var state = new Dictionary<string, bool> { ["wuauserv"] = wu, ["bits"] = bits };
        var calls = new List<string>();
        string error = Cleaner.CleanUpdateCacheCore(name => state[name], (name, start) =>
        {
            calls.Add(name);
            state[name] = start;
            return 0;
        }, () => calls.Add(state.Values.Any(x => x) ? "busy" : "clean"), calls.Add);

        Assert.Null(error);
        Assert.Equal(wu, state["wuauserv"]);
        Assert.Equal(bits, state["bits"]);
        Assert.Equal(wu ? 2 : 0, calls.Count(x => x == "wuauserv"));
        Assert.Equal(bits ? 2 : 0, calls.Count(x => x == "bits"));
        Assert.Single(calls, x => x == "clean");
    }

    [Fact]
    public void UnknownSecondStatePreventsAnyChange()
    {
        var calls = new List<string>();
        var error = Cleaner.CleanUpdateCacheCore(name => name == "bits" ? null : true,
            (name, _) => { calls.Add(name); return 0; }, () => calls.Add("clean"), calls.Add);
        Assert.Contains("bits", error);
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedSecondStopRestoresBothEvenAfterPartialSuccess(bool throws)
    {
        var state = new Dictionary<string, bool> { ["wuauserv"] = true, ["bits"] = true };
        var restored = new List<string>();
        var log = new List<string>();
        bool cleaned = false;
        var error = Cleaner.CleanUpdateCacheCore(name => state[name], (name, start) =>
        {
            state[name] = start;
            if (start) restored.Add(name);
            else if (name == "bits")
            {
                if (throws) throw new InvalidOperationException("private path");
                return -1;
            }
            return 0;
        }, () => cleaned = true, log.Add);
        Assert.Contains("bits", error);
        Assert.False(cleaned);
        Assert.Equal(new[] { "bits", "wuauserv" }, restored);
        Assert.DoesNotContain("private path", string.Join(" ", log));
    }

    [Fact]
    public void SuccessfulCommandWithoutStateChangeDoesNotPermitDeletion()
    {
        bool cleaned = false;
        var error = Cleaner.CleanUpdateCacheCore(_ => true, (_, _) => 0, () => cleaned = true, _ => { });
        Assert.NotNull(error);
        Assert.False(cleaned);
    }

    [Fact]
    public void ExternalRestartBeforeDeletionAbortsCleanup()
    {
        int reads = 0;
        bool cleaned = false;
        var error = Cleaner.CleanUpdateCacheCore(name => name == "bits" && ++reads > 1,
            (_, _) => 0, () => cleaned = true, _ => { });
        Assert.NotNull(error);
        Assert.False(cleaned);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoreFailureIsReportedAndDoesNotPreventRestoringOtherService(bool cleanupThrows)
    {
        var state = new Dictionary<string, bool> { ["wuauserv"] = true, ["bits"] = true };
        bool attempted = false;
        var error = Cleaner.CleanUpdateCacheCore(name => state[name], (name, start) =>
        {
            if (start && name == "bits") throw new UnauthorizedAccessException("private path");
            state[name] = start;
            return 0;
        }, () =>
        {
            attempted = true;
            if (cleanupThrows) throw new InvalidOperationException("private path");
        }, _ => { });
        Assert.True(attempted);
        Assert.True(state["wuauserv"]);
        Assert.False(state["bits"]);
        Assert.Contains("bits", error);
        Assert.DoesNotContain("private path", error);
        Assert.Equal(cleanupThrows, error.Contains("завершить очистку"));
    }
}
