// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// При выключенном UAC токен Проводника повышен (ошибка 740). Ссылки, файлы и папки тогда открываются
/// текущим административным токеном, а чужой exe — нет.
/// </summary>
public class UnelevatedTests
{
    [Theory]
    [InlineData(false, false, Unelevated.ErrorElevationRequired, true)]
    [InlineData(false, false, -1, false)]
    [InlineData(true, true, Unelevated.ErrorElevationRequired, true)]
    [InlineData(true, false, Unelevated.ErrorElevationRequired, false)]
    [InlineData(true, true, 5, false)]
    public void FallbackOnlyForElevatedShell(bool isExe, bool trustedExe, int error, bool expected) =>
        Assert.Equal(expected, Unelevated.ShouldFallbackForOpen(isExe, trustedExe, error));
}
