// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

namespace Merno.Core;

public enum RestorePointOperation
{
    Tweaks,
    DriverRemove,
    DriverUpdate,
    WindowsUpdate,
    IrreversibleBuiltinRemove,
    RegularAppAction,
    DiskClean,
    StartupChange,
    ContextMenuChange,
    TransferImport,
    ForcedUninstall
}

/// <summary>
/// Unified policy deciding which operations require a Windows System Restore Point.
/// </summary>
public static class RestorePointPolicy
{
    public const string ConfirmNotice = "Сначала Merno создаст точку восстановления Windows — обычно 20–60 секунд.";
    public const string ProgressStepText = "Создаю точку восстановления…";
    public const string FailedAskText = "Не удалось создать точку восстановления Windows. Продолжить без неё?";

    public static bool ShouldCreate(RestorePointOperation operation, IEnumerable<Tweak>? tweaks = null) => operation switch
    {
        RestorePointOperation.Tweaks => tweaks != null && tweaks.Any(t => t.Risk >= 1 || !t.CanRevert),
        RestorePointOperation.DriverRemove => true,
        RestorePointOperation.DriverUpdate => true,
        RestorePointOperation.IrreversibleBuiltinRemove => true,
        RestorePointOperation.TransferImport => true,
        RestorePointOperation.ForcedUninstall => true,
        RestorePointOperation.WindowsUpdate => false,
        RestorePointOperation.RegularAppAction => false,
        RestorePointOperation.DiskClean => false,
        RestorePointOperation.StartupChange => false,
        RestorePointOperation.ContextMenuChange => false,
        _ => false
    };
}
