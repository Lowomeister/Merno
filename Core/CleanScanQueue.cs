// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>One request per cleanup category. The owning UI context schedules and cancels requests.</summary>
internal sealed class CleanScanQueue(int concurrency) : IDisposable
{
    private sealed class Request : IDisposable
    {
        internal readonly CancellationTokenSource Stop = new();
        internal bool Measuring;
        internal Task Completion = Task.CompletedTask;

        public void Dispose() => Stop.Dispose();
    }

    private readonly Dictionary<string, Request> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _slots = new(concurrency);
    private int _outstanding;
    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_outstanding == 0) _slots.Dispose();
        else CancelAll(); // A pending operation may still need to release its slot.
    }

    internal Task RunAsync(string id, bool measuring, Func<CancellationToken, Task> work)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running.TryGetValue(id, out var current))
        {
            current.Measuring |= measuring;
            return current.Completion;
        }

        var request = new Request { Measuring = measuring };
        _running.Add(id, request);
        _outstanding++;
        return request.Completion = ExecuteAsync(id, request, work);
    }

    internal void Cancel(string id, bool previewOnly = false)
    {
        if (!_running.TryGetValue(id, out var request) || (previewOnly && request.Measuring)) return;
        _running.Remove(id);
        request.Stop.Cancel();
    }

    internal void CancelAll()
    {
        foreach (string id in _running.Keys.ToArray()) Cancel(id);
    }

    private async Task ExecuteAsync(string id, Request request, Func<CancellationToken, Task> work)
    {
        var token = request.Stop.Token;
        try
        {
            await _slots.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                await work(token);
            }
            finally { _slots.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Obsolete scans never publish partial results.
        }
        finally
        {
            if (_running.TryGetValue(id, out var current) && current == request) _running.Remove(id);
            request.Dispose();
            if (--_outstanding == 0 && _disposed) _slots.Dispose();
        }
    }
}
