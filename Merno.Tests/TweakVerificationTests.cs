// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Твик с Do не должен попадать в отчёт и копии как применённый, если Windows осталась в прежнем состоянии.
/// </summary>
public class TweakVerificationTests
{
    [Fact]
    public void TweakThatChangedNothingThrows()
    {
        var tweak = new Tweak
        {
            Id = "test-noop-" + Guid.NewGuid().ToString("N"),
            Name = "Ничего не делает",
            Do = _ => { },
            Test = _ => false
        };

        string file = Path.Combine(Path.GetTempPath(), "merno-tweak-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (Backup.SessionAt(file))
            {
                var error = Assert.Throws<IOException>(() => tweak.Apply(new Ctx()));
                Assert.Contains("не применилась", error.Message);
            }
        }
        finally { try { File.Delete(file); } catch { } }
    }

    [Fact]
    public void DoFirstStopsBeforeRegistryWrite()
    {
        string path = @"Software\Merno\Tests\DoFirst-" + Guid.NewGuid().ToString("N");
        var tweak = new Tweak
        {
            Id = "test-dofirst-" + Guid.NewGuid().ToString("N"),
            Name = "Сначала проверка",
            DoFirst = true,
            Do = _ => throw new IOException("UEFI-lock"),
            Test = _ => false,
            Reg = { new RegOp("HKCU", path, "X", 1) }
        };

        string file = Path.Combine(Path.GetTempPath(), "merno-tweak-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (Backup.SessionAt(file)) Assert.Throws<IOException>(() => tweak.Apply(new Ctx()));
            Assert.Null(Reg.Get("HKCU", path, "X"));
        }
        finally
        {
            try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(path, false); } catch { }
            try { File.Delete(file); } catch { }
        }
    }

    [Fact]
    public void TweakThatChangedStateIsApplied()
    {
        bool done = false;
        var tweak = new Tweak
        {
            Id = "test-ok-" + Guid.NewGuid().ToString("N"),
            Name = "Меняет состояние",
            Do = _ => done = true,
            Test = _ => done
        };

        string file = Path.Combine(Path.GetTempPath(), "merno-tweak-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (Backup.SessionAt(file)) tweak.Apply(new Ctx());
            Assert.True(done);
        }
        finally { try { File.Delete(file); } catch { } }
    }
}
