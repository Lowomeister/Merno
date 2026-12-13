// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;

namespace Merno;

// ARCH-01 (гибрид): неадминистративный UI передаёт изменения повышенному helper-процессу.
// Перезапуск с UAC остаётся только для самообновления Merno.
public partial class MainWindow
{
    private async Task<ElevatedResult?> RunElevatedJobAsync(ElevatedJob job, string status)
    {
        ElevatedResult? result = null;
        bool ran = await Busy(status, () => result = Elevation.Run(
            job,
            onStatus: msg => Dispatcher.BeginInvoke(() => SetStatus(msg, detectError: false)),
            onLog: (line, level) => Dispatcher.BeginInvoke(() => OnLog(line, level))),
            adminRequired: false);
        if (!ran) return null;
        if (result == null || !result.Ok)
        {
            Warn(result?.Message ?? "Повышенный процесс не вернул результат.");
            return null;
        }
        if (!string.IsNullOrWhiteSpace(result.Message)) Log.Warn("Повышенный процесс: " + result.Message);
        return result;
    }

    private async Task RunToolAsync(string tool, string status, Func<Task> local)
    {
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(new ElevatedJob { Tool = tool }, status);
            if (jr != null && !string.IsNullOrEmpty(jr.Message)) SetStatus(jr.Message);
            return;
        }
        await local();
    }
}
