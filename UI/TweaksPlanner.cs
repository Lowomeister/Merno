// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Text.Json;
using Merno.Core;

namespace Merno.UI;

/// <summary>Чистая логика пресетов, проверок и формирования заданий для «Настроек Windows» (без привязки к WPF).</summary>
internal static class TweaksPlanner
{
    public static string SerializePreset(IEnumerable<string> tweakIds, string appVersion) =>
        JsonSerializer.Serialize(
            new { app = "Merno", version = appVersion, tweaks = tweakIds.Distinct(StringComparer.Ordinal).ToArray() },
            new JsonSerializerOptions { WriteIndented = true });

    public static List<string> ParsePreset(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("tweaks")
            .EnumerateArray()
            .Select(x => x.GetString())
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public static bool NeedsRestorePoint(IReadOnlyCollection<Tweak> toApply) =>
        toApply.Any(t => t.Risk >= 1 || !t.CanRevert);

    public static ElevatedJob BuildElevatedJob(IReadOnlyCollection<Tweak> toApply, IReadOnlyCollection<Tweak> toRevert, bool restorePoint, bool report) =>
        new()
        {
            Apply = toApply.Select(t => t.Id).ToList(),
            Revert = toRevert.Select(t => t.Id).ToList(),
            RestorePoint = restorePoint,
            Report = report
        };
}
