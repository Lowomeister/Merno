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
    private readonly record struct Query(string File, string Args, bool Stream);
    private sealed record PendingQuery(long Generation, TaskCompletionSource<(int Code, string Output)> Tcs);
    private readonly Dictionary<Query, PendingQuery> _active = new();
    private long _generation;

    internal static bool IsWinget(string? file) =>
        string.Equals(Path.GetFileName(file), "winget.exe", StringComparison.OrdinalIgnoreCase);

    // Разрешаем объединять только конкретные команды чтения без получателя построчного вывода.
    internal static bool IsQuery(string args) =>
        args == "--version" || args.StartsWith("show ", StringComparison.Ordinal) ||
        args.StartsWith("search ", StringComparison.Ordinal) ||
        args == UpgradeListArguments || args == UpgradeListArguments + " --source winget" ||
        args == UpgradeListArguments + " --source msstore";

    internal (int Code, string Output) Run(string file, string args, int timeout, bool stream,
        Func<int, (int Code, string Output)> launch, bool hasCallback = false, CancellationToken ct = default)
    {
        if (!IsQuery(args))
        {
            // Ни до, ни после мутации запросы чтения не должны получать устаревший общий ответ.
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

        if (hasCallback) return RunQuery(timeout, launch, ct);
        var key = new Query(file, args, stream);
        bool owner;
        long gen;
        PendingQuery pending;
        lock (_active)
        {
            gen = _generation;
            if (_active.TryGetValue(key, out var existing) && existing.Generation == gen)
            {
                owner = false;
                pending = existing;
            }
            else
            {
                owner = true;
                pending = new PendingQuery(gen, new(TaskCreationOptions.RunContinuationsAsynchronously));
                _active[key] = pending;
            }
        }
        if (!owner)
        {
            try
            {
                return pending.Tcs.Task.Wait(timeout, ct)
                    ? pending.Tcs.Task.GetAwaiter().GetResult()
                    : (-1, Sh.TimedOut);
            }
            catch (OperationCanceledException)
            {
                return (-1, "Отменено.");
            }
        }

        var result = (Code: -1, Output: "Запрос winget завершился с ошибкой.");
        try
        {
            result = RunQuery(timeout, launch, ct);
            return result;
        }
        finally
        {
            lock (_active)
            {
                if (_active.TryGetValue(key, out var current) && ReferenceEquals(current, pending))
                    _active.Remove(key);
            }
            pending.Tcs.TrySetResult(result);
        }
    }

    private (int Code, string Output) RunQuery(int timeout, Func<int, (int Code, string Output)> launch, CancellationToken ct)
    {
        long start = Environment.TickCount64;
        bool acquired;
        try { acquired = _queries.Wait(timeout, ct); }
        catch (OperationCanceledException) { return (-1, "Отменено."); }
        if (!acquired) return (-1, Sh.TimedOut);
        try
        {
            if (ct.IsCancellationRequested) return (-1, "Отменено.");
            long remaining = timeout - (Environment.TickCount64 - start);
            return remaining > 0 ? launch((int)remaining) : (-1, Sh.TimedOut);
        }
        finally { _queries.Release(); }
    }

    public void Dispose() => _queries.Dispose();
}
