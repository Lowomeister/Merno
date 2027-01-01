// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>Выполняет только подтверждённый список с главной. Выбор профиля и диалоги остаются в окне.</summary>
internal static class HomeOptimization
{
    internal sealed record Result(IReadOnlyList<Tweak> Applied, long Freed, string? ReportPath,
        IReadOnlyList<string> Failed, IReadOnlyList<string> Skipped)
    {
        internal bool HasIssues => Failed.Count != 0 || Skipped.Count != 0 || ReportPath == null;
    }

    internal static bool Allowed(Tweak tweak) => tweak.CanRevert && tweak.Risk < 2 && tweak.Confirm == null;
    internal static bool DefaultCleanup(CleanTarget target) =>
        target.Default && !target.Dism && !target.Recycle && !target.Leftovers;

    internal static Result RunConfirmed(IReadOnlyList<Tweak> tweaks, IReadOnlyList<CleanTarget> targets,
        FirstRunOps ops, Func<CleanTarget, Cleaner.CleanOutcome> clean,
        Func<IReadOnlyList<Tweak>, long, string?> writeReport,
        Action<string, int, int> progress, Action<string> logOk)
    {
        // Настройки с отдельным подтверждением и ручная очистка доступны в своих разделах.
        if (tweaks.Any(t => !Allowed(t)) || targets.Any(c => !DefaultCleanup(c)))
            throw new InvalidOperationException("Список оптимизации изменился. Проверь выбранные действия ещё раз.");

        var applied = new List<Tweak>();
        var failed = new List<string>();
        var skipped = new List<string>();
        long freed = 0;
        int step = 0, total = tweaks.Count + targets.Count + 1;
        using (ops.BeginBackupSession())
        {
            try
            {
                foreach (var tweak in tweaks)
                {
                    progress(tweak.Name, step++, total);
                    try
                    {
                        if (ops.IsTweakApplied(tweak)) continue;
                        ops.ApplyTweak(tweak);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed.Add(tweak.Name);
                        ops.LogWarn($"Настройка {tweak.Id}: {ex.GetType().Name}");
                        continue;
                    }
                    applied.Add(tweak);
                    logOk(tweak.Name);
                }
            }
            // Если запись отката не удалась, очистку не начинаем.
            finally { ops.SaveBackup(); }
        }

        foreach (var target in targets)
        {
            progress("Чищу: " + target.Name, step++, total);
            try
            {
                var outcome = clean(target);
                freed += outcome.Freed;
                if (outcome.Failed) failed.Add(target.Name);
                else if (outcome.Skipped) skipped.Add(target.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(target.Name);
                ops.LogWarn($"Очистка {target.Id}: {ex.GetType().Name}");
            }
        }

        progress("Сохраняю отчёт…", step, total);
        if (FirstRunRunner.NeedsAppxRefresh(applied)) ops.RefreshAppx(true);
        string? path = writeReport(applied, freed);
        var result = new Result(applied, freed, path, failed, skipped);
        progress(result.HasIssues ? "Есть замечания" : "Готово", total, total);
        return result;
    }
}
