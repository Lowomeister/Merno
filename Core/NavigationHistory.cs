// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>История переходов одного окна. Хранит только имена разделов.</summary>
internal sealed class NavigationHistory
{
    private const int Capacity = 30;
    private readonly List<string> _back = new();
    private readonly List<string> _forward = new();

    internal bool CanGoBack => _back.Count != 0;
    internal bool CanGoForward => _forward.Count != 0;

    internal void Leave(string current)
    {
        Push(_back, current);
        _forward.Clear();
    }

    internal string? Back(string? current) => Move(_back, _forward, current);
    internal string? Forward(string? current) => Move(_forward, _back, current);

    private static string? Move(List<string> source, List<string> destination, string? current)
    {
        if (source.Count == 0) return null;
        var target = source[^1];
        source.RemoveAt(source.Count - 1);
        if (current != null) Push(destination, current);
        return target;
    }

    private static void Push(List<string> stack, string name)
    {
        if (stack.Count == Capacity) stack.RemoveAt(0);
        stack.Add(name);
    }
}
