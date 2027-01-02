// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

/// <summary>
/// General FIFO request queue for actions triggered while Merno is already executing another task.
/// Keeps the UI responsive and runs queued requests sequentially instead of rejecting them with "busy".
/// </summary>
public partial class MainWindow
{
    private TaskQueue? _requestQueueField;
    private TaskQueue _requestQueue => _requestQueueField ??= new TaskQueue();
    private bool _drainingQueue;
    private bool _runningRequest;
    private bool _queueUiWired;
    private string _renderedPendingQueueSig = "";

    // Minimal internal test hooks to exercise the real MainWindow queue path without launching WPF UI or system commands.
    private bool _queueTestManualDrain;
    private int _queueTestDrainScheduleCount;
    private Action<string, bool>? _queueTestStatusSink;
    private Action<string>? _queueTestErrorSink;
    private Action<Func<Task>, string>? _queueTestFireOverride;

    private void InitRequestQueue()
    {
        if (_queueUiWired) return;
        _queueUiWired = true;
        if (BtnClearQueue != null)
            BtnClearQueue.Click += (_, _) => ClearRequestQueue();
    }

    private bool HasPendingOrActiveTasks => HasActiveTasks || _runningRequest || _drainingQueue || _requestQueue.Count > 0 || _appInstallQueue.IsSessionRunning || _appInstallQueue.PendingCount > 0;

    /// <summary>
    /// True while Merno is busy, executing a queued-pattern request, draining the FIFO queue,
    /// or already has pending tasks waiting in the queue.
    /// External entry points check this via SubmitOrExecute*/EnqueueOrRun*; execution methods
    /// invoked by the queue MUST NEVER check ShouldEnqueue or re-enqueue themselves.
    /// </summary>
    private bool ShouldEnqueue => _busy || _runningRequest || _drainingQueue || _requestQueue.Count > 0;

    /// <summary>
    /// Runs <paramref name="executor"/> immediately if Merno is idle; otherwise adds it to the FIFO queue.
    /// <paramref name="executor"/> must execute the already-captured request directly and must never re-enqueue itself.
    /// Returns true if started immediately, false if queued or skipped as a duplicate.
    /// </summary>
    private bool EnqueueOrRun(string title, Func<Task> executor, string? key = null, Action? onCancel = null, bool showBalloon = false)
    {
        if (!ShouldEnqueue)
        {
            _runningRequest = true;
            try
            {
                LaunchImmediateQueuedWork(title, () => RunImmediateQueuedWorkClaimedAsync(executor));
            }
            catch
            {
                _runningRequest = false;
                throw;
            }
            return true;
        }

        EnqueuePendingRequest(title, executor, key, onCancel, showBalloon);
        return false;
    }

    /// <summary>Convenience overload for synchronous actions that run via <see cref="Busy"/>.</summary>
    private bool EnqueueOrRunSync(string title, Action work, string? key = null, Action? onCancel = null, bool showBalloon = false) =>
        EnqueueOrRun(title, () => { work(); return Task.CompletedTask; }, key, onCancel, showBalloon);

    /// <summary>
    /// Submits an already-snapshotted fire-and-forget request with a normalized operation+targets deduplication key,
    /// routing both immediate and queued execution through one execution-only handler.
    /// </summary>
    private bool EnqueueOrRunSnapshot<TRequest>(
        string title,
        string operation,
        TRequest snapshot,
        IEnumerable<string>? targetIds,
        Func<TRequest, Task> executor,
        Action? onCancel = null,
        bool showBalloon = false)
    {
        string key = TaskQueue.BuildKey(operation, targetIds);
        return EnqueueOrRun(title, () => executor(snapshot), key, onCancel, showBalloon);
    }

    /// <summary>
    /// Awaitable intake/execution boundary for async handlers.
    /// Runs <paramref name="executor"/> immediately when idle (holding external-request protection until completion),
    /// or enqueues <paramref name="executor"/> in FIFO order when busy/draining/pending.
    /// <paramref name="executor"/> MUST NEVER check <see cref="ShouldEnqueue"/> or re-enqueue itself.
    /// Returns true if executed immediately, false if queued or skipped as a duplicate.
    /// </summary>
    private Task<bool> SubmitOrExecuteAsync(
        string title,
        Func<Task> executor,
        string? key = null,
        Action? onCancel = null,
        bool showBalloon = false)
    {
        if (!ShouldEnqueue)
            return RunImmediateQueuedWorkAsync(executor);

        EnqueuePendingRequest(title, executor, key, onCancel, showBalloon);
        return Task.FromResult(false);
    }

    /// <summary>
    /// Awaitable intake/execution boundary for snapshotted async handlers with operation+targets deduplication.
    /// Captures the immutable snapshot before calling this method; <paramref name="executor"/> must run execution only.
    /// </summary>
    private Task<bool> SubmitOrExecuteSnapshotAsync<TRequest>(
        string title,
        string operation,
        TRequest snapshot,
        IEnumerable<string>? targetIds,
        Func<TRequest, Task> executor,
        Action? onCancel = null,
        bool showBalloon = false)
    {
        string key = TaskQueue.BuildKey(operation, targetIds);
        return SubmitOrExecuteAsync(title, () => executor(snapshot), key, onCancel, showBalloon);
    }

    /// <summary>
    /// Awaitable intake/execution boundary for snapshotted async handlers that return a value when executed immediately.
    /// When queued or deduplicated, returns <paramref name="queuedResult"/>.
    /// </summary>
    private async Task<TResult> SubmitOrExecuteSnapshotAsync<TRequest, TResult>(
        string title,
        string operation,
        TRequest snapshot,
        IEnumerable<string>? targetIds,
        Func<TRequest, Task<TResult>> executor,
        TResult queuedResult,
        Action? onCancel = null,
        bool showBalloon = false)
    {
        if (!ShouldEnqueue)
            return await RunImmediateQueuedWorkAsync(() => executor(snapshot));

        string key = TaskQueue.BuildKey(operation, targetIds);
        EnqueuePendingRequest(title, () => (Task)executor(snapshot), key, onCancel, showBalloon);
        return queuedResult;
    }

    /// <summary>
    /// Enqueues a snapshotted execution-only handler when the caller already verified <see cref="ShouldEnqueue"/>
    /// (for non-exclusive immediate operations such as debounced catalog search).
    /// </summary>
    private TaskQueueEnqueueResult EnqueueSnapshot<TRequest>(
        string title,
        string operation,
        TRequest snapshot,
        IEnumerable<string>? targetIds,
        Func<TRequest, Task> executor,
        Action? onCancel = null,
        bool showBalloon = false)
    {
        string key = TaskQueue.BuildKey(operation, targetIds);
        return EnqueuePendingRequest(title, () => executor(snapshot), key, onCancel, showBalloon);
    }

    private TaskQueueEnqueueResult EnqueuePendingRequest(
        string title,
        Func<Task> executor,
        string? key = null,
        Action? onCancel = null,
        bool showBalloon = false)
    {
        var result = _requestQueue.Enqueue(title, executor, key, onCancel);
        if (result.Duplicate)
        {
            ReportQueueStatus($"«{title}» уже в очереди", title, showBalloon);
            return result;
        }

        RenderRequestQueueUi();
        ReportQueueStatus($"В очереди (#{result.Position}): {title}", title, showBalloon);
        if (!_busy && !_runningRequest && !_drainingQueue)
            ScheduleQueueDrain();
        return result;
    }

    private void LaunchImmediateQueuedWork(string title, Func<Task> work)
    {
        if (_queueTestFireOverride != null)
        {
            _queueTestFireOverride(work, title);
            return;
        }
        Fire(work, title);
    }

    private Task<bool> RunImmediateQueuedWorkAsync(Func<Task> executor)
    {
        _runningRequest = true;
        return RunImmediateQueuedWorkClaimedWithResultAsync(executor);
    }

    private async Task<bool> RunImmediateQueuedWorkClaimedWithResultAsync(Func<Task> executor)
    {
        try
        {
            await executor();
            return true;
        }
        finally
        {
            _runningRequest = false;
            RenderRequestQueueUi();
            if (!_busy && !_drainingQueue && _requestQueue.Count > 0)
                ScheduleQueueDrain();
        }
    }

    private async Task RunImmediateQueuedWorkClaimedAsync(Func<Task> executor)
    {
        try
        {
            await executor();
        }
        finally
        {
            _runningRequest = false;
            RenderRequestQueueUi();
            if (!_busy && !_drainingQueue && _requestQueue.Count > 0)
                ScheduleQueueDrain();
        }
    }

    private Task<TResult> RunImmediateQueuedWorkAsync<TResult>(Func<Task<TResult>> executor)
    {
        _runningRequest = true;
        return RunImmediateQueuedWorkClaimedAsync(executor);
    }

    private async Task<TResult> RunImmediateQueuedWorkClaimedAsync<TResult>(Func<Task<TResult>> executor)
    {
        try
        {
            return await executor();
        }
        finally
        {
            _runningRequest = false;
            RenderRequestQueueUi();
            if (!_busy && !_drainingQueue && _requestQueue.Count > 0)
                ScheduleQueueDrain();
        }
    }

    private void ReportQueueStatus(string message, string title, bool showBalloon)
    {
        if (_queueTestStatusSink != null)
        {
            _queueTestStatusSink(message, showBalloon);
            return;
        }
        if (showBalloon) Balloon(message, title);
        else SetStatus(message, detectError: false);
    }

    private void ReportQueueError(string message)
    {
        if (_queueTestErrorSink != null)
        {
            _queueTestErrorSink(message);
            return;
        }
        SetError(message);
    }

    /// <summary>
    /// Schedules draining the next queued item on the UI thread at Background priority so the
    /// previous task can finish its post-Busy cleanup (QueueFinish, summaries, UI refresh) first.
    /// </summary>
    private void ScheduleQueueDrain()
    {
        if (_requestQueue.Count == 0 || _drainingQueue || _runningRequest) return;
        if (_queueTestManualDrain)
        {
            _queueTestDrainScheduleCount++;
            return;
        }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_busy && !_drainingQueue && !_runningRequest && _requestQueue.Count > 0)
                Fire(DrainNextQueuedTaskAsync, "Очередь задач");
        }), DispatcherPriority.Background);
    }

    private Task DrainNextQueuedTaskAsync() => DrainNextQueuedTaskCoreAsync();

    private async Task<bool> DrainNextQueuedTaskCoreAsync()
    {
        if (_busy || _drainingQueue || _runningRequest) return false;
        if (!_requestQueue.TryDequeue(out _, out _, out var work, out _) || work == null)
        {
            RenderRequestQueueUi();
            return false;
        }

        _drainingQueue = true;
        RenderRequestQueueUi();
        try
        {
            await work();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Очередь задач: {ex.GetType().Name} (0x{ex.HResult:X8})");
            ReportQueueError("Не удалось выполнить задачу из очереди.");
            return true;
        }
        finally
        {
            _drainingQueue = false;
            RenderRequestQueueUi();
            if (!_busy && !_runningRequest && _requestQueue.Count > 0)
                ScheduleQueueDrain();
        }
    }

    private void RemoveQueuedTask(long id)
    {
        if (_requestQueue.Remove(id, out var title))
        {
            ReportQueueStatus($"Убрано из очереди: {title}", title, showBalloon: false);
            RenderRequestQueueUi();
        }
    }

    private void ClearRequestQueue()
    {
        int removed = _requestQueue.Clear();
        if (removed > 0)
        {
            ReportQueueStatus($"Очередь очищена ({removed})", "Очередь задач", showBalloon: false);
            RenderRequestQueueUi();
        }
    }

    internal static MainWindow CreateQueueTestWindow(
        Action<string, bool>? statusSink = null,
        Action<string>? errorSink = null,
        Action<Func<Task>, string>? fireOverride = null)
    {
        var window = (MainWindow)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        GC.SuppressFinalize(window);
        window._requestQueueField = new TaskQueue();
        window._queueTestManualDrain = true;
        window._queueTestStatusSink = statusSink ?? (static (_, _) => { });
        window._queueTestErrorSink = errorSink ?? (static _ => { });
        window._queueTestFireOverride = fireOverride;
        return window;
    }

    internal bool QueueBusyForTest { get => _busy; set => _busy = value; }
    internal bool QueueDrainingForTest => _drainingQueue;
    internal bool QueueRunningRequestForTest => _runningRequest;
    internal bool QueueShouldEnqueueForTest => ShouldEnqueue;
    internal int QueuePendingCountForTest => _requestQueue.Count;
    internal int QueueDrainScheduleCountForTest => _queueTestDrainScheduleCount;
    internal IReadOnlyList<TaskQueueSnapshotItem> QueueSnapshotForTest() => _requestQueue.Snapshot();
    internal void QueueRemoveForTest(long id) => RemoveQueuedTask(id);
    internal void QueueClearForTest() => ClearRequestQueue();
    internal Task<bool> DrainNextQueuedTaskForTestAsync() => DrainNextQueuedTaskCoreAsync();

    internal async Task<int> DrainQueuedTasksWithCapForTestAsync(int maxPasses)
    {
        int passes = 0;
        while (passes < maxPasses && await DrainNextQueuedTaskCoreAsync())
            passes++;
        return passes;
    }

    internal Task<bool> SubmitOrExecuteForTestAsync(
        string title,
        Func<Task> executor,
        string? key = null,
        Action? onCancel = null,
        bool showBalloon = false) =>
        SubmitOrExecuteAsync(title, executor, key, onCancel, showBalloon);

    internal Task<bool> SubmitOrExecuteSnapshotForTestAsync<TRequest>(
        string title,
        string operation,
        TRequest snapshot,
        IEnumerable<string>? targetIds,
        Func<TRequest, Task> executor,
        Action? onCancel = null,
        bool showBalloon = false) =>
        SubmitOrExecuteSnapshotAsync(title, operation, snapshot, targetIds, executor, onCancel, showBalloon);

    internal Task<TResult> SubmitOrExecuteSnapshotForTestAsync<TRequest, TResult>(
        string title,
        string operation,
        TRequest snapshot,
        IEnumerable<string>? targetIds,
        Func<TRequest, Task<TResult>> executor,
        TResult queuedResult,
        Action? onCancel = null,
        bool showBalloon = false) =>
        SubmitOrExecuteSnapshotAsync(title, operation, snapshot, targetIds, executor, queuedResult, onCancel, showBalloon);

    private void RenderRequestQueueUi()
    {
        if (QueueBadge == null || PendingQueuePanel == null) return;
        int count = _requestQueue.Count;
        if (count > 0)
        {
            QueueBadge.Visibility = Visibility.Visible;
            QueueBadgeText.Text = $"+{count} в очереди";
        }
        else
        {
            QueueBadge.Visibility = Visibility.Collapsed;
            PendingQueuePanel.Visibility = Visibility.Collapsed;
            if (PendingQueueList.Children.Count > 0) PendingQueueList.Children.Clear();
            _renderedPendingQueueSig = "";
        }

        RenderStatusProgress();
        if (InstPop != null && InstPop.IsOpen) RenderPendingQueuePopup();
    }

    private void RenderPendingQueuePopup()
    {
        if (PendingQueuePanel == null || PendingQueueList == null || PendingQueueTitle == null) return;
        string sig = _requestQueue.SnapshotSignature();
        if (sig.Length == 0)
        {
            PendingQueuePanel.Visibility = Visibility.Collapsed;
            if (PendingQueueList.Children.Count > 0) PendingQueueList.Children.Clear();
            _renderedPendingQueueSig = "";
            return;
        }

        if (string.Equals(sig, _renderedPendingQueueSig, StringComparison.Ordinal)
            && PendingQueuePanel.Visibility == Visibility.Visible
            && PendingQueueList.Children.Count > 0)
        {
            return;
        }

        var items = _requestQueue.Snapshot();
        _renderedPendingQueueSig = sig;
        PendingQueuePanel.Visibility = Visibility.Visible;
        PendingQueueTitle.Text = $"В очереди ({items.Count})";
        PendingQueueList.Children.Clear();

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };

            var removeBtn = new Button
            {
                Content = "Отменить",
                Style = (Style)FindResource("ActionNeutral"),
                Padding = new Thickness(8, 2, 8, 2),
                FontSize = 11,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            long capturedId = item.Id;
            removeBtn.Click += (_, _) => RemoveQueuedTask(capturedId);
            DockPanel.SetDock(removeBtn, Dock.Right);
            row.Children.Add(removeBtn);

            var tb = new TextBlock
            {
                Text = $"{i + 1}. {item.Title}",
                FontSize = 12,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = item.Title
            };
            row.Children.Add(tb);
            PendingQueueList.Children.Add(row);
        }
    }
}
