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

public enum RestorePointChoice
{
    CreateAndContinue,
    SkipAndContinue,
    Cancel
}

public readonly record struct RestorePointDecision(bool Proceed, bool CreateRestorePoint);

/// <summary>
/// Unified policy deciding which operations recommend a Windows System Restore Point
/// and how user choice resolves into execution decisions.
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

    /// <summary>Pure decision helper: resolves whether to proceed and whether to create a restore point.</summary>
    public static RestorePointDecision ResolveChoice(bool policyRecommends, RestorePointChoice? userChoice)
    {
        if (!policyRecommends)
            return new RestorePointDecision(Proceed: true, CreateRestorePoint: false);

        return userChoice switch
        {
            RestorePointChoice.CreateAndContinue => new RestorePointDecision(Proceed: true, CreateRestorePoint: true),
            RestorePointChoice.SkipAndContinue => new RestorePointDecision(Proceed: true, CreateRestorePoint: false),
            _ => new RestorePointDecision(Proceed: false, CreateRestorePoint: false)
        };
    }

    /// <summary>Builds a concrete failure prompt mentioning the root cause when available.</summary>
    public static string BuildFailurePrompt(string? reason)
    {
        string clean = (reason ?? "").Trim();
        return clean.Length > 0
            ? $"Не удалось создать точку восстановления Windows.\n\nПричина: {clean}\n\nПродолжить без точки восстановления?"
            : FailedAskText;
    }
}
