// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

public sealed record TaskQueueSnapshotItem(long Id, string Key, string Title, DateTime EnqueuedUtc);

public sealed record TaskQueueEnqueueResult(bool Added, bool Duplicate, int Position, long Id);

/// <summary>
/// Thread-safe FIFO queue for user requests submitted while Merno is already running a task.
/// Deduplicates waiting entries by key (case-insensitive) and supports cancelling individual or all pending items.
/// </summary>
public sealed class TaskQueue
{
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
