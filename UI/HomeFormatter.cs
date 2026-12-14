// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Text.RegularExpressions;
using Merno.Core;

namespace Merno.UI;

/// <summary>Чистое форматирование и расчёт сводок для экрана «Главная» (без привязки к WPF).</summary>
internal static class HomeFormatter
{
    /// <summary>«NVIDIA GeForce RTX 4060: 566.36 (в Windows: 32.0.15.6636) от 03.12.2024» → «драйвер 566.36 от 03.12.2024».</summary>
    public static string? ShortDriver(string? d)
    {
        if (string.IsNullOrWhiteSpace(d)) return null;
        var m = Regex.Match(d, @"(?<![\d.])(\d{3}\.\d{2})(?![\d.])");
        var date = Regex.Match(d, @"\d{2}\.\d{2}\.\d{4}");
        string withoutDate = date.Success ? d.Replace(date.Value, "") : d;
        string ver = m.Success ? m.Value : Regex.Match(withoutDate, @"\d+(\.\d+)+").Value;
        return string.IsNullOrEmpty(ver) ? null : "драйвер " + ver + (date.Success ? " от " + date.Value : "");
    }

    /// <summary>Плата без длинных юридических названий: «Micro-Star International Co., Ltd. PRO B550M-P» → «MSI PRO B550M-P».</summary>
    public static string? ShortBoard(string? b)
    {
        if (string.IsNullOrWhiteSpace(b)) return null;
        foreach (var (from, to) in new[] { ("Micro-Star International Co., Ltd.", "MSI"), ("ASUSTeK COMPUTER INC.", "ASUS"), ("Gigabyte Technology Co., Ltd.", "Gigabyte"), ("ASRock", "ASRock") })
            b = b.Replace(from, to, StringComparison.OrdinalIgnoreCase);
        return Regex.Replace(b, @"\s*\(MS-\w+\)", "").Trim();
    }

    public static string? FreeOnSystem()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(root)) return null;
            var d = new DriveInfo(root);
            return Sh.FreeOf(d.AvailableFreeSpace, d.TotalSize);
        }
        catch { return null; }
    }

    public static (string Text, string BrushKey) ComputeHomeState(int worstSeverity, int badCount, int tipCount, bool checkedOnce)
    {
        if (worstSeverity >= 2) return (badCount == 1 ? "Есть проблема" : $"Есть проблемы: {badCount}", "Bad");
        if (worstSeverity == 1) return (tipCount == 1 ? "Есть совет" : $"Есть советы: {tipCount}", "Warn");
        if (checkedOnce) return ("Всё в порядке", "Ok");
        return ("Компьютер ещё не проверен", "Text");
    }

    public static (string What, string When) FormatRecentAction(BackupData data, IReadOnlyDictionary<string, string> tweakNames, DateTime today)
    {
        int n = data.Tweaks.Count;
        string what = data.Title != null
            ? data.Title
            : n == 0
                ? "Изменения в Windows"
                : n == 1 && tweakNames.TryGetValue(data.Tweaks[0], out var one)
                    ? one
                    : $"Применено {n} {SysInfo.Plural(n, "настройка", "настройки", "настроек")}";
        string when = data.Date.Date == today
            ? $"Сегодня {data.Date:HH:mm}"
            : data.Date.Date == today.AddDays(-1)
                ? $"Вчера {data.Date:HH:mm}"
                : data.Date.ToString("dd.MM.yyyy HH:mm");
        return (what, when);
    }

    public static (string Header, string Estimate) BuildPlanSummary(int tweakCount, int cleanCount, bool doClean, long homeJunk, bool doRestorePoint)
    {
        var head = new List<string>();
        if (tweakCount > 0) head.Add($"{tweakCount} {SysInfo.Plural(tweakCount, "настройка", "настройки", "настроек")}");
        if (cleanCount > 0) head.Add($"очистка ({cleanCount})");
        string header = head.Count == 0 ? "Что будет изменено" : "Что будет изменено: " + string.Join(" + ", head);

        var est = new List<string>();
        if (tweakCount > 0) est.Add($"{tweakCount} {SysInfo.Plural(tweakCount, "настройка", "настройки", "настроек")}");
        if (doClean) est.Add(homeJunk > 0 ? $"освободится около {Sh.Size(homeJunk)}" : "очистка мусора");
        if (doRestorePoint) est.Add("сначала точка восстановления");
        string joined = string.Join(", ", est);
        string estimate = (joined.Length > 0 ? char.ToUpper(joined[0]) + joined[1..] + ". " : "") + "Это займёт до 10 минут. Сохраните документы и закройте игры.";
        return (header, estimate);
    }
}
