// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using Merno.Core;

namespace Merno.Tests;

public class SoundMenuTrayFixTests
{
    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)] // disabled
    [InlineData(4, false)] // not present
    [InlineData(8, false)] // unplugged
    public void IsActiveEndpoint_ExcludesDisabledNotPresentAndUnplugged(int state, bool expected)
    {
        var ep = new AudioEndpoint { Id = "ep1", State = state, Capture = false };
        Assert.Equal(expected, Sound.IsActiveEndpoint(ep));
    }

    [Fact]
    public void OutputsOn_ExcludesUnpluggedAndNotPresentAndCaptureEndpoints()
    {
        var devices = new List<SoundDevice>
        {
            new()
            {
                Name = "Realtek",
                Instance = "HDAUDIO\\REALTEK",
                Present = true,
                Endpoints = new()
                {
                    new() { Id = "spk", Capture = false, State = 1 }, // active output
                    new() { Id = "mic", Capture = true, State = 1 },  // active capture (not output)
                    new() { Id = "old", Capture = false, State = 4 }  // not present
                }
            },
            new()
            {
                Name = "Monitor HDMI",
                Instance = "HDAUDIO\\HDMI",
                Present = true,
                Endpoints = new()
                {
                    new() { Id = "hdmi", Capture = false, State = 8 } // unplugged
                }
            }
        };

        Assert.Equal(1, Sound.OutputsOn(devices));
    }

    [Fact]
    public void EnabledCount_DoesNotCountDeviceWithOnlyUnpluggedEndpoints()
    {
        var devices = new List<SoundDevice>
        {
            new()
            {
                Name = "Speakers",
                Instance = "DEV1",
                Present = true,
                Disabled = false,
                Endpoints = new() { new() { Id = "spk", State = 1 } }
            },
            new()
            {
                Name = "Unplugged Monitor",
                Instance = "DEV2",
                Present = true,
                Disabled = false,
                Endpoints = new() { new() { Id = "hdmi", State = 8 } }
            },
            new()
            {
                Name = "Legacy PnP Only",
                Instance = "DEV3",
                Present = true,
                Disabled = false,
                Endpoints = new()
            }
        };

        Assert.Equal(2, Sound.EnabledCount(devices));
    }

    [Fact]
    public void Refresh_UpdatesDeviceAndEndpointsInPlace()
    {
        var target = new SoundDevice
        {
            Name = "Headset",
            Instance = "USB\\HEADSET",
            Disabled = false,
            Status = "OK",
            Endpoints = new() { new() { Id = "ep1", State = 1 } }
        };
        var fresh = new SoundDevice
        {
            Name = "Headset",
            Instance = "USB\\HEADSET",
            Disabled = true,
            PnpDisabled = false,
            Pending = true,
            Status = "Disabled",
            Endpoints = new() { new() { Id = "ep1", State = 2 } }
        };

        Sound.Refresh(target, fresh);

        Assert.True(target.Disabled);
        Assert.True(target.Pending);
        Assert.Equal("Disabled", target.Status);
        Assert.Single(target.Endpoints);
        Assert.True(target.Endpoints[0].Off);
    }

    [Fact]
    public void ShellMenuSetHiddenCore_ReturnsSuccessTupleWhenNoErrors()
    {
        var item = new MenuItemInfo { Name = "EmptyTestItem" };
        bool remembered = false;
        var (ok, err) = ShellMenu.SetHiddenCore(item, true, (_, _) => (0, null), (_, _) => remembered = true);

        Assert.True(ok);
        Assert.Null(err);
        Assert.True(item.Hidden);
        Assert.True(remembered);
    }

    [Fact]
    public void ShellMenuSetHiddenCore_ReturnsErrorTupleWhenRegistryWriteFails()
    {
        var item = new MenuItemInfo { Name = "ProtectedItem" };
        var (ok, err) = ShellMenu.SetHiddenCore(item, true, (_, _) => (1, "Access denied"), (_, _) => { });

        Assert.False(ok);
        Assert.NotNull(err);
        Assert.Contains("изменён не полностью", err);
        Assert.DoesNotContain("Access denied", err);
    }

    [Fact]
    public void AutostartSyncFrom_FlagsUnsafeTaskInNonAdminModeWithoutDisabling()
    {
        bool disableCalled = false;
        bool hardenCalled = false;

        var (enabled, unsafeTask) = Autostart.SyncFrom(
            @"C:\Users\Test\Downloads\Merno.exe",
            trustedInstall: true,
            isPrivileged: false,
            () => { disableCalled = true; return true; },
            () => { hardenCalled = true; });

        Assert.False(enabled);
        Assert.True(unsafeTask);
        Assert.False(disableCalled);
        Assert.False(hardenCalled);
    }

    [Fact]
    public void AutostartSyncFrom_DisablesUnsafeTaskInAdminMode()
    {
        bool disableCalled = false;

        var (enabled, unsafeTask) = Autostart.SyncFrom(
            @"C:\Users\Test\Downloads\Merno.exe",
            trustedInstall: true,
            isPrivileged: true,
            () => { disableCalled = true; return true; },
            () => { });

        Assert.False(enabled);
        Assert.False(unsafeTask);
        Assert.True(disableCalled);
    }

    [Fact]
    public void AutostartSyncFrom_HardensTrustedTaskInAdminMode()
    {
        bool hardenCalled = false;

        var (enabled, unsafeTask) = Autostart.SyncFrom(
            Autostart.InstalledExe,
            trustedInstall: true,
            isPrivileged: true,
            () => false,
            () => { hardenCalled = true; });

        Assert.True(enabled);
        Assert.False(unsafeTask);
        Assert.True(hardenCalled);
    }
}
