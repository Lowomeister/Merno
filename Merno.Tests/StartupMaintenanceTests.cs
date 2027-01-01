// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;
using Microsoft.Win32;

namespace Merno.Tests;

/// <summary>Автозагрузка не должна писать «Готово», когда Windows не подтвердила изменение.</summary>
[Collection("Private user registry")]
public class StartupMaintenanceTests
{
    [Fact]
    public void MissingScheduledTaskIsNotReportedAsChanged()
    {
        var item = new StartupItem
        {
            Name = "Merno test missing task",
            Kind = StartKind.Task,
            TaskPath = @"\Merno-Tests-" + Guid.NewGuid().ToString("N"),
            Enabled = false
        };

        Assert.False(Startup.SetEnabled(item, true));
        Assert.False(item.Enabled);
    }

    [Fact]
    public void MissingScheduledTaskIsNotReportedAsRemoved()
    {
        var item = new StartupItem
        {
            Name = "Merno test missing task",
            Kind = StartKind.Task,
            TaskPath = @"\Merno-Tests-" + Guid.NewGuid().ToString("N"),
            Removable = true
        };

        Assert.False(Startup.Remove(item));
    }

    [Fact]
    public void RegistryRunEntryIsChangedAndVerified()
    {
        using var registry = new TestRegistry();
        string rootPath = @"Software\Merno\Tests\Startup-" + Guid.NewGuid().ToString("N");
        string runKey = rootPath + @"\Run";
        string approved = rootPath + @"\StartupApproved\Run";
        string backupFile = Path.Combine(Path.GetTempPath(), "merno-startup-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(runKey))
                k.SetValue("TestApp", "\"C:\\Windows\\notepad.exe\"", RegistryValueKind.String);
            var item = new StartupItem
            {
                Name = "TestApp", Kind = StartKind.Registry, Hive = "HKCU",
                RunKey = runKey, ApprovedPath = approved, Removable = true, Enabled = true
            };

            using (Backup.SessionAt(backupFile))
            {
                Assert.True(Startup.SetEnabled(item, false));
                Assert.False(item.Enabled);

                Assert.True(Startup.SetEnabled(item, true));
                Assert.True(item.Enabled);
            }

            Assert.True(Startup.Remove(item));
            Assert.False(Reg.Has("HKCU", runKey, "TestApp"));
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(rootPath, false); } catch { }
            try { File.Delete(backupFile); } catch { }
        }
    }

    [Fact]
    public void MissingRegistryValueIsAlreadyRemoved()
    {
        var item = new StartupItem
        {
            Name = "No such value", Kind = StartKind.Registry, Hive = "HKCU",
            RunKey = @"Software\Merno\Tests\NoSuchKey-" + Guid.NewGuid().ToString("N"),
            ApprovedPath = @"Software\Merno\Tests\NoSuchKey", Removable = true
        };

        Assert.True(Startup.Remove(item));   // значения нет — цель уже достигнута, строку можно убрать
    }

    [Fact]
    public void StoreEntryWithMissingKeyIsNotReportedAsChanged()
    {
        var item = new StartupItem
        {
            Name = "Store test", Kind = StartKind.Store,
            TaskPath = @"Software\Merno\Tests\NoSuchStoreKey-" + Guid.NewGuid().ToString("N"),
            Enabled = true
        };

        Assert.False(Startup.SetEnabled(item, false));
        Assert.True(item.Enabled);
    }

    [Fact]
    public void StoreStartupStateIsRestoredByRollback()
    {
        using var registry = new TestRegistry();
        string pkg = "Merno.Tests_" + Guid.NewGuid().ToString("N");
        string taskPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\" + pkg + @"\StartupTask";
        string backupFile = Path.Combine(Path.GetTempPath(), "merno-store-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(taskPath))
                k.SetValue("State", 2, RegistryValueKind.DWord);
            var item = new StartupItem { Name = "StartupTask", Kind = StartKind.Store, TaskPath = taskPath, Enabled = true };

            using (Backup.SessionAt(backupFile))
                Assert.True(Startup.SetEnabled(item, false));

            using (var key = Registry.CurrentUser.OpenSubKey(taskPath)) Assert.Equal(1, (int)key.GetValue("State"));
            Backup.Rollback(backupFile);
            using (var key = Registry.CurrentUser.OpenSubKey(taskPath)) Assert.Equal(2, (int)key.GetValue("State"));
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\" + pkg, false); } catch { }
            try { File.Delete(backupFile); } catch { }
        }
    }

    [Fact]
    public void RemovedRunEntryIsRestoredByRollback()
    {
        using var registry = new TestRegistry();
        const string runKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        string valueName = "MernoTest" + Guid.NewGuid().ToString("N");
        string backupFile = Path.Combine(Path.GetTempPath(), "merno-run-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(runKey))
                k.SetValue(valueName, "\"C:\\Windows\\notepad.exe\"", RegistryValueKind.String);
            var item = new StartupItem
            {
                Name = valueName, Kind = StartKind.Registry, Hive = "HKCU",
                RunKey = runKey, ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", Removable = true
            };

            using (Backup.SessionAt(backupFile))
                Assert.True(Startup.Remove(item));
            Assert.False(Reg.Has("HKCU", runKey, valueName));

            Backup.Rollback(backupFile);
            Assert.True(Reg.Has("HKCU", runKey, valueName));
        }
        finally
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(runKey, true); k?.DeleteValue(valueName, false); } catch { }
            try { File.Delete(backupFile); } catch { }
        }
    }
}
