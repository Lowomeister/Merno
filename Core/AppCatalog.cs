// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>Отбор программ для каталога и сопоставление его строк с пакетами winget.</summary>
internal static class AppCatalog
{
    internal readonly record struct Row(AppItem App, bool Installed);
    internal sealed record Section(string? Category, IReadOnlyList<Row> Rows)
    {
        internal int InstalledCount => Rows.Count(row => row.Installed);
    }

    internal static List<AppItem> VisibleApps(IEnumerable<AppItem> catalog, SysInfo? system) =>
        catalog.Where(app => app.tab == null && (system == null || Apps.Fits(app, system))).ToList();

    internal static IEnumerable<Section> Sections(IEnumerable<AppItem> catalog, IReadOnlySet<string> installed, int sortMode)
    {
        var rows = catalog.Select(app => new Row(app, installed.Contains(app.name)));
        // В режиме категорий важен исходный порядок и разделов, и программ внутри них.
        if (sortMode == 0)
        {
            foreach (var group in rows.GroupBy(row => row.App.category))
                yield return new Section(group.Key ?? "", group.ToArray());
            yield break;
        }

        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var sorted = sortMode switch
        {
            1 => rows.OrderBy(row => row.App.name, comparer),
            2 => rows.OrderByDescending(row => row.App.name, comparer),
            _ => rows.OrderByDescending(row => row.Installed).ThenBy(row => row.App.name, comparer)
        };
        yield return new Section(null, sorted.ToArray());
    }

    // Сохраняем первый результат для каждого ID и исходный рейтинг внутри каждой группы.
    internal static List<AppItem> WingetSearchResults(IEnumerable<AppItem> results, SysInfo? system) =>
        results.Where(app => !Apps.IsYandex(app.name) && !Apps.IsYandex(app.winget ?? ""))
            .DistinctBy(app => app.winget ?? app.name, StringComparer.OrdinalIgnoreCase)
            .Where(app => system == null || Apps.Fits(app, system))
            .OrderByDescending(app => app.trusted)
            .ToList();

    internal static List<string> BundleIds(IEnumerable<AppItem> catalog, IReadOnlySet<string> selected, IReadOnlySet<string> installed)
    {
        var source = selected.Count > 0 ? selected : installed;
        return catalog.Where(app => source.Contains(app.name) && !string.IsNullOrWhiteSpace(app.winget))
            .Select(app => app.winget!).ToList();
    }

    internal static IEnumerable<string> BundleMatches(IEnumerable<AppItem> catalog, IEnumerable<string> knownIds)
    {
        var ids = new HashSet<string>(knownIds, StringComparer.OrdinalIgnoreCase);
        if (ids.Count == 0) yield break;
        foreach (var app in catalog)
        {
            if (string.IsNullOrWhiteSpace(app.winget)) continue;
            // Одна строка каталога может устанавливать сразу несколько пакетов.
            if (app.winget.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(ids.Contains))
                yield return app.name;
        }
    }
}
