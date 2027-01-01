// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

namespace Merno.Core;

internal enum QState { Wait, Now, Done, Fail, Stopped, Skipped, Cancelled, Verifying, Unverified }

/// <summary>Остановка не прерывает установщик. Проверяем только реально запущенные пакеты по ID.</summary>
internal static class AppUpdateBatch
{
    internal static string QueueKey(IEnumerable<Apps.WingetUpdate> items) =>
        "apps:upgrades:" + string.Join(",", items.Select(u => u.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));

    internal static bool RequiresConfirmation(int count, bool deferred) => count > 1 || deferred;

    internal sealed record Result(QState[] States, List<Apps.WingetUpdate>? Remaining,
        List<Apps.WingetUpdate> Unchanged);

    internal static Result Run(IReadOnlyList<Apps.WingetUpdate> items, Func<bool> stopping,
        Func<Apps.WingetUpdate, QState> upgrade, Func<List<Apps.WingetUpdate>?> refresh,
        Action<int, QState, string?> report, Action<int> beforeRefresh)
    {
        var states = new QState[items.Count];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unchanged = new List<Apps.WingetUpdate>();
        void Set(int i, QState state, string? note = null)
        {
            states[i] = state;
            report(i, state, note);
        }

        int attempted = 0;
        bool installerMayBeRunning = false;
        for (int i = 0; i < items.Count; i++)
        {
            if (stopping()) { Set(i, QState.Cancelled); continue; }
            if (installerMayBeRunning) { Set(i, QState.Skipped, "Предыдущий установщик мог не завершиться"); continue; }
            if (!seen.Add(items[i].Id)) { Set(i, QState.Skipped, "Повтор пакета"); continue; }
            Set(i, QState.Now);
            // Обновление интерфейса могло обработать нажатие «Остановить».
            if (stopping()) { Set(i, QState.Cancelled); continue; }
            attempted++;
            QState result;
            try { result = upgrade(items[i]); }
            catch (Exception ex)
            {
                Log.Warn($"Обновление программы прервано ({ex.GetType().Name})");
                result = QState.Fail;
            }
            installerMayBeRunning = result == QState.Unverified;
            Set(i, result == QState.Done ? QState.Verifying : result,
                result == QState.Skipped ? "Нет более новой версии" : null);
        }

        if (attempted == 0) return new(states, null, unchanged);
        beforeRefresh(attempted);
        List<Apps.WingetUpdate>? remaining;
        try { remaining = refresh(); }
        catch (Exception ex)
        {
            Log.Warn($"Не удалось проверить установленные версии ({ex.GetType().Name}).");
            remaining = null;
        }
        for (int i = 0; i < items.Count; i++)
        {
            if (states[i] != QState.Verifying) continue;
            var item = items[i];
            if (remaining == null) Set(i, QState.Unverified);
            else if (remaining.Any(n => n.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase) && n.From == item.From))
            {
                unchanged.Add(item);
                Set(i, QState.Fail, "Версия не изменилась. Обнови в самой программе.");
            }
            else Set(i, QState.Done);
        }
        return new(states, remaining, unchanged);
    }
}
