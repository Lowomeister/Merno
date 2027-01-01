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
    private readonly TaskQueue _requestQueue = new();
    private bool _drainingQueue;
    private bool _queueUiWired;
    private string _renderedPendingQueueSig = "";

    private void InitRequestQueue()
    {
        if (_queueUiWired) return;
        _queueUiWired = true;
        if (BtnClearQueue != null)
            BtnClearQueue.Click += (_, _) => ClearRequestQueue();
    }

    private bool HasPendingOrActiveTasks => HasActiveTasks || _requestQueue.Count > 0;
    private bool ShouldEnqueue => _busy || _drainingQueue || _requestQueue.Count > 0;

    /// <summary>
    /// Runs <paramref name="work"/> immediately if Merno is idle; otherwise adds it to the FIFO queue.
    /// Returns true if started immediately, false if queued or skipped as a duplicate.
    /// </summary>
    private bool EnqueueOrRun(string title, Func<Task> work, string? key = null, Action? onCancel = null, bool showBalloon = false)
    {
        if (!ShouldEnqueue)
        {
            Fire(work, title);
            return true;
        }

        var result = _requestQueue.Enqueue(title, work, key, onCancel);
        if (result.Duplicate)
        {
            string msg = $"«{title}» уже в очереди";
            if (showBalloon) Balloon(msg, title);
            else SetStatus(msg, detectError: false);
            return false;
        }

        RenderRequestQueueUi();
        string queuedMsg = $"В очереди (#{result.Position}): {title}";
        if (showBalloon) Balloon(queuedMsg, title);
        else SetStatus(queuedMsg, detectError: false);
        return false;
    }

    /// <summary>Convenience overload for synchronous actions that run via <see cref="Busy"/>.</summary>
    private bool EnqueueOrRunSync(string title, Action work, string? key = null, Action? onCancel = null, bool showBalloon = false) =>
        EnqueueOrRun(title, () => { work(); return Task.CompletedTask; }, key, onCancel, showBalloon);

    /// <summary>
    /// Submits an already-snapshotted request with a normalized operation+targets deduplication key,
    /// routing both immediate and queued execution through one unified handler.
    /// </summary>
    private bool EnqueueOrRunSnapshot<TRequest>(
        string title,
        string operation,
        TRequest snapshot,
        IEnumerable<string>? targetIds,
        Func<TRequest, Task> unifiedHandler,
        Action? onCancel = null,
        bool showBalloon = false)
    {
        string key = TaskQueue.BuildKey(operation, targetIds);
        return EnqueueOrRun(title, () => unifiedHandler(snapshot), key, onCancel, showBalloon);
    }

    /// <summary>
    /// Schedules draining the next queued item on the UI thread at Background priority so the
    /// previous task can finish its post-Busy cleanup (QueueFinish, summaries, UI refresh) first.
    /// </summary>
    private void ScheduleQueueDrain()
    {
        if (_requestQueue.Count == 0 || _drainingQueue) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_busy && !_drainingQueue && _requestQueue.Count > 0)
                Fire(DrainNextQueuedTaskAsync, "Очередь задач");
        }), DispatcherPriority.Background);
    }

    private async Task DrainNextQueuedTaskAsync()
    {
        if (_busy || _drainingQueue) return;
        if (!_requestQueue.TryDequeue(out var title, out _, out var work, out _) || work == null)
        {
            RenderRequestQueueUi();
            return;
        }

        _drainingQueue = true;
        RenderRequestQueueUi();
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Log.Warn($"Очередь задач: {ex.GetType().Name} (0x{ex.HResult:X8})");
            SetError("Не удалось выполнить задачу из очереди.");
        }
        finally
        {
            _drainingQueue = false;
            RenderRequestQueueUi();
            if (!_busy && _requestQueue.Count > 0)
                ScheduleQueueDrain();
        }
    }

    private void RemoveQueuedTask(long id)
    {
        if (_requestQueue.Remove(id, out var title))
        {
            SetStatus($"Убрано из очереди: {title}", detectError: false);
            RenderRequestQueueUi();
        }
    }

    private void ClearRequestQueue()
    {
        int removed = _requestQueue.Clear();
        if (removed > 0)
        {
            SetStatus($"Очередь очищена ({removed})", detectError: false);
            RenderRequestQueueUi();
        }
    }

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
