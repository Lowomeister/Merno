// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using Merno.Core;

namespace Merno.Tests;

/// <summary>
/// Лимит скорости не должен стирать чужие политики «Оптимизации доставки»: перед первой записью
/// сохраняем прежние значения, при снятии возвращаем их, при частичной записи откатываемся.
/// </summary>
public class NetLimitTests
{
    const string Fg = "DOMaxForegroundDownloadBandwidth";
    const string Bg = "DOMaxBackgroundDownloadBandwidth";
    const string Old = "DOMaxDownloadBandwidth";

    static NetLimit.SavedValue Value(string name, long n) => new() { Name = name, Exists = true, Kind = "DWord", N = n };

    static bool Apply(int mbps, NetLimit.State state, Dictionary<string, NetLimit.SavedValue> key,
        Action save = null, Action<NetLimit.SavedValue> write = null)
        => NetLimit.ApplyValues(mbps, state,
            name => key.TryGetValue(name, out var v) ? v : null,
            write ?? (v => key[v.Name] = v),
            name => key.Remove(name),
            save ?? (() => { }), out _);

    [Fact]
    public void ForeignPolicyIsRestoredWhenLimitIsRemoved()
    {
        var key = new Dictionary<string, NetLimit.SavedValue> { [Fg] = Value(Fg, 777), [Old] = Value(Old, 888) };
        var state = new NetLimit.State();
        int saves = 0;

        Assert.True(Apply(10, state, key, () => saves++));
        Assert.True(state.ByMerno);
        Assert.Equal(2, state.Values.Count);
        Assert.Equal(1250, key[Fg].N);
        Assert.Equal(1250, key[Bg].N);
        Assert.Equal(1, saves);

        Assert.True(Apply(0, state, key));
        Assert.False(state.ByMerno);
        Assert.Equal(777, key[Fg].N);
        Assert.Equal(888, key[Old].N);
        Assert.False(key.ContainsKey(Bg));   // этого значения до Merno не было — его и не должно остаться
    }

    [Fact]
    public void ZeroLimitWithoutMernoPolicyDoesNotTouchAnything()
    {
        var key = new Dictionary<string, NetLimit.SavedValue> { [Fg] = Value(Fg, 777) };
        var state = new NetLimit.State();

        Assert.True(Apply(0, state, key));
        Assert.False(state.ByMerno);
        Assert.Single(key);
        Assert.Equal(777, key[Fg].N);
    }

    [Fact]
    public void RepeatedApplyKeepsTheOldestSavedValues()
    {
        var key = new Dictionary<string, NetLimit.SavedValue> { [Fg] = Value(Fg, 777) };
        var state = new NetLimit.State();

        Assert.True(Apply(10, state, key));
        Assert.True(Apply(25, state, key));

        Assert.Equal(777, state.Values.Single().N);
        Assert.Equal(3125, key[Fg].N);

        Assert.True(Apply(0, state, key));
        Assert.Equal(777, key[Fg].N);
    }

    [Fact]
    public void PartialWriteIsRolledBack()
    {
        var key = new Dictionary<string, NetLimit.SavedValue> { [Fg] = Value(Fg, 777) };
        var state = new NetLimit.State();
        int writes = 0;

        bool ok = Apply(10, state, key, write: v =>
        {
            if (++writes == 2) throw new IOException("вторая запись не удалась");
            key[v.Name] = v;
        });

        Assert.False(ok);
        Assert.False(state.ByMerno);
        Assert.Equal(777, key[Fg].N);
        Assert.False(key.ContainsKey(Bg));
        Assert.Empty(state.Values);
    }

    [Fact]
    public void FailedStateSavePreventsRegistryChanges()
    {
        var key = new Dictionary<string, NetLimit.SavedValue>();
        var state = new NetLimit.State();

        bool ok = Apply(10, state, key, save: () => throw new IOException("нет места"));

        Assert.False(ok);
        Assert.False(state.ByMerno);
        Assert.Empty(key);
    }

    [Fact]
    public void OldVersionFlagWithoutStateDeletesOnlyMernoValues()
    {
        // до появления netlimit.json флаг хранился только в настройках: значений Merno три, чужих не было
        var key = new Dictionary<string, NetLimit.SavedValue>();
        var state = new NetLimit.State { ByMerno = true };
        key[Fg] = Value(Fg, 1250); key[Bg] = Value(Bg, 1250); key[Old] = Value(Old, 1250);

        Assert.True(Apply(0, state, key));
        Assert.False(state.ByMerno);
        Assert.Empty(key);
    }

    [Fact]
    public void OldVersionValuesAreRecognizedAsMerno()
    {
        var key = new Dictionary<string, NetLimit.SavedValue> { [Fg] = Value(Fg, 1250), [Bg] = Value(Bg, 1250), [Old] = Value(Old, 1250) };
        NetLimit.SavedValue Read(string name) => key.TryGetValue(name, out var v) ? v : null;

        Assert.True(NetLimit.LooksLikeMernoValues(10, Read));
        key[Bg] = Value(Bg, 777);
        Assert.False(NetLimit.LooksLikeMernoValues(10, Read));
        key.Remove(Bg);
        Assert.False(NetLimit.LooksLikeMernoValues(10, Read));
    }

    [Fact]
    public void StateFileRoundTripsAndIsReadableAfterRestart()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-netlimit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "netlimit.json");
            var state = new NetLimit.State { ByMerno = true, Values = { Value(Fg, 777) } };
            Assert.True(NetLimit.SaveState(file, state));

            var loaded = NetLimit.LoadState(file);
            Assert.True(loaded.ByMerno);
            Assert.Equal(777, loaded.Values.Single().N);
            Assert.Equal(Fg, loaded.Values.Single().Name);
        }
        finally { SafeFs.DeleteTree(root, SafeFs.RootFinal(root), true); }
    }

    [Fact]
    public void BrokenStateFileMeansNobodyOwnsThePolicy()
    {
        string root = Path.Combine(Path.GetTempPath(), "merno-netlimit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "netlimit.json");
            File.WriteAllText(file, "{not json");
            var loaded = NetLimit.LoadState(file);
            Assert.False(loaded.ByMerno);
            Assert.Empty(loaded.Values);
        }
        finally { SafeFs.DeleteTree(root, SafeFs.RootFinal(root), true); }
    }
}
