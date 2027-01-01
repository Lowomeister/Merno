// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>Ограничивает фоновые запросы winget. Установки уже сериализованы через SystemOperation.</summary>
internal sealed class WingetRequests : IDisposable
{
    internal static readonly WingetRequests Shared = new();
    private readonly SemaphoreSlim _queries = new(2, 2);
    private readonly record struct Query(string File, string Args, int Timeout, bool Stream);
    private readonly Dictionary<Query, TaskCompletionSource<(int Code, string Output)>> _active = new();

    internal static bool IsWinget(string? file) =>
        string.Equals(Path.GetFileName(file), "winget.exe", StringComparison.OrdinalIgnoreCase);

    // Разрешаем объединять только конкретные команды чтения без получателя построчного вывода.
    internal static bool IsQuery(string args) =>
        args == "--version" || args.StartsWith("show ", StringComparison.Ordinal) ||
        args.StartsWith("search ", StringComparison.Ordinal) ||
        args == "upgrade --accept-source-agreements --disable-interactivity";

    internal (int Code, string Output) Run(string file, string args, int timeout, bool stream,
        Func<int, (int Code, string Output)> launch, bool hasCallback = false)
    {
        if (!IsQuery(args))
        {
            // Проверка версии после установки не должна получить ответ запроса, начатого до неё.
            try { return launch(timeout); }
            finally { lock (_active) _active.Clear(); }
        }

        if (hasCallback) return RunQuery(timeout, launch);
        var key = new Query(file, args, timeout, stream);
        bool owner;
        TaskCompletionSource<(int Code, string Output)> pending;
        lock (_active)
        {
            owner = !_active.TryGetValue(key, out pending!);
            if (owner)
            {
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _active.Add(key, pending);
            }
        }
        if (!owner)
            return pending.Task.Wait(timeout) ? pending.Task.GetAwaiter().GetResult() : (-1, Sh.TimedOut);

        var result = (Code: -1, Output: "Запрос winget завершился с ошибкой.");
        try
        {
            result = RunQuery(timeout, launch);
            return result;
        }
        finally
        {
            lock (_active)
            {
                if (_active.TryGetValue(key, out var current) && current == pending) _active.Remove(key);
            }
            pending.TrySetResult(result);
        }
    }

    private (int Code, string Output) RunQuery(int timeout, Func<int, (int Code, string Output)> launch)
    {
        long start = Environment.TickCount64;
        if (!_queries.Wait(timeout)) return (-1, Sh.TimedOut);
        try
        {
            long remaining = timeout - (Environment.TickCount64 - start);
            return remaining > 0 ? launch((int)remaining) : (-1, Sh.TimedOut);
        }
        finally { _queries.Release(); }
    }

    public void Dispose() => _queries.Dispose();
}
