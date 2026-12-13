// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>Один пункт предварительного списка: что именно изменится, если нажать «Оптимизировать».</summary>
public sealed class ChangePreviewItem
{
    /// <summary>tweak, clean или restore.</summary>
    public required string Kind { get; init; }
    public required string Name { get; init; }
    /// <summary>Параметры реестра, службы, задачи, размер очистки и другие подробности.</summary>
    public string Detail { get; init; } = "";
    /// <summary>Осторожно или не откатывается — в интерфейсе показываем предупреждающим цветом.</summary>
    public bool Warning { get; init; }
}

/// <summary>
/// Dry-run: собирает точный список изменений до их применения. Ничего не читает из реестра и не меняет:
/// только перечисляет уже выбранные настройки и категории очистки.
/// </summary>
public static class ChangePreview
{
    public static List<ChangePreviewItem> Build(
        IEnumerable<Tweak>? tweaks,
        IEnumerable<CleanTarget>? clean,
        SysInfo? sys,
        bool restorePoint)
    {
        var res = new List<ChangePreviewItem>();
        foreach (var t in tweaks ?? Enumerable.Empty<Tweak>())
        {
            if (t == null) continue;
            var parts = new List<string>();
            int reg = t.Reg?.Count(r => r != null && r.Applicable(sys)) ?? 0;
            int svc = t.Svc?.Count ?? 0;
            int tasks = t.Tasks?.Count ?? 0;
            if (reg > 0) parts.Add($"{reg} {SysInfo.Plural(reg, "параметр реестра", "параметра реестра", "параметров реестра")}");
            if (svc > 0) parts.Add($"{svc} {SysInfo.Plural(svc, "служба", "службы", "служб")}");
            if (tasks > 0) parts.Add($"{tasks} {SysInfo.Plural(tasks, "задача", "задачи", "задач")}");
            if (reg + svc + tasks == 0 && t.Do != null) parts.Add("настройка Windows");
            if (t.Reboot) parts.Add("нужна перезагрузка");
            if (!t.CanRevert) parts.Add("не откатывается");
            res.Add(new ChangePreviewItem
            {
                Kind = "tweak",
                Name = t.Name,
                Detail = string.Join(", ", parts),
                Warning = t.Risk >= 1 || !t.CanRevert
            });
        }

        foreach (var c in clean ?? Enumerable.Empty<CleanTarget>())
        {
            if (c == null) continue;
            string detail = c.Size switch
            {
                > 0 => "около " + Sh.Size(c.Size),
                0 when c.Count > 0 => $"{c.Count} {SysInfo.Plural(c.Count, "запись", "записи", "записей")}",
                0 => "пусто",
                -1 => "размер неизвестен",
                _ => "размер ещё не посчитан"
            };
            if (c.Recycle) detail += ", навсегда";
            if (c.Leftovers) detail += ", не откатывается";
            res.Add(new ChangePreviewItem
            {
                Kind = "clean",
                Name = c.Name,
                Detail = detail,
                Warning = c.Recycle || c.Leftovers
            });
        }

        if (restorePoint)
            res.Add(new ChangePreviewItem
            {
                Kind = "restore",
                Name = "Точка восстановления",
                Detail = "создаётся до изменений",
                Warning = false
            });

        return res;
    }
}
