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

    [Fact]
    public void AlreadyStoppedRaceOnSecondServiceAllowsCleanupAndRestoresBoth()
    {
        var state = new Dictionary<string, bool> { ["wuauserv"] = true, ["bits"] = true };
        var restored = new List<string>();
        bool cleaned = false;

        var error = Cleaner.CleanUpdateCacheCore(name => state[name], (name, start) =>
        {
            if (!start && name == "wuauserv")
            {
                state["wuauserv"] = false;
                // Simulate bits auto-stopping while wuauserv was stopping.
                state["bits"] = false;
                return 0;
            }
            if (!start && name == "bits")
                return Cleaner.ErrorServiceNotActive;
            state[name] = start;
            if (start) restored.Add(name);
            return 0;
        }, () => cleaned = !state["wuauserv"] && !state["bits"], _ => { });

        Assert.Null(error);
        Assert.True(cleaned);
        Assert.True(state["wuauserv"]);
        Assert.True(state["bits"]);
        Assert.Equal(new[] { "bits", "wuauserv" }, restored);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void AlreadyStoppedCodeWithoutConfirmedStoppedStateAbortsCleanup(bool? actualBitsState)
    {
        var state = new Dictionary<string, bool?> { ["wuauserv"] = true, ["bits"] = true };
        bool stopBitsCalled = false;
        bool cleaned = false;

        var error = Cleaner.CleanUpdateCacheCore(
            name => name == "bits" && stopBitsCalled ? actualBitsState : state[name],
            (name, start) =>
            {
                if (!start && name == "bits")
                {
                    stopBitsCalled = true;
                    return Cleaner.ErrorServiceNotActive;
                }
                state[name] = start;
                return 0;
            },
            () => cleaned = true,
            _ => { });

        Assert.NotNull(error);
        Assert.Contains("bits", error);
        Assert.False(cleaned);
        Assert.True(state["wuauserv"]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(null, true)]
    public void AlreadyRunningRaceDuringRestoreVerifiesActualRunningState(bool? postStartBitsState, bool expectError)
    {
        var state = new Dictionary<string, bool?> { ["wuauserv"] = true, ["bits"] = true };
        bool startBitsCalled = false;
        bool cleaned = false;

        var error = Cleaner.CleanUpdateCacheCore(
            name => name == "bits" && startBitsCalled ? postStartBitsState : state[name],
            (name, start) =>
            {
                if (start && name == "bits")
                {
                    startBitsCalled = true;
                    return Cleaner.ErrorServiceAlreadyRunning;
                }
                state[name] = start;
                return 0;
            },
            () => cleaned = true,
            _ => { });

        Assert.True(cleaned);
        Assert.True(state["wuauserv"]);
        if (expectError)
        {
            Assert.NotNull(error);
            Assert.Contains("bits", error);
        }
        else
        {
            Assert.Null(error);
        }
    }

    [Fact]
    public void MismatchedIdempotentExitCodesAreRejected()
    {
        // 1056 (already running) must never be accepted for stop even if state became false.
        var stopState = new Dictionary<string, bool> { ["wuauserv"] = true, ["bits"] = true };
        bool cleaned = false;
        var stopError = Cleaner.CleanUpdateCacheCore(name => stopState[name], (name, start) =>
        {
            stopState[name] = start;
            return !start && name == "bits" ? Cleaner.ErrorServiceAlreadyRunning : 0;
        }, () => cleaned = true, _ => { });

        Assert.NotNull(stopError);
        Assert.Contains("bits", stopError);
        Assert.False(cleaned);
        Assert.True(stopState["wuauserv"]);
        Assert.True(stopState["bits"]);

        // 1062 (not active) must never be accepted for start even if state became true.
        var startState = new Dictionary<string, bool> { ["wuauserv"] = true, ["bits"] = true };
        bool cleaned2 = false;
        var startError = Cleaner.CleanUpdateCacheCore(name => startState[name], (name, start) =>
        {
            startState[name] = start;
            return start && name == "bits" ? Cleaner.ErrorServiceNotActive : 0;
        }, () => cleaned2 = true, _ => { });

        Assert.True(cleaned2);
        Assert.NotNull(startError);
        Assert.Contains("bits", startError);
        Assert.True(startState["wuauserv"]);
    }

    [Fact]
    public void AsyncWaitConfirmsDelayedTransitionsAndAbortsWhenTransitionFails()
    {
        var state = new Dictionary<string, bool> { ["wuauserv"] = true, ["bits"] = true };
        bool cleaned = false;
        int waitCalls = 0;

        var okError = Cleaner.CleanUpdateCacheCore(
            name => state[name],
            (_, _) => 0,
            () => cleaned = !state["wuauserv"] && !state["bits"],
            _ => { },
            (name, expected) =>
            {
                waitCalls++;
                state[name] = expected;
                return expected;
            });

        Assert.Null(okError);
        Assert.True(cleaned);
        Assert.True(state["wuauserv"]);
        Assert.True(state["bits"]);
        Assert.Equal(4, waitCalls);

        var failState = new Dictionary<string, bool> { ["wuauserv"] = true, ["bits"] = true };
        bool cleanedOnFail = false;
        var failError = Cleaner.CleanUpdateCacheCore(
            name => failState[name],
            (_, _) => 0,
            () => cleanedOnFail = true,
            _ => { },
            (name, expected) =>
            {
                if (!expected && name == "bits") return true;
                failState[name] = expected;
                return expected;
            });

        Assert.NotNull(failError);
        Assert.Contains("bits", failError);
        Assert.False(cleanedOnFail);
        Assert.True(failState["wuauserv"]);
    }

    [Fact]
    public void PollServiceStateHandlesAsyncTransitionsGraceAndTimeouts()
    {
        static bool? RunPoll(uint?[] sequence, bool? expectedRunning, out long elapsedMs)
        {
            int idx = 0;
            long now = 0;
            var result = Cleaner.PollServiceState(
                () => idx < sequence.Length ? sequence[idx++] : sequence[^1],
                expectedRunning,
                timeoutMs: 30_000,
                steadyGraceMs: 1_000,
                ms => now += ms,
                () => now);
            elapsedMs = now;
            return result;
        }

        // Delayed stop: still RUNNING briefly, then STOP_PENDING, then STOPPED.
        Assert.False(RunPoll(
            [Cleaner.ServiceRunningState, Cleaner.ServiceRunningState, Cleaner.ServiceStopPending, Cleaner.ServiceStopped],
            expectedRunning: false, out _));

        // Stop that never leaves RUNNING returns true after grace without waiting full timeout.
        Assert.True(RunPoll([Cleaner.ServiceRunningState], expectedRunning: false, out long stopGraceElapsed));
        Assert.Equal(1_000, stopGraceElapsed);

        // Stop that reverts from STOP_PENDING back to RUNNING fails immediately.
        Assert.True(RunPoll(
            [Cleaner.ServiceStopPending, Cleaner.ServiceRunningState],
            expectedRunning: false, out long revertElapsed));
        Assert.Equal(200, revertElapsed);

        // Stop stuck in STOP_PENDING times out as unknown (null).
        Assert.Null(RunPoll([Cleaner.ServiceStopPending], expectedRunning: false, out long pendingElapsed));
        Assert.Equal(30_000, pendingElapsed);

        // Delayed start: still STOPPED briefly, then START_PENDING, then RUNNING.
        Assert.True(RunPoll(
            [Cleaner.ServiceStopped, Cleaner.ServiceStartPending, Cleaner.ServiceRunningState],
            expectedRunning: true, out _));

        // Start that drops from START_PENDING back to STOPPED fails immediately.
        Assert.False(RunPoll(
            [Cleaner.ServiceStartPending, Cleaner.ServiceStopped],
            expectedRunning: true, out long startFailElapsed));
        Assert.Equal(200, startFailElapsed);

        // Start that never leaves STOPPED returns false after grace.
        Assert.False(RunPoll([Cleaner.ServiceStopped], expectedRunning: true, out long startGraceElapsed));
        Assert.Equal(1_000, startGraceElapsed);
    }
}
