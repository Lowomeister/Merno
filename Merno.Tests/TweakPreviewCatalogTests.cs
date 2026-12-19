// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using Merno.Core;
using Merno.UI;

namespace Merno.Tests;

public class TweakPreviewCatalogTests
{
    [Fact]
    public void EveryCatalogTweakHasCompletePreviewSpec()
    {
        var allTweaks = Catalog.All();
        Assert.NotEmpty(allTweaks);

        var previewIds = TweakPreviewCatalog.AllIds().ToHashSet(StringComparer.Ordinal);
        var missing = new List<string>();

        foreach (var tweak in allTweaks)
        {
            if (!previewIds.Contains(tweak.Id) || !TweakPreviewCatalog.TryGet(tweak.Id, out var spec) || spec == null)
            {
                missing.Add(tweak.Id);
                continue;
            }

            Assert.Equal(tweak.Id, spec.TweakId);
            Assert.True(Enum.IsDefined(spec.SceneKind), $"Invalid SceneKind for {tweak.Id}");
            Assert.False(string.IsNullOrWhiteSpace(spec.SceneTitle), $"Empty SceneTitle for {tweak.Id}");
            Assert.False(string.IsNullOrWhiteSpace(spec.SceneGlyph), $"Empty SceneGlyph for {tweak.Id}");
            Assert.False(string.IsNullOrWhiteSpace(spec.BeforeLabel), $"Empty BeforeLabel for {tweak.Id}");
            Assert.False(string.IsNullOrWhiteSpace(spec.AfterLabel), $"Empty AfterLabel for {tweak.Id}");
            Assert.False(string.IsNullOrWhiteSpace(spec.SummaryDiff), $"Empty SummaryDiff for {tweak.Id}");

            var fetched = TweakPreviewCatalog.Get(tweak.Id);
            Assert.Equal(spec, fetched);
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void PreviewCatalogContainsNoOrphanTweakIds()
    {
        var catalogIds = Catalog.All().Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var orphans = TweakPreviewCatalog.AllIds()
            .Where(id => !catalogIds.Contains(id))
            .ToList();

        Assert.Empty(orphans);
        Assert.Equal(catalogIds.Count, TweakPreviewCatalog.AllIds().Count);
    }

    [Fact]
    public void AllPreviewSceneKindsAreCovered()
    {
        var usedKinds = TweakPreviewCatalog.AllIds()
            .Select(id => TweakPreviewCatalog.Get(id).SceneKind)
            .ToHashSet();

        foreach (var kind in Enum.GetValues<TweakPreviewSceneKind>())
            Assert.Contains(kind, usedKinds);
    }

    [Fact]
    public void UnknownTweakIdFallsBackSafely()
    {
        Assert.False(TweakPreviewCatalog.TryGet("non_existent_tweak_id", out var missing));
        Assert.Null(missing);

        var fallback = TweakPreviewCatalog.Get("non_existent_tweak_id");
        Assert.False(string.IsNullOrWhiteSpace(fallback.SceneTitle));
        Assert.False(string.IsNullOrWhiteSpace(fallback.SceneGlyph));
        Assert.False(string.IsNullOrWhiteSpace(fallback.BeforeLabel));
        Assert.False(string.IsNullOrWhiteSpace(fallback.AfterLabel));
        Assert.False(string.IsNullOrWhiteSpace(fallback.SummaryDiff));
    }
}
