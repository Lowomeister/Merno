// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using Merno.Core;

namespace Merno;

/// <summary>
/// Single-shot startup self-elevation for Merno (app.manifest stays asInvoker so --helper can run unelevated)
/// and target executable resolution for restarts.
/// </summary>
internal static class StartupElevation
{
    private const int ErrorCancelled = 1223;
    internal const string ElevateAttemptArg = "--elevate-attempt";

    /// <summary>Returns true when this process was already launched via a self-elevation attempt.</summary>
    internal static bool HasElevateAttempt(IEnumerable<string>? args) =>
        args != null && args.Any(a => string.Equals(a, ElevateAttemptArg, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns the trusted root native Merno.exe launcher, or null if not running from a trusted installation.</summary>
    internal static string? TryGetTrustedLauncher() =>
        TryGetTrustedLauncher(Autostart.InstalledExe, ProtectedCode.IsTrustedInstalledFile);

    internal static string? TryGetTrustedLauncher(string installedExe, Func<string?, bool> isTrusted) =>
        !string.IsNullOrEmpty(installedExe) && isTrusted(installedExe) ? installedExe : null;

    /// <summary>Returns the executable to launch on self-elevation or restart.</summary>
    internal static string? TryGetTarget()
    {
        string? self = Environment.ProcessPath;
        return ChooseTarget(self, TryGetTrustedLauncher(), Updater.CanSelfUpdate(self), File.Exists);
    }

    /// <summary>
    /// Installed payload in versions\ launches through the trusted root native Merno.exe launcher;
    /// standalone/dev builds launch themselves so an older installed copy never hijacks them.
    /// </summary>
    internal static string? ChooseTarget(string? currentExe, string? trustedLauncher, bool currentIsInstalledPayload, Func<string, bool> fileExists)
    {
        bool usableCurrent = !string.IsNullOrWhiteSpace(currentExe) &&
            currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && fileExists(currentExe);
        if (usableCurrent && !currentIsInstalledPayload) return currentExe;
        if (!string.IsNullOrWhiteSpace(trustedLauncher)) return trustedLauncher;
        return usableCurrent ? currentExe : null;
    }

    /// <summary>Builds a Win32 argument string from Environment.GetCommandLineArgs() (skipping argv[0]).</summary>
    internal static string BuildArgumentsFromCommandLine(string[]? commandLineArgs, bool appendAttemptFlag = true)
    {
        var forwarded = commandLineArgs is { Length: > 1 }
            ? commandLineArgs.Skip(1)
            : Enumerable.Empty<string>();
        return BuildArguments(forwarded, appendAttemptFlag);
    }

    /// <summary>Builds a Win32-escaped argument string preserving original CLI flags and appending the loop-guard flag.</summary>
    internal static string BuildArguments(IEnumerable<string>? args, bool appendAttemptFlag = true)
    {
        var list = new List<string>();
        bool hasAttempt = false;
        if (args != null)
        {
            foreach (var raw in args)
            {
                if (raw == null) continue;
                if (string.Equals(raw, ElevateAttemptArg, StringComparison.OrdinalIgnoreCase))
                {
                    hasAttempt = true;
                    if (!appendAttemptFlag) continue;
                }
                list.Add(QuoteWin32Arg(raw));
            }
        }
        if (appendAttemptFlag && !hasAttempt)
            list.Add(ElevateAttemptArg);
        return string.Join(" ", list);
    }

    /// <summary>Escapes a single argument according to Win32 CommandLineToArgvW rules.</summary>
    internal static string QuoteWin32Arg(string arg)
    {
        if (arg.Length == 0) return "\"\"";
        bool needsQuotes = arg.Any(c => c is ' ' or '\t' or '\n' or '\v' or '"');
        if (!needsQuotes) return arg;

        var sb = new StringBuilder(arg.Length + 4);
        sb.Append('"');
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }
        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// Attempts a single UAC self-elevation with original CLI arguments preserved.
    /// Shows a clear message (except under --tray) on cancellation, failure, or loop prevention.
    /// </summary>
    internal static void ElevateOrNotify(string[] rawArgs, bool startInTray)
    {
        if (HasElevateAttempt(rawArgs))
        {
            if (!startInTray)
                MessageBox.Show(
                    "Для работы Merno нужны права администратора. Не удалось запустить программу с повышенными правами — попробуйте запустить её от имени администратора вручную.",
                    "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string? target = TryGetTarget();
        if (target == null)
        {
            if (!startInTray)
                MessageBox.Show(
                    "Не удалось определить исполняемый файл Merno для запуска с правами администратора.",
                    "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo(target)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = BuildArgumentsFromCommandLine(rawArgs, appendAttemptFlag: true)
            };
            using var proc = Process.Start(psi);
            if (proc == null && !startInTray)
            {
                MessageBox.Show(
                    "Не удалось запустить Merno с правами администратора. Попробуйте запустить программу от имени администратора вручную.",
                    "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            if (!startInTray)
                MessageBox.Show(
                    "Для работы Merno нужны права администратора. Запуск отменён.",
                    "Merno", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch
        {
            if (!startInTray)
                MessageBox.Show(
                    "Не удалось запустить Merno с правами администратора. Попробуйте запустить программу от имени администратора вручную.",
                    "Merno", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
