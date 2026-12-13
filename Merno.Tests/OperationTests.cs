// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

[Collection("System operation")]
public class OperationTests
{
    [Fact]
    public void CleanupAndUpdateCannotAcquireSameLease()
    {
        using (var first = SystemOperation.TryEnter())
        {
            Assert.NotNull(first);
            Assert.Null(SystemOperation.TryEnter());
        }
        using var next = SystemOperation.TryEnter();
        Assert.NotNull(next);
    }

    [Fact]
    public void NestedCoreOperationsCanEnterButOtherWorkCannot()
    {
        using (var outer = SystemOperation.Enter())
        {
            Assert.NotNull(outer);
            using (var inner = SystemOperation.Enter()) Assert.NotNull(inner);
            Assert.Null(SystemOperation.TryEnter());
        }
        using var next = SystemOperation.Enter();
        Assert.NotNull(next);
    }

    [Fact]
    public void ProgramInstallAndRemovalAreRefusedWhileWindowsUpdateRuns()
    {
        using var lease = SystemOperation.TryEnter();
        Assert.NotNull(lease);

        Assert.Equal(SystemOperation.BusyMessage, Apps.Install(null).Message);
        Assert.Equal(SystemOperation.BusyMessage, Apps.Uninstall(null).Message);
        Assert.Equal(SystemOperation.BusyMessage, Uninstall.Remove(new InstalledApp { Name = "test" }).Error);
        Assert.Equal(SystemOperation.BusyMessage, Drivers.Remove(new DriverInfo { Inf = "oem1.inf", Device = "test" }));
        Assert.False(Apps.Upgrade(null));
    }

    [Fact]
    public void WindowsDriverIsNeverRemoved()
    {
        Assert.Contains("Windows", Drivers.Remove(new DriverInfo { Inf = "acpi.inf" }));
        Assert.False(string.IsNullOrWhiteSpace(Drivers.Remove(null)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void UninstallCannotClaimSuccessForPresentOrUnknownState(bool? present) => Assert.False(Uninstall.ConfirmRemoval(present).Ok);

    [Fact]
    public void PresetsExcludeIrreversibleAndHighestRiskActions()
    {
        foreach (var name in new[] { "gaming", "minimal", "recommended" })
        {
            var catalog = Catalog.All();
            foreach (var id in Catalog.Preset(name, catalog)) Assert.Contains(catalog, t => t.Id == id && t.CanRevert && t.Risk < 2);
        }
        Assert.True(Uninstall.ConfirmRemoval(false).Ok);
    }
}
