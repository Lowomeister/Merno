// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

// Короткоживущий процесс Windows PowerShell проверяет событие только на границах
// действий WUA. Уже запущенные Download и Install не прерываются.
internal sealed class UpdateStop : IDisposable
{
    private readonly EventWaitHandle _event;
    private readonly CancellationTokenRegistration _registration;
    internal string Script { get; }

    internal UpdateStop(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string name = $@"Local\Merno.Stop.{Guid.NewGuid():N}";
        _event = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        _registration = token.Register(RequestStop);
        Script = $"try {{ $mernoStop = [System.Threading.EventWaitHandle]::OpenExisting('{name}') }} " +
                 "catch { 'ERR:Не удалось подключить сигнал остановки'; return }\n";
    }

    // Тайм-аут также запрашивает остановку до следующего пакета.
    internal void RequestStop() => _event.Set();

    internal static void CheckResult(string output, CancellationToken token)
    {
        if (!token.IsCancellationRequested) return;
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith("STOP:", StringComparison.Ordinal)) continue;
            var parts = line.Split(':');
            if (parts.Length == 3 && int.TryParse(parts[1], out int count) && count >= 0 && parts[2] is "0" or "1")
                throw new UpdateStoppedException(count, parts[2] == "1", token);
        }
    }

    public void Dispose()
    {
        _registration.Dispose();
        _event.Dispose();
    }
}

internal sealed class UpdateStoppedException(int installed, bool reboot, CancellationToken token)
    : OperationCanceledException(token)
{
    internal int Installed { get; } = installed;
    internal bool Reboot { get; } = reboot;
}
