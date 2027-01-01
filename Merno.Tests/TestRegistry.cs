// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Merno.Tests;

// RegOverridePredefKey действует на весь процесс. На время тестов с подменой HKCU
// другие коллекции не должны видеть временный реестр.
[CollectionDefinition("Private user registry", DisableParallelization = true)]
public sealed class RegistryCollection { }

internal sealed class TestRegistry : IDisposable
{
    private static readonly IntPtr CurrentUser = new(unchecked((int)0x80000001));
    private readonly string _path = Path.Combine(AppContext.BaseDirectory, $"registry-{Guid.NewGuid():N}.hiv");
    private readonly SafeRegistryHandle _hive;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegLoadAppKeyW(string file, out SafeRegistryHandle handle, uint access, uint flags, uint reserved);

    [DllImport("advapi32.dll")]
    private static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);

    internal TestRegistry()
    {
        const uint readWrite = 0x2001F, privateHive = 1;
        int error = RegLoadAppKeyW(_path, out _hive, readWrite, privateHive, 0);
        if (error != 0) throw new Win32Exception(error);
        error = RegOverridePredefKey(CurrentUser, _hive.DangerousGetHandle());
        if (error != 0)
        {
            _hive.Dispose();
            throw new Win32Exception(error);
        }
    }

    public void Dispose()
    {
        int error = RegOverridePredefKey(CurrentUser, IntPtr.Zero);
        _hive.Dispose();
        if (error != 0) throw new Win32Exception(error);
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, Path.GetFileName(_path) + "*"))
            File.Delete(file);
    }
}
