// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Merno.Core;

public enum StartupSignatureStatus
{
    Unknown,
    Checking,
    Valid,
    Invalid,
    Unsigned,
    Missing,
    NotApplicable
}

public sealed record StartupSignatureInfo(
    StartupSignatureStatus Status,
    string? Publisher,
    string? SignerName);

/// <summary>
/// Autoruns-style inspection helpers for Startup entries: command-line executable parsing,
/// missing-target detection without false positives, Microsoft vs third-party filtering,
/// and cached Authenticode signature / publisher verification.
/// </summary>
public static class StartupInspector
{
    private static readonly Regex EnvVarRegex = new(@"%([^%\r\n]+)%", RegexOptions.Compiled);
    private static readonly Regex UnquotedExeRegex = new(
        @"^([A-Za-z]:\\[^""<>|?*\r\n]+?\.(?:exe|com|bat|cmd|ps1|vbs|js|msc|cpl|scr|lnk))(?=[""\s,]|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AbsoluteArgPathRegex = new(
        @"(?:""([A-Za-z]:\\[^""<>|?*\r\n]+?\.(?:exe|dll|ocx|cpl|scr|ps1|vbs|js|bat|cmd|hta|lnk))""|([A-Za-z]:\\[^""\s,<>|?*\r\n]+?\.(?:exe|dll|ocx|cpl|scr|ps1|vbs|js|bat|cmd|hta|lnk)))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> HostWrappers = new(StringComparer.OrdinalIgnoreCase)
    {
        "rundll32.exe", "cmd.exe", "powershell.exe", "pwsh.exe",
        "wscript.exe", "cscript.exe", "conhost.exe", "mshta.exe",
        "regsvr32.exe", "explorer.exe"
    };

    /// <summary>Host wrappers whose explicit local absolute argument path can safely be validated.</summary>
    private static readonly HashSet<string> StrictArgHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "rundll32.exe", "regsvr32.exe", "mshta.exe", "wscript.exe", "cscript.exe"
    };

    private static readonly ConcurrentDictionary<string, StartupSignatureInfo> SignatureCache = new(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> BuildDefaultEnvMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["LOCALAPPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ["APPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ["TEMP"] = ProcessEnvironment.UserTemp.TrimEnd('\\'),
            ["TMP"] = ProcessEnvironment.UserTemp.TrimEnd('\\'),
            ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["windir"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["SystemDrive"] = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "",
            ["ProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ["ProgramW6432"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            ["ProgramFiles(x86)"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            ["CommonProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            ["CommonProgramFiles(x86)"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            ["ProgramData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };
        foreach (var name in new[] { "PUBLIC", "ALLUSERSPROFILE", "HOMEDRIVE", "HOMEPATH", "ONEDRIVE", "ComSpec" })
        {
            var val = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(val)) map[name] = val;
        }
        return map;
    }

    private static readonly Lazy<Dictionary<string, string>> DefaultEnv = new(BuildDefaultEnvMap);

    /// <summary>Clears the in-memory Authenticode signature cache (e.g. on manual refresh).</summary>
    public static void ClearCache() => SignatureCache.Clear();

    /// <summary>Expands known environment variables in text. Unknown variables are kept intact.</summary>
    internal static string ExpandKnownEnv(string text, Func<string, string?>? envLookup = null)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('%')) return text;
        return EnvVarRegex.Replace(text, m =>
        {
            string key = m.Groups[1].Value;
            string? val = envLookup != null
                ? envLookup(key)
                : (DefaultEnv.Value.TryGetValue(key, out var d) ? d : null);
            return string.IsNullOrEmpty(val) ? m.Value : val;
        });
    }

    /// <summary>
    /// Extracts the executable token from a startup command line, expanding known environment variables.
    /// Handles quoted paths, unquoted paths with spaces and arguments, and bare system executables.
    /// Returns null for empty, malformed, shell: URI, or non-local UNC commands.
    /// </summary>
    public static string? ParseCommandExecutable(string? command, Func<string, string?>? envLookup = null)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string trimmed = command.Trim();
        if (trimmed.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return null;

        string expanded = ExpandKnownEnv(trimmed, envLookup).Trim();
        if (string.IsNullOrWhiteSpace(expanded)) return null;

        string candidate;
        if (expanded.StartsWith('"'))
        {
            int endQuote = expanded.IndexOf('"', 1);
            if (endQuote <= 1) return null;
            candidate = expanded[1..endQuote].Trim();
        }
        else
        {
            var unquotedMatch = UnquotedExeRegex.Match(expanded);
            if (unquotedMatch.Success)
            {
                candidate = unquotedMatch.Groups[1].Value.Trim();
            }
            else
            {
                int sep = expanded.IndexOfAny(new[] { ' ', '\t', ',' });
                candidate = sep > 0 ? expanded[..sep] : expanded;
            }
        }

        candidate = candidate.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        if (IsUncOrDevicePath(candidate)) return null;
        return candidate;
    }

    private static bool IsUncOrDevicePath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) ||
        path.StartsWith("//", StringComparison.Ordinal);

    /// <summary>Returns true if the parsed token still contains an unexpanded %VAR% placeholder.</summary>
    public static bool HasUnexpandedEnvVar(string? token) =>
        !string.IsNullOrEmpty(token) && EnvVarRegex.IsMatch(token);

    /// <summary>Returns true when a command cannot be safely checked for existence (empty, UNC, shell:, unknown %VAR%).</summary>
    public static bool IsIndeterminateCommand(string? command, Func<string, string?>? envLookup = null)
    {
        var token = ParseCommandExecutable(command, envLookup);
        if (token == null) return true;
        return HasUnexpandedEnvVar(token);
    }

    /// <summary>Returns true if the filename is a known Windows host wrapper (rundll32, cmd, regsvr32, etc.).</summary>
    public static bool IsHostWrapper(string? pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName)) return false;
        try { return HostWrappers.Contains(Path.GetFileName(pathOrName.Trim().Trim('"'))); }
        catch { return false; }
    }

    /// <summary>Default local search directories for bare executable names (System32, SysWOW64, Windows, PATH).</summary>
    public static IReadOnlyList<string> DefaultSearchDirectories()
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddDir(string? d)
        {
            if (string.IsNullOrWhiteSpace(d)) return;
            string clean = d.Trim().Trim('"');
            if (IsUncOrDevicePath(clean) || !Path.IsPathFullyQualified(clean)) return;
            if (seen.Add(clean)) dirs.Add(clean);
        }

        AddDir(Environment.SystemDirectory);
        string sysWow = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
        if (!string.IsNullOrWhiteSpace(sysWow)) AddDir(sysWow);
        AddDir(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            AddDir(p);
        }
        return dirs;
    }

    private static string? LookupAppPath(string exeFileName, Func<string, bool> exists)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeFileName);
                if (key?.GetValue(null) is not string raw || string.IsNullOrWhiteSpace(raw)) continue;
                string expanded = ExpandKnownEnv(raw.Trim().Trim('"')).Trim().Trim('"');
                if (IsUncOrDevicePath(expanded) || !Path.IsPathFullyQualified(expanded)) continue;
                string full = Path.GetFullPath(expanded);
                if (SafeFs.IsLocal(full) && exists(full)) return full;
            }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Resolves a startup command's executable path on disk.
    /// For bare names (e.g. "cmd.exe", "rundll32.exe", "mshta", "explorer.exe"), searches App Paths,
    /// System32, SysWOW64, Windows, and PATH.
    /// </summary>
    public static string? ResolveExecutablePath(
        string? command,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? envLookup = null,
        IEnumerable<string>? searchDirs = null)
    {
        string? token = ParseCommandExecutable(command, envLookup);
        if (token == null || HasUnexpandedEnvVar(token)) return null;

        bool useDefaultFs = fileExists == null;
        Func<string, bool> exists = fileExists ?? SafeLocalFileExists;

        if (Path.IsPathFullyQualified(token))
        {
            try
            {
                if (useDefaultFs && !SafeFs.IsLocal(token)) return null;
                return Path.GetFullPath(token);
            }
            catch { return null; }
        }

        // Relative path with directory separators (not a bare system executable)
        if (token.Contains('\\') || token.Contains('/'))
            return null;

        string fileName = Path.HasExtension(token) ? token : token + ".exe";

        if (useDefaultFs && searchDirs == null)
        {
            string? appPath = LookupAppPath(fileName, exists);
            if (appPath != null) return appPath;
        }

        foreach (var dir in searchDirs ?? DefaultSearchDirectories())
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                string candidate = Path.Combine(dir, fileName);
                if (exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch { }
        }
        return null;
    }

    private static bool SafeLocalFileExists(string path)
    {
        try { return SafeFs.IsLocalNoLinks(path) && File.Exists(path); }
        catch { return false; }
    }

    /// <summary>
    /// Extracts an unambiguous absolute local target file from host wrapper arguments
    /// (for example: rundll32.exe "C:\Gone\missing.dll",Entry).
    /// Returns null when no explicit local absolute path is present.
    /// </summary>
    internal static string? ExtractStrictHostTarget(string? command, Func<string, string?>? envLookup = null)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string expanded = ExpandKnownEnv(command.Trim(), envLookup);
        string? hostToken = ParseCommandExecutable(expanded, envLookup);
        if (hostToken == null || !StrictArgHosts.Contains(Path.GetFileName(hostToken))) return null;

        foreach (Match m in AbsoluteArgPathRegex.Matches(expanded))
        {
            string raw = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
            if (string.IsNullOrEmpty(raw) || HasUnexpandedEnvVar(raw) || IsUncOrDevicePath(raw)) continue;
            if (string.Equals(Path.GetFileName(raw), Path.GetFileName(hostToken), StringComparison.OrdinalIgnoreCase) &&
                raw.Equals(hostToken, StringComparison.OrdinalIgnoreCase))
                continue;
            try { return Path.GetFullPath(raw); }
            catch { }
        }
        return null;
    }

    /// <summary>Resolves a .lnk shortcut TargetPath via WScript.Shell COM. Returns null on failure or empty target.</summary>
    public static string? ResolveShortcutTarget(string? lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath) || !lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!SafeLocalFileExists(lnkPath)) return null;

        object? shellObj = null;
        object? linkObj = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return null;
            shellObj = Activator.CreateInstance(shellType);
            if (shellObj == null) return null;
            dynamic shell = shellObj;
            linkObj = shell.CreateShortcut(lnkPath);
            if (linkObj == null) return null;
            string target = (((dynamic)linkObj).TargetPath as string ?? "").Trim();
            if (string.IsNullOrEmpty(target)) return null;
            string expanded = ExpandKnownEnv(target).Trim().Trim('"');
            if (IsUncOrDevicePath(expanded) || !Path.IsPathFullyQualified(expanded)) return null;
            return Path.GetFullPath(expanded);
        }
        catch { return null; }
        finally
        {
            if (linkObj != null) try { Marshal.ReleaseComObject(linkObj); } catch { }
            if (shellObj != null) try { Marshal.ReleaseComObject(shellObj); } catch { }
        }
    }

    /// <summary>
    /// Detects whether a startup entry points to a missing/broken target file.
    /// Avoids false positives on Store apps, bare system commands, environment variables, and UNC paths.
    /// </summary>
    public static bool IsMissingTarget(
        StartupItem item,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? envLookup = null,
        IEnumerable<string>? searchDirs = null,
        Func<string, string?>? lnkTargetResolver = null)
    {
        if (item == null) return false;
        if (item.Kind == StartKind.Store) return false;

        bool useDefaultFs = fileExists == null;
        Func<string, bool> exists = fileExists ?? SafeLocalFileExists;
        Func<string, string?> resolveLnk = lnkTargetResolver ?? ResolveShortcutTarget;

        if (item.Kind == StartKind.Folder)
        {
            string? folderFile = item.Command?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(folderFile) || IsUncOrDevicePath(folderFile)) return false;
            if (!exists(folderFile)) return true;

            if (folderFile.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                string? target = resolveLnk(folderFile);
                if (!string.IsNullOrWhiteSpace(target) && !HasUnexpandedEnvVar(target) &&
                    !IsUncOrDevicePath(target) && Path.IsPathFullyQualified(target))
                {
                    if (useDefaultFs && !SafeFs.IsLocal(target)) return false;
                    return !exists(target);
                }
            }
            return false;
        }

        // If Startup.List() already located an existing local file, it is definitely not missing
        if (!string.IsNullOrWhiteSpace(item.FilePath) && !IsUncOrDevicePath(item.FilePath))
        {
            if (exists(item.FilePath))
            {
                if (IsHostWrapper(item.FilePath))
                {
                    string? argTarget = ExtractStrictHostTarget(item.Command, envLookup);
                    if (argTarget != null && (!useDefaultFs || SafeFs.IsLocal(argTarget)) && !exists(argTarget))
                        return true;
                }
                return false;
            }
        }

        if (IsIndeterminateCommand(item.Command, envLookup)) return false;

        string? token = ParseCommandExecutable(item.Command, envLookup);
        if (token == null || HasUnexpandedEnvVar(token)) return false;

        string? resolved = ResolveExecutablePath(item.Command, exists, envLookup, searchDirs);
        if (resolved == null)
        {
            // Bare executable name that wasn't found in System32/SysWOW64/Windows/PATH/App Paths.
            // Be conservative if it's a relative subpath (like "bin\foo.exe") to avoid false positives.
            if (token.Contains('\\') || token.Contains('/')) return false;
            return true;
        }

        if (!exists(resolved)) return true;

        if (IsHostWrapper(resolved))
        {
            string? argTarget = ExtractStrictHostTarget(item.Command, envLookup);
            if (argTarget != null && (!useDefaultFs || SafeFs.IsLocal(argTarget)) && !exists(argTarget))
                return true;
        }

        return false;
    }

    /// <summary>Returns the target file path that should be inspected for Authenticode signature and publisher.</summary>
    public static string? GetInspectableTargetPath(StartupItem item)
    {
        if (item == null || item.Kind == StartKind.Store) return null;

        string? candidate = item.FilePath;
        if (string.IsNullOrWhiteSpace(candidate))
            candidate = item.Kind == StartKind.Folder ? item.Command : ResolveExecutablePath(item.Command);

        if (string.IsNullOrWhiteSpace(candidate) || IsUncOrDevicePath(candidate)) return null;
        candidate = candidate.Trim().Trim('"');

        if (candidate.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            string? target = ResolveShortcutTarget(candidate);
            if (!string.IsNullOrWhiteSpace(target)) candidate = target;
        }

        return Path.IsPathFullyQualified(candidate) ? candidate : null;
    }

    /// <summary>
    /// Inspects publisher (FileVersionInfo / certificate subject) and Authenticode signature status
    /// via WinVerifyTrust (cache-only, no network retrieval). Results are cached by file path.
    /// </summary>
    public static StartupSignatureInfo InspectSignature(StartupItem item, bool isMissing = false)
    {
        if (item == null)
            return new StartupSignatureInfo(StartupSignatureStatus.Unknown, null, null);

        if (item.Kind == StartKind.Store)
        {
            bool isMs = IsMicrosoftStoreFamily(item.Command);
            return new StartupSignatureInfo(StartupSignatureStatus.NotApplicable, isMs ? "Microsoft Corporation" : item.Company, null);
        }

        if (isMissing)
            return new StartupSignatureInfo(StartupSignatureStatus.Missing, item.Company, null);

        string? target = GetInspectableTargetPath(item);
        if (string.IsNullOrWhiteSpace(target))
            return new StartupSignatureInfo(StartupSignatureStatus.Unknown, item.Company, null);

        if (SignatureCache.TryGetValue(target, out var cached))
            return cached;

        var info = InspectFileSignature(target, item.Company);
        SignatureCache[target] = info;
        return info;
    }

    private static StartupSignatureInfo InspectFileSignature(string filePath, string? fallbackCompany)
    {
        if (!SafeLocalFileExists(filePath))
            return new StartupSignatureInfo(StartupSignatureStatus.Missing, fallbackCompany, null);

        string? company = fallbackCompany;
        if (string.IsNullOrWhiteSpace(company))
        {
            try
            {
                if (!Environment.IsPrivilegedProcess || Helper.IsSystemPath(filePath))
                {
                    var fvi = FileVersionInfo.GetVersionInfo(filePath);
                    var raw = (fvi.CompanyName ?? "").Trim();
                    if (raw.Length >= 2) company = raw;
                }
            }
            catch { }
        }

        string ext = Path.GetExtension(filePath);
        if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".ocx", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".cpl", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".scr", StringComparison.OrdinalIgnoreCase))
        {
            return new StartupSignatureInfo(StartupSignatureStatus.NotApplicable, company, null);
        }

        string? signer = null;
        bool hasEmbeddedCert = false;
        try
        {
            // X509CertificateLoader has no replacement for reading Authenticode signer metadata from a PE file;
            // cryptographic trust verification is performed via BundleGuard.VerifyTrust (WinVerifyTrust).
#pragma warning disable SYSLIB0057
            using var rawCert = X509Certificate.CreateFromSignedFile(filePath);
            using var cert = new X509Certificate2(rawCert);
#pragma warning restore SYSLIB0057
            hasEmbeddedCert = true;
            signer = ExtractSignerName(cert.Subject);
        }
        catch (CryptographicException)
        {
            // No embedded Authenticode signature in the file itself; may still be catalog-signed by Windows.
        }
        catch { }

        bool trusted = false;
        try { trusted = BundleGuard.VerifyTrust(filePath); }
        catch { }

        string? publisher = !string.IsNullOrWhiteSpace(signer) ? signer : company;
        if (trusted)
            return new StartupSignatureInfo(StartupSignatureStatus.Valid, publisher, signer);
        if (hasEmbeddedCert)
            return new StartupSignatureInfo(StartupSignatureStatus.Invalid, publisher, signer);
        return new StartupSignatureInfo(StartupSignatureStatus.Unsigned, company, null);
    }

    internal static string? ExtractSignerName(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return null;
        try
        {
            var dn = new X500DistinguishedName(subject);
            string? cn = null;
            foreach (var rdn in dn.EnumerateRelativeDistinguishedNames())
            {
                if (rdn.HasMultipleElements) continue;
                string? oid = rdn.GetSingleElementType().Value;
                string? val = rdn.GetSingleElementValue()?.Trim();
                if (string.IsNullOrEmpty(val)) continue;
                if (oid == "2.5.4.10") return val; // O (Organization)
                if (oid == "2.5.4.3" && cn == null) cn = val; // CN (Common Name)
            }
            return cn;
        }
        catch { return null; }
    }

    private static bool IsMicrosoftStoreFamily(string? packageFamily)
    {
        if (string.IsNullOrWhiteSpace(packageFamily)) return false;
        return packageFamily.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
               packageFamily.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true if the startup item belongs to Microsoft based on signature, publisher,
    /// company metadata, Store package family, or Windows system directory (when publisher is unknown).
    /// </summary>
    public static bool IsMicrosoftEntry(StartupItem item, StartupSignatureInfo? sigInfo = null)
    {
        if (item == null) return false;

        string? signer = sigInfo?.SignerName;
        if (!string.IsNullOrWhiteSpace(signer))
            return signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

        string? publisher = sigInfo?.Publisher;
        if (!string.IsNullOrWhiteSpace(publisher))
            return publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(item.Company))
            return item.Company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

        if (item.Kind == StartKind.Store)
            return IsMicrosoftStoreFamily(item.Command);

        string? path = item.FilePath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            string norm = path.Replace('/', '\\');
            if (norm.Contains(@"\Windows\System32\", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains(@"\Windows\SysWOW64\", StringComparison.OrdinalIgnoreCase) ||
                norm.Contains(@"\Windows\SystemApps\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Applies the "Только сторонние" (hide Microsoft entries) filter.</summary>
    public static bool MatchesThirdPartyFilter(StartupItem item, bool thirdPartyOnly, StartupSignatureInfo? sigInfo = null) =>
        !thirdPartyOnly || !IsMicrosoftEntry(item, sigInfo);

    /// <summary>Short Russian label for signature status without em-dashes.</summary>
    public static string SignatureStatusText(StartupSignatureInfo? info) => info?.Status switch
    {
        StartupSignatureStatus.Valid => string.IsNullOrWhiteSpace(info.SignerName)
            ? "Подпись проверена"
            : $"Подпись проверена: {info.SignerName}",
        StartupSignatureStatus.Invalid => "Подпись недействительна",
        StartupSignatureStatus.Unsigned => "Без подписи",
        StartupSignatureStatus.Missing => "Файл не найден",
        StartupSignatureStatus.Checking => "Проверка подписи…",
        StartupSignatureStatus.NotApplicable => "Без проверки подписи",
        _ => "Статус подписи неизвестен"
    };
}
