// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

/// <summary>
/// Одна долгая операция, которая меняет установленные программы или Windows (WU, DISM, winget, MSI).
/// Второй такой операции вход запрещён: MSI отвечает 1618 «другая установка уже идёт», а WU и очистка кэша
/// мешают друг другу. Вложенные вызовы внутри одной операции разрешены (Enter): например, Apps.Uninstall
/// переходит в Uninstall.Remove.
/// </summary>
internal static class SystemOperation
{
    internal const string BusyMessage = "Сейчас Merno устанавливает обновления Windows или драйверы. Дождись окончания и попробуй снова.";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    [ThreadStatic] private static int _depth;

    private static int _finishing;
    internal static bool InstallerFinishing => Volatile.Read(ref _finishing) > 0;
    /// <summary>Занять без повторного входа: null — уже идёт другая операция.</summary>
    internal static IDisposable? TryEnter() => !InstallerFinishing && Gate.Wait(0) ? new Lease() : null;

    // Тайм-аут ожидания не завершает установку. Пока PowerShell выходит на границе
    // пакетов, удерживаем процесс и не допускаем конкурирующую операцию.
    internal static async Task FinishInstallerAsync(System.Diagnostics.Process installer)
    {
        Interlocked.Increment(ref _finishing);
        try { await installer.WaitForExitAsync().ConfigureAwait(false); }
        catch (Exception ex) { Log.Warn($"Ожидание установщика: {ex.GetType().Name}"); }
        finally
        {
            installer.Dispose();
            Interlocked.Decrement(ref _finishing);
        }
    }

    /// <summary>Занять с повторным входом внутри той же операции. null — уже идёт другая операция.</summary>
    internal static IDisposable? Enter()
    {
        if (_depth > 0) { _depth++; return new NestedLease(); }
        var lease = TryEnter();
        if (lease != null) _depth = 1;
        return lease;
    }

    private sealed class Lease : IDisposable
    {
        private int released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            _depth = 0;
            Gate.Release();
        }
    }

    private sealed class NestedLease : IDisposable
    {
        private int released;
        public void Dispose() { if (Interlocked.Exchange(ref released, 1) == 0) _depth--; }
    }
}
