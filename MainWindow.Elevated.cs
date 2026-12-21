// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using Merno.Core;

namespace Merno;

// ARCH-01 (гибрид): неадминистративный UI передаёт изменения повышенному helper-процессу.
// Перезапуск с UAC остаётся только для самообновления Merno.
public partial class MainWindow
{
    private async Task<ElevatedResult?> RunElevatedJobAsync(
        ElevatedJob job,
        string status,
        Action<ElevatedStageEvent>? onStage = null,
        CancellationToken cancel = default,
        bool returnOnPartialFailure = false)
    {
        var (qTitle, qItems) = DescribeElevatedJob(job, status);
        int activeIdx = 0;
        if (qItems.Count > 0)
        {
            QueueStart(qTitle, qItems);
            QueueSet(0, QState.Now);
        }

        ElevatedResult? result = null;
        bool ran = await Busy(status, () => result = Elevation.Run(
            job,
            onStatus: msg => Dispatcher.BeginInvoke(() =>
            {
                SetStatus(msg, detectError: false);
                if (qItems.Count == 0 || !_qRunning) return;
                for (int i = activeIdx + 1; i < qItems.Count; i++)
                {
                    if (msg.Contains(qItems[i], StringComparison.OrdinalIgnoreCase))
                    {
                        for (int done = activeIdx; done < i; done++)
                            QueueSet(done, QState.Done);
                        activeIdx = i;
                        QueueSet(activeIdx, QState.Now);
                        break;
                    }
                }
                string detail = msg;
                if (activeIdx < qItems.Count && detail.StartsWith(qItems[activeIdx] + ":", StringComparison.OrdinalIgnoreCase))
                    detail = detail[(qItems[activeIdx].Length + 1)..].Trim();
                QueueDetail(detail);
            }),
            onLog: (line, level) => Dispatcher.BeginInvoke(() => OnLog(line, level)),
            onStage: onStage == null ? null : ev => Dispatcher.BeginInvoke(() => onStage(ev)),
            cancel: cancel),
            adminRequired: false);

        if (qItems.Count > 0)
        {
            bool jobOk = ran && result != null && result.Ok;
            if (jobOk && qTitle == "Установка" && qItems.Count == 1 && result!.Installed == 0 && (job.InstallApps.Count > 0 || job.InstallWingetIds.Count > 0))
                jobOk = false;

            if (ran && result != null && result.Items.Count > 0)
            {
                // Apply per-item results reported by helper instead of painting the whole queue green.
                var byId = result.Items
                    .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < qItems.Count; i++)
                {
                    if (byId.TryGetValue(qItems[i], out var itemRes))
                    {
                        var st = itemRes.Status switch
                        {
                            "Failed" => QState.Fail,
                            "Skipped" => QState.Fail,
                            _ => QState.Done
                        };
                        string? note = itemRes.Status == "Skipped"
                            ? (string.IsNullOrWhiteSpace(itemRes.Message) ? "Пропущено" : itemRes.Message)
                            : itemRes.Message;
                        QueueSet(i, st, note);
                    }
                    else if (i < activeIdx)
                    {
                        QueueSet(i, QState.Done);
                    }
                    else
                    {
                        QueueSet(i, jobOk ? QState.Done : QState.Fail, jobOk ? null : result.Message);
                    }
                }
            }
            else if (jobOk)
            {
                for (int i = activeIdx; i < qItems.Count; i++)
                    QueueSet(i, QState.Done);
            }
            else
            {
                string? note = !ran ? "Отменено" : (result?.Message ?? "Не удалось выполнить задачу");
                QueueSet(activeIdx, QState.Fail, note);
            }
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            QueueFinish();
        }

        if (!ran) return null;
        if (result != null && result.RestorePointFailed && !job.SkipRestorePoint)
        {
            if (Ask(RestorePointPolicy.FailedAskText, "Точка восстановления", MessageBoxImage.Warning, "Продолжить", "Отмена"))
            {
                job.SkipRestorePoint = true;
                return await RunElevatedJobAsync(job, status, onStage, cancel, returnOnPartialFailure);
            }
            return null;
        }
        if (result == null)
        {
            Warn("Не удалось выполнить действие. Попробуйте ещё раз.");
            return null;
        }
        if (!result.Ok)
        {
            if (!returnOnPartialFailure)
            {
                if (!App.IsAdmin && result.Message != null &&
                    result.Message.Contains("Повышение прав", StringComparison.OrdinalIgnoreCase))
                {
                    if (Ask($"{result.Message}\n\nПерезапустить Merno в режиме администратора?",
                            "Режим администратора", MessageBoxImage.Question, "Войти в режим администратора", "Отмена"))
                        Elevation.RestartAsAdmin();
                }
                else
                {
                    Warn(result.Message ?? "Не удалось выполнить действие. Попробуйте ещё раз.");
                }
                return null;
            }
            if (!string.IsNullOrWhiteSpace(result.Message)) Log.Warn("Повышенный процесс: " + result.Message);
            return result;
        }
        if (!string.IsNullOrWhiteSpace(result.Message)) Log.Warn("Повышенный процесс: " + result.Message);
        return result;
    }

    /// <summary>Creates a restore point in admin mode with explicit progress and unified failure prompt.</summary>
    private async Task<(bool Proceed, bool Created)> EnsureRestorePointAdminAsync()
    {
        bool created = false;
        if (!await Busy(RestorePointPolicy.ProgressStepText, () => created = Backup.CreateRestorePoint()))
            return (false, false);
        if (created) return (true, true);
        bool proceed = Ask(RestorePointPolicy.FailedAskText, "Точка восстановления", MessageBoxImage.Warning, "Продолжить", "Отмена");
        return (proceed, false);
    }

    private static (string Title, List<string> Items) DescribeElevatedJob(ElevatedJob job, string status)
    {
        var (title, items) = DescribeElevatedJobCore(job, status);
        if (job.RestorePoint && !job.SkipRestorePoint && items.Count > 0)
            items.Insert(0, "Точка восстановления");
        return (title, items);
    }

    private static (string Title, List<string> Items) DescribeElevatedJobCore(ElevatedJob job, string status)
    {
        if (job.UpgradeApps.Count > 0)
            return ("Обновление", job.UpgradeApps.Select(u => string.IsNullOrWhiteSpace(u.Name) ? (u.Id ?? "") : u.Name!).ToList());
        if (job.InstallApps.Count > 0 || job.InstallWingetIds.Count > 0)
            return ("Установка", job.InstallApps.Concat(job.InstallWingetIds).ToList());
        if (job.UninstallApps.Count > 0 || job.UninstallAppxPackages.Count > 0)
            // Для Appx helper сообщает результат по человеческому имени пакета (Uninstall.NiceAppxName),
            // а не по Microsoft.GamingApp: иначе в очереди были бы сырые ID и статусы не совпадали бы с пунктами.
            return ("Удаление", job.UninstallApps
                .Concat(job.UninstallAppxPackages.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Uninstall.NiceAppxName))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        if (job.Clean.Count > 0)
            return ("Очистка", job.Clean.Select(id => CleanUi.TryGetValue(id, out var ui) ? ui.Name : id).ToList());
        if (job.Apply.Count > 0 || job.Revert.Count > 0)
            return ("Настройки Windows", job.Apply.Concat(job.Revert).ToList());
        if (job.InstallDrivers.Count > 0 || job.RemoveDrivers.Count > 0)
            return ("Драйверы", job.InstallDrivers.Concat(job.RemoveDrivers).ToList());
        if (job.WindowsUpdates)
            return ("Обновления Windows", new List<string> { "Обновления Windows" });
        if (job.InstallWinget)
            return ("Подготовка", new List<string> { "Установка winget" });
        if (job.InstallStore)
            return ("Установка", new List<string> { "Microsoft Store" });
        string label = status.Replace(" с правами администратора", "").TrimEnd('…', '.', ' ');
        return ("Выполнение", string.IsNullOrWhiteSpace(label) ? new List<string>() : new List<string> { label });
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
