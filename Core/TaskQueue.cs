// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Text;

namespace Merno.Core;

public sealed record TaskQueueSnapshotItem(long Id, string Key, string Title, DateTime EnqueuedUtc);

public sealed record TaskQueueEnqueueResult(bool Added, bool Duplicate, int Position, long Id);

public enum QueuedActionOutcome
{
    Executed,
    BlockedByWindows,
    NotApplicable,
    Declined,
    ProcessesNotClosed
}

public enum QueuedSubmitStatus
{
    StartedImmediately,
    Queued,
    Duplicate
}

public sealed record QueuedSubmitResult(
    QueuedSubmitStatus Status,
    string Key,
    int Position,
    long QueueId,
    QueuedActionOutcome? ImmediateOutcome);

/// <summary>
/// Thread-safe FIFO queue for user requests submitted while Merno is already running a task.
/// Deduplicates waiting entries by key (case-insensitive) and supports cancelling individual or all pending items.
/// </summary>
public sealed class TaskQueue
{
    /// <summary>
    /// Builds a normalized, collision-free deduplication key distinguishing both operation type
    /// and the set of target IDs (trimmed, case-insensitive, deduplicated, and sorted).
    /// </summary>
    public static string BuildKey(string operation, IEnumerable<string>? targets = null)
    {
        string op = string.IsNullOrWhiteSpace(operation) ? "task" : operation.Trim().ToLowerInvariant();
        if (targets == null) return op;

        var normalized = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var raw in targets)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            normalized.Add(raw.Trim().ToLowerInvariant());
        }

        if (normalized.Count == 0) return op;

        var sb = new StringBuilder(op.Length + 2 + normalized.Count * 20);
        sb.Append(op);
        sb.Append("::");
        bool first = true;
        foreach (var target in normalized)
        {
            if (!first) sb.Append('|');
            first = false;
            AppendEscapedTarget(sb, target);
        }
        return sb.ToString();
    }

    /// <summary>Convenience helper for a single target ID.</summary>
    public static string BuildTargetKey(string operation, string? target) =>
        string.IsNullOrWhiteSpace(target) ? BuildKey(operation) : BuildKey(operation, new[] { target });

    private static void AppendEscapedTarget(StringBuilder sb, string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\' || c == '|') sb.Append('\\');
            sb.Append(c);
        }
    }

    /// <summary>
    /// Unified pre-execution gate used by both immediate and queued execution paths:
    /// 1) checks external/Windows busy state,
    /// 2) re-checks applicability at execution time,
    /// 3) prompts the user for confirmation,
    /// 4) optionally checks/closes running processes,
    /// 5) invokes the executor exactly once if all checks pass.
    /// </summary>
    public static async Task<QueuedActionOutcome> ExecuteGuardedAsync<TRequest>(
        TRequest snapshot,
        Func<TRequest, Task<bool>> isApplicableAsync,
        Func<TRequest, Task<bool>> confirmAsync,
        Func<TRequest, Task> executeAsync,
        Func<Task<bool>>? isBlockedByWindowsAsync = null,
        Func<TRequest, Task<bool>>? ensureProcessesClosedAsync = null,
        Func<TRequest, Task>? onNotApplicableAsync = null)
    {
        ArgumentNullException.ThrowIfNull(isApplicableAsync);
        ArgumentNullException.ThrowIfNull(confirmAsync);
        ArgumentNullException.ThrowIfNull(executeAsync);

        if (isBlockedByWindowsAsync != null && await isBlockedByWindowsAsync())
            return QueuedActionOutcome.BlockedByWindows;

        if (!await isApplicableAsync(snapshot))
        {
            if (onNotApplicableAsync != null)
                await onNotApplicableAsync(snapshot);
            return QueuedActionOutcome.NotApplicable;
        }

        if (!await confirmAsync(snapshot))
            return QueuedActionOutcome.Declined;

        if (ensureProcessesClosedAsync != null && !await ensureProcessesClosedAsync(snapshot))
            return QueuedActionOutcome.ProcessesNotClosed;

        await executeAsync(snapshot);
        return QueuedActionOutcome.Executed;
    }

    private sealed class Entry
    {
        public long Id;
        public string Key = "";
        public string Title = "";
        public Func<Task> Work = static () => Task.CompletedTask;
        public Action? OnCancel;
        public DateTime EnqueuedUtc;
    }

    private readonly object _lock = new();
    private readonly List<Entry> _items = new();
    private long _nextId = 1;

    public int Count
    {
        get
        {
            lock (_lock) return _items.Count;
        }
    }

    // Проверяем условия при фактическом запуске, в том числе после ожидания в очереди.
    internal static Func<Task> WithConfirmation(Func<bool> confirm, Func<Task> work) =>
        () => confirm() ? work() : Task.CompletedTask;

    public bool ContainsKey(string key)
    {
        string normalized = NormalizeKey(key, key);
        lock (_lock)
            return _items.Any(x => string.Equals(x.Key, normalized, StringComparison.OrdinalIgnoreCase));
    }

    public TaskQueueEnqueueResult Enqueue(string title, Func<Task> work, string? key = null, Action? onCancel = null, DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        string cleanTitle = string.IsNullOrWhiteSpace(title) ? "Задача" : title.Trim();
        string normalizedKey = NormalizeKey(key, cleanTitle);

        lock (_lock)
        {
            int existingIndex = _items.FindIndex(x => string.Equals(x.Key, normalizedKey, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
                return new TaskQueueEnqueueResult(Added: false, Duplicate: true, Position: existingIndex + 1, Id: _items[existingIndex].Id);

            var entry = new Entry
            {
                Id = _nextId++,
                Key = normalizedKey,
                Title = cleanTitle,
                Work = work,
                OnCancel = onCancel,
                EnqueuedUtc = nowUtc ?? DateTime.UtcNow
            };
            _items.Add(entry);
            return new TaskQueueEnqueueResult(Added: true, Duplicate: false, Position: _items.Count, Id: entry.Id);
        }
    }

    public bool TryDequeue(out string title, out string key, out Func<Task>? work, out long id)
    {
        lock (_lock)
        {
            if (_items.Count == 0)
            {
                title = "";
                key = "";
                work = null;
                id = 0;
                return false;
            }

            var entry = _items[0];
            _items.RemoveAt(0);
            title = entry.Title;
            key = entry.Key;
            work = entry.Work;
            id = entry.Id;
            return true;
        }
    }

    public bool Remove(long id, out string title)
    {
        Action? onCancel = null;
        title = "";
        bool removed = false;

        lock (_lock)
        {
            int idx = _items.FindIndex(x => x.Id == id);
            if (idx >= 0)
            {
                var entry = _items[idx];
                _items.RemoveAt(idx);
                title = entry.Title;
                onCancel = entry.OnCancel;
                removed = true;
            }
        }

        if (removed) onCancel?.Invoke();
        return removed;
    }

    public int Clear()
    {
        List<Action> callbacks = new();
        int count;

        lock (_lock)
        {
            count = _items.Count;
            foreach (var entry in _items)
            {
                if (entry.OnCancel != null) callbacks.Add(entry.OnCancel);
            }
            _items.Clear();
        }

        foreach (var cb in callbacks) cb();
        return count;
    }

    public List<TaskQueueSnapshotItem> Snapshot()
    {
        lock (_lock)
        {
            return _items
                .Select(x => new TaskQueueSnapshotItem(x.Id, x.Key, x.Title, x.EnqueuedUtc))
                .ToList();
        }
    }

    /// <summary>Stable signature of current queue membership (id + title in order) to avoid rebuilding UI rows on timer ticks.</summary>
    public string SnapshotSignature()
    {
        lock (_lock)
        {
            if (_items.Count == 0) return "";
            var sb = new System.Text.StringBuilder(_items.Count * 24);
            for (int i = 0; i < _items.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(_items[i].Id);
                sb.Append('\t');
                sb.Append(_items[i].Title);
            }
            return sb.ToString();
        }
    }

    private static string NormalizeKey(string? key, string fallbackTitle)
    {
        string raw = string.IsNullOrWhiteSpace(key) ? fallbackTitle : key;
        return raw.Trim();
    }
}

/// <summary>
/// Coordinates immediate vs FIFO-queued execution with snapshot capture at submit time
/// and operation+target deduplication keys. Both immediate and queued paths run through one unified handler.
/// </summary>
internal sealed class QueuedActionCoordinator
{
    private readonly TaskQueue _queue;
    private readonly Func<bool> _isBusy;
    private bool _draining;

    public QueuedActionCoordinator(TaskQueue? queue = null, Func<bool>? isBusy = null)
    {
        _queue = queue ?? new TaskQueue();
        _isBusy = isBusy ?? (static () => false);
    }

    public TaskQueue Queue => _queue;
    public bool IsDraining => _draining;

    /// <summary>
    /// Captures an immutable request snapshot at submit time, computes a dedupe key from operation + targets,
    /// and either runs the unified handler immediately (if idle) or enqueues the snapshotted request.
    /// </summary>
    public async Task<QueuedSubmitResult> SubmitAsync<TRequest>(
        string title,
        string operation,
        Func<TRequest> captureSnapshot,
        Func<TRequest, IEnumerable<string>?> getTargetIds,
        Func<TRequest, Task<QueuedActionOutcome>> unifiedHandler,
        Action? onCancel = null,
        DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(captureSnapshot);
        ArgumentNullException.ThrowIfNull(getTargetIds);
        ArgumentNullException.ThrowIfNull(unifiedHandler);

        TRequest snapshot = captureSnapshot();
        string key = TaskQueue.BuildKey(operation, getTargetIds(snapshot));

        if (!_isBusy() && !_draining && _queue.Count == 0)
        {
            var outcome = await unifiedHandler(snapshot);
            return new QueuedSubmitResult(QueuedSubmitStatus.StartedImmediately, key, 0, 0, outcome);
        }

        var enq = _queue.Enqueue(title, () => unifiedHandler(snapshot), key, onCancel, nowUtc);
        if (enq.Duplicate)
            return new QueuedSubmitResult(QueuedSubmitStatus.Duplicate, key, enq.Position, enq.Id, null);

        return new QueuedSubmitResult(QueuedSubmitStatus.Queued, key, enq.Position, enq.Id, null);
    }

    /// <summary>Drains a single queued item when idle.</summary>
    public async Task<bool> DrainNextAsync()
    {
        if (_isBusy() || _draining) return false;
        if (!_queue.TryDequeue(out _, out _, out var work, out _) || work == null)
            return false;

        _draining = true;
        try
        {
            await work();
            return true;
        }
        finally
        {
            _draining = false;
        }
    }

    /// <summary>Drains all queued items sequentially in FIFO order while idle.</summary>
    public async Task<int> DrainAllAsync()
    {
        int ran = 0;
        while (await DrainNextAsync())
            ran++;
        return ran;
    }
}
