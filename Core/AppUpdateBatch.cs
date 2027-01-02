// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

namespace Merno.Core;

internal enum QState { Wait, Now, Done, Fail, Stopped, Skipped, Cancelled, Verifying, Unverified, InstallerWaitCancelled }

/// <summary>Общие ключи очереди и правило подтверждения для обновлений программ.</summary>
internal static class AppUpdateBatch
{
    internal static string QueueKey(IEnumerable<Apps.WingetUpdate> items) =>
        "apps:upgrades:" + string.Join(",", items.Select(u => u.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));

    internal static bool RequiresConfirmation(int count, bool deferred) => count > 1 || deferred;
}
