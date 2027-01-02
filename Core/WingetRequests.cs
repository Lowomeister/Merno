// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>Ограничивает фоновые запросы winget. Установки уже сериализованы через SystemOperation.</summary>
internal sealed class WingetRequests : IDisposable
{
    internal static readonly WingetRequests Shared = new();
    internal const string UpgradeListArguments = "upgrade --accept-source-agreements --disable-interactivity";
    private readonly SemaphoreSlim _queries = new(2, 2);
    private readonly SemaphoreSlim _searchQueries = new(2, 2);
    private readonly record struct Query(string File, string Args, bool Stream);
    private sealed record PendingQuery(long Generation, TaskCompletionSource<(int Code, string Output)> Tcs);
    private readonly Dictionary<Query, PendingQuery> _active = new();
    private readonly Dictionary<Query, PendingQuery> _activeSearches = new();
    private long _generation;

    internal static bool IsWinget(string? file) =>
        string.Equals(Path.GetFileName(file), "winget.exe", StringComparison.OrdinalIgnoreCase);

    // Разрешаем объединять только конкретные команды чтения без получателя построчного вывода.
    internal static bool IsQuery(string args) =>
        args == "--version" || args.StartsWith("show ", StringComparison.Ordinal) ||
        args.StartsWith("search ", StringComparison.Ordinal) ||
        args == UpgradeListArguments || args == UpgradeListArguments + " --source winget" ||
        args == UpgradeListArguments + " --source msstore";

    /// <summary>Интерактивный поиск в каталоге winget: изолирован от фоновых show/upgrade и не сбрасывается установкой.</summary>
    internal static bool IsSearchQuery(string args) =>
        args.StartsWith("search ", StringComparison.Ordinal);

    internal (int Code, string Output) Run(string file, string args, int timeout, bool stream,
        Func<int, (int Code, string Output)> launch, bool hasCallback = false, CancellationToken ct = default)
    {
        if (!IsQuery(args))
        {
            // Ни до, ни после мутации фоновые запросы чтения не должны получать устаревший общий ответ.
            // Интерактивный поиск в удалённом каталоге (_activeSearches) не зависит от локальных установок.
            lock (_active)
            {
                _generation++;
                _active.Clear();
            }
            try { return launch(timeout); }
            finally
            {
                lock (_active)
                {
                    _generation++;
                    _active.Clear();
                }
            }
        }

        bool isSearch = IsSearchQuery(args);
        SemaphoreSlim gate = isSearch ? _searchQueries : _queries;
        Dictionary<Query, PendingQuery> activeMap = isSearch ? _activeSearches : _active;

        if (hasCallback) return RunQuery(gate, timeout, launch, ct);
        return RunCoalescedQuery(gate, activeMap, trackGeneration: !isSearch, new Query(file, args, stream), timeout, launch, ct);
    }

    private (int Code, string Output) RunCoalescedQuery(
        SemaphoreSlim gate,
        Dictionary<Query, PendingQuery> activeMap,
        bool trackGeneration,
        Query key,
        int timeout,
        Func<int, (int Code, string Output)> launch,
        CancellationToken ct)
    {
        long start = Environment.TickCount64;
        while (true)
        {
            if (ct.IsCancellationRequested) return (-1, "Отменено.");
            long elapsed = Environment.TickCount64 - start;
            int remaining = (int)Math.Max(0, timeout - elapsed);
            if (remaining <= 0) return (-1, Sh.TimedOut);

            bool owner;
            PendingQuery pending;
            lock (activeMap)
            {
                long gen = trackGeneration ? _generation : 0;
                if (activeMap.TryGetValue(key, out var existing) && (!trackGeneration || existing.Generation == gen))
                {
                    owner = false;
                    pending = existing;
                }
                else
                {
                    owner = true;
                    pending = new PendingQuery(gen, new(TaskCreationOptions.RunContinuationsAsynchronously));
                    activeMap[key] = pending;
                }
            }

            if (!owner)
            {
                try
                {
                    if (!pending.Tcs.Task.Wait(remaining, ct))
                        return (-1, Sh.TimedOut);
                    return pending.Tcs.Task.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) return (-1, "Отменено.");
                    // Владелец отменил свой запрос, пока мы ждали: повторяем уже со своим запуском.
                    continue;
                }
                catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException))
                {
                    if (ct.IsCancellationRequested) return (-1, "Отменено.");
                    continue;
                }
            }

            var result = (Code: -1, Output: "Запрос winget завершился с ошибкой.");
            bool cancelledByOwner = false;
            try
            {
                result = RunQuery(gate, remaining, launch, ct);
                cancelledByOwner = ct.IsCancellationRequested;
                return result;
            }
            finally
            {
                lock (activeMap)
                {
                    if (activeMap.TryGetValue(key, out var current) && ReferenceEquals(current, pending))
                        activeMap.Remove(key);
                }
                if (cancelledByOwner)
                    pending.Tcs.TrySetCanceled(ct);
                else
                    pending.Tcs.TrySetResult(result);
            }
        }
    }

    private static (int Code, string Output) RunQuery(SemaphoreSlim gate, int timeout, Func<int, (int Code, string Output)> launch, CancellationToken ct)
    {
        long start = Environment.TickCount64;
        bool acquired;
        try { acquired = gate.Wait(timeout, ct); }
        catch (OperationCanceledException) { return (-1, "Отменено."); }
        if (!acquired) return (-1, Sh.TimedOut);
        try
        {
            if (ct.IsCancellationRequested) return (-1, "Отменено.");
            long remaining = timeout - (Environment.TickCount64 - start);
            return remaining > 0 ? launch((int)remaining) : (-1, Sh.TimedOut);
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        _queries.Dispose();
        _searchQueries.Dispose();
    }
}
