// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Diagnostics;
using System.Security.Principal;
using Merno.Core;

namespace Merno.Tests;

public class SingleInstanceTests
{
    [Theory]
    [InlineData("--updated 123", 123)]
    [InlineData("--UPDATED 55", 55)]
    [InlineData("--updated", 0)]
    [InlineData("--updated abc", 0)]
    [InlineData("--updated 0", 0)]
    [InlineData("--updated -5", 0)]
    public void UpdatedPidIsParsedOnlyFromValidArgument(string command, int expected)
    {
        var args = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected, SingleInstance.UpdatedPid(args));
    }

    [Fact]
    public void ActiveNameIsGlobalScopedPerUserAndSession()
    {
        var sid = WindowsIdentity.GetCurrent().User;
        int session = Process.GetCurrentProcess().SessionId;

        string name = SingleInstance.ActiveName;

        Assert.StartsWith(@"Global\Merno.SingleInstance.", name);
        Assert.Contains(sid.Value, name);
        Assert.EndsWith("." + session.ToString(), name);
        Assert.StartsWith(@"Local\", SingleInstance.LocalName);
        Assert.NotEqual(SingleInstance.LocalName, name);
    }
}
