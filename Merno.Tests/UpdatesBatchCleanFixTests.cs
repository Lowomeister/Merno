// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using System.Diagnostics;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Regression tests for Windows Update, Drivers, Batch progress/process cleanup, and Clean post-processing fixes.
/// </summary>
[Collection("System operation")]
public class UpdatesBatchCleanFixTests
{
    [Fact]
    public void WinUpdate_ValidateUpdateSelection_DistinguishesNullFromEmptyAndInvalidGuids()
    {
        var all = WinUpdate.ValidateUpdateSelection(null);
        Assert.False(all.HasSelection);
        Assert.Empty(all.ValidIds);
        Assert.Null(all.Error);

        var empty = WinUpdate.ValidateUpdateSelection(Array.Empty<string>());
        Assert.True(empty.HasSelection);
        Assert.Empty(empty.ValidIds);
        Assert.False(string.IsNullOrWhiteSpace(empty.Error));

        var invalid = WinUpdate.ValidateUpdateSelection(new[] { "", "not-a-guid", "------------------------------------" });
        Assert.True(invalid.HasSelection);
        Assert.Empty(invalid.ValidIds);
        Assert.False(string.IsNullOrWhiteSpace(invalid.Error));

        string guid = "12345678-1234-1234-1234-123456789012";
        var mixed = WinUpdate.ValidateUpdateSelection(new[] { " " + guid + " ", guid.ToUpperInvariant(), "bad" });
        Assert.True(mixed.HasSelection);
        Assert.Null(mixed.Error);
        Assert.Single(mixed.ValidIds);
        Assert.Equal(guid, mixed.ValidIds[0], ignoreCase: true);
    }

    [Fact]
    public void WinUpdate_InstallAll_RejectsEmptyOrInvalidSelectionWithoutRunning()
    {
        var emptyResult = WinUpdate.InstallAll(null, Array.Empty<string>());
        Assert.Equal(0, emptyResult.Installed);
        Assert.False(emptyResult.Reboot);
        Assert.False(string.IsNullOrWhiteSpace(emptyResult.Error));

        var invalidResult = WinUpdate.InstallAll(null, new[] { "invalid-id" });
        Assert.Equal(0, invalidResult.Installed);
        Assert.False(invalidResult.Reboot);
        Assert.False(string.IsNullOrWhiteSpace(invalidResult.Error));
    }

    [Fact]
    public void WinUpdate_ParseInstallOutput_DistinguishesNothingPendingFromFailuresAndNotes()
    {
        // Nothing pending when installing all (only == null) -> not an error.
        var nothingPending = WinUpdate.ParseInstallOutput("STAGE:search\nTOTAL:0\nRES:0:0\n", hasSelection: false);
        Assert.Equal((0, false, (string?)null), nothingPending);

        // Selected items missing from pending -> error.
        var selectedMissing = WinUpdate.ParseInstallOutput("STAGE:search\nTOTAL:0\nRES:0:0\n", hasSelection: true);
        Assert.Equal(0, selectedMissing.Installed);
        Assert.NotNull(selectedMissing.Error);

        // All items failed with NOTE -> error even though RES was printed.
        var allFailed = WinUpdate.ParseInstallOutput(
            "TOTAL:2\nITEM:1|Update A\nNOTE:1|скачивание\nITEM:2|Update B\nNOTE:2|не установилось|4:4\nRES:0:0\n",
            hasSelection: true);
        Assert.Equal(0, allFailed.Installed);
        Assert.NotNull(allFailed.Error);

        // Partial install with NOTE and reboot -> returns installed count + reboot + error.
        var partial = WinUpdate.ParseInstallOutput(
            "TOTAL:2\nITEM:1|Update A\nITEM:2|Update B\nNOTE:2|не установилось|3:4\nRES:1:1\n",
            hasSelection: false);
        Assert.Equal(1, partial.Installed);
        Assert.True(partial.Reboot);
        Assert.NotNull(partial.Error);

        // Full success.
        var ok = WinUpdate.ParseInstallOutput("TOTAL:2\nITEM:1|Update A\nITEM:2|Update B\nRES:2:1\n", hasSelection: true);
        Assert.Equal((2, true, (string?)null), ok);

        // Script error.
        var err = WinUpdate.ParseInstallOutput("ERR:Access denied", hasSelection: false);
        Assert.Equal(0, err.Installed);
        Assert.NotNull(err.Error);
    }

    [Fact]
    public void Drivers_Install_And_ParseInstallOutput_CheckResultCodesAndZeroInstalled()
    {
        // Empty collection -> nothing to install.
        var empty = Drivers.Install(Array.Empty<string>());
        Assert.Equal((0, false, (string?)null), empty);

        // Non-empty collection with only invalid GUIDs -> error.
        var invalid = Drivers.Install(new[] { "not-a-guid" });
        Assert.Equal(0, invalid.Installed);
        Assert.NotNull(invalid.Error);

        // 0 of 2 installed -> error.
        var allFailed = Drivers.ParseInstallOutput("RES:0:0:2:4:4,4", psCode: 0, requestedCount: 2);
        Assert.Equal(0, allFailed.Installed);
        Assert.NotNull(allFailed.Error);

        // 1 of 2 installed -> partial error with reboot preserved.
        var partial = Drivers.ParseInstallOutput("RES:1:1:2:3:4", psCode: 0, requestedCount: 2);
        Assert.Equal(1, partial.Installed);
        Assert.True(partial.Reboot);
        Assert.NotNull(partial.Error);

        // Non-2 overall ResultCode even if item count matches -> error.
        var badOverall = Drivers.ParseInstallOutput("RES:1:0:1:3:", psCode: 0, requestedCount: 1);
        Assert.NotNull(badOverall.Error);

        // Selected drivers not found among pending -> error.
        var missing = Drivers.ParseInstallOutput("RES:0:0:0:0:", psCode: 0, requestedCount: 2);
        Assert.Equal(0, missing.Installed);
        Assert.NotNull(missing.Error);

        // Clean success.
        var success = Drivers.ParseInstallOutput("RES:2:1:2:2:", psCode: 0, requestedCount: 2);
        Assert.Equal((2, true, (string?)null), success);
    }

    [Fact]
    public void Drivers_Install_ValidatesInputsBeforeSystemOperationLock()
    {
        using var lease = SystemOperation.TryEnter();
        Assert.NotNull(lease);

        var empty = Drivers.Install(Array.Empty<string>());
        Assert.Equal((0, false, (string?)null), empty);

        var invalid = Drivers.Install(new[] { "not-a-guid" });
        Assert.Equal((0, false, "Не выбрано ни одного драйвера для установки."), invalid);

        var busy = Drivers.Install(new[] { "12345678-1234-1234-1234-123456789012" });
        Assert.Equal((0, false, "Очистка или другая установка ещё выполняется. Повторите позже."), busy);
    }

    [Fact]
    public void Batch_SummarizeQueueCard_DoesNotReportSuccessOr100PercentWhenStopped()
    {
        var stopped = MainWindow.SummarizeQueueCard(
            "Установка", running: false, done: 1, fails: 0, wait: 2, currentIndex: -1,
            nowLine: "", failedNames: Array.Empty<string>(), waitNames: new[] { "AppB", "AppC" });

        Assert.False(stopped.IsFullSuccess);
        Assert.InRange(stopped.ProgressPercent, 33.0, 34.0);
        Assert.Contains("остановлено", stopped.Title);
        Assert.DoesNotContain("Всё установлено", stopped.Title);
        Assert.Contains("AppB", stopped.Summary);
        Assert.Contains("AppC", stopped.Summary);

        var failed = MainWindow.SummarizeQueueCard(
            "Установка", running: false, done: 1, fails: 1, wait: 0, currentIndex: -1,
            nowLine: "", failedNames: new[] { "AppB" }, waitNames: Array.Empty<string>());

        Assert.False(failed.IsFullSuccess);
        Assert.Equal(100.0, failed.ProgressPercent);
        Assert.Contains("ошибки", failed.Title);
        Assert.Contains("AppB", failed.Summary);

        var allDone = MainWindow.SummarizeQueueCard(
            "Установка", running: false, done: 3, fails: 0, wait: 0, currentIndex: -1,
            nowLine: "", failedNames: Array.Empty<string>(), waitNames: Array.Empty<string>());

        Assert.True(allDone.IsFullSuccess);
        Assert.Equal(100.0, allDone.ProgressPercent);
        Assert.Equal("Всё установлено", allDone.Title);
    }

    [Fact]
    public void Batch_FormatBatchStatus_ReportsStoppedAndFailedAccurately()
    {
        Assert.Equal(
            "Отмеченные компоненты установлены",
            MainWindow.FormatBatchStatus("Отмеченные компоненты установлены", 3, Array.Empty<string>(), Array.Empty<string>()));

        var stoppedStatus = MainWindow.FormatBatchStatus(
            "Отмеченные программы установлены", 3, Array.Empty<string>(), new[] { "App2", "App3" });
        Assert.DoesNotContain("установлены", stoppedStatus);
        Assert.Contains("1 из 3", stoppedStatus);
        Assert.Contains("App2", stoppedStatus);

        var failedAndStopped = MainWindow.FormatBatchStatus(
            "Отмеченные компоненты установлены", 3, new[] { "Comp1" }, new[] { "Comp3" });
        Assert.Contains("Comp1", failedAndStopped);
        Assert.Contains("Comp3", failedAndStopped);
    }

    [Fact]
    public void Clean_ResetCleanedTargets_ClearsSizeAndMeasurementTimestampsForCleanedOnly()
    {
        var cleaned = new CleanTarget { Id = "wu", Name = "Windows Update", Size = 500_000_000 };
        var untouched = new CleanTarget { Id = "tmp_user", Name = "Temp", Size = 12_345 };
        var measuredAt = new ConcurrentDictionary<string, DateTime>();
        measuredAt["wu"] = DateTime.Now;
        measuredAt["tmp_user"] = DateTime.Now;

        int reset = MainWindow.ResetCleanedTargets(new[] { cleaned }, measuredAt);

        Assert.Equal(1, reset);
        Assert.Equal(-2, cleaned.Size);
        Assert.False(measuredAt.ContainsKey("wu"));
        Assert.Equal(12_345, untouched.Size);
        Assert.True(measuredAt.ContainsKey("tmp_user"));
    }

    private sealed class TrackedProcess : Process
    {
        public int DisposeCalls { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeCalls++;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void Batch_DisposeProcesses_DisposesEveryProcessIncludingDuplicatesAndIgnoresNulls()
    {
        using var p1 = new TrackedProcess();
        using var p2 = new TrackedProcess();

        MainWindow.DisposeProcesses(new Process?[] { p1, null, p2, p1 });

        Assert.Equal(1, p1.DisposeCalls);
        Assert.Equal(1, p2.DisposeCalls);
    }
}
