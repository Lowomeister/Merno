// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace Merno.Core;

internal static class ProtectedCode
{
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    internal const string InstallRegSubKey = @"SOFTWARE\Merno";
    internal const string InstallRegValue = "InstallDir";

    internal static string DefaultInstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Merno");

    /// <summary>
    /// Resolves the installed Merno directory from HKLM\SOFTWARE\Merno\InstallDir,
    /// falling back to Program Files\Merno if absent or invalid.
    /// </summary>
    internal static string ResolveInstallDir() =>
        ResolveInstallDirFrom(ReadRegistryInstallDir(), DefaultInstallDir);

    private static string? ReadRegistryInstallDir()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(InstallRegSubKey, writable: false);
            return key?.GetValue(InstallRegValue) as string;
        }
        catch { return null; }
    }

    internal static string ResolveInstallDirFrom(string? configuredDir, string defaultDir)
    {
        if (!string.IsNullOrWhiteSpace(configuredDir))
        {
            string trimmed = configuredDir.Trim().Trim('"').TrimEnd('\\');
            if (IsValidCustomInstallDir(trimmed))
                return Path.GetFullPath(trimmed).TrimEnd('\\');
        }
        return defaultDir;
    }

    /// <summary>
    /// Validates a candidate installation directory: must be a local fixed-drive subfolder
    /// (not a drive root, UNC/network path, system root, or reparse point).
    /// </summary>
    internal static bool IsValidCustomInstallDir(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
            if (!SafeFs.IsLocal(path)) return false;
            string full = Path.GetFullPath(path).TrimEnd('\\');
            // Reject drive roots like "C:" or "C:\"
            if (full.Length <= 3) return false;
            if (!ElevatedJobRunner.HasNoReparsePoints(full)) return false;

            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (windows.Length > 0 &&
                (string.Equals(full, windows, StringComparison.OrdinalIgnoreCase) ||
                 full.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)))
                return false;

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            string usersRoot = Directory.GetParent(userProfile)?.FullName.TrimEnd('\\') ?? "";
            foreach (var forbidden in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd('\\'),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData).TrimEnd('\\'),
                usersRoot,
                userProfile
            })
            {
                if (forbidden.Length > 0 && string.Equals(full, forbidden, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Verifies that file resides inside the resolved Merno installation directory and passes ACL/reparse checks.
    /// Custom directories outside Program Files require a protected DACL directly on the install directory;
    /// legacy installs under Program Files\Merno may inherit protection from Program Files.
    /// </summary>
    internal static bool IsTrustedInstalledFile(string? file) =>
        IsTrustedInstalledFile(file, ResolveInstallDir(), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

    internal static bool IsTrustedInstalledFile(string? file, string installDir, string programFilesDir)
    {
        if (string.IsNullOrWhiteSpace(file) || string.IsNullOrWhiteSpace(installDir)) return false;
        string root = installDir.TrimEnd('\\');
        if (IsTrustedFile(file, root)) return true;
        string pf = (programFilesDir ?? "").TrimEnd('\\');
        if (pf.Length > 0 && root.StartsWith(pf + "\\", StringComparison.OrdinalIgnoreCase))
        {
            string? normFile = CleanupPaths.Normalize(file);
            if (normFile != null && normFile.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) &&
                IsTrustedFile(normFile, pf))
                return true;
        }
        return false;
    }

    internal static bool TrustedAcl(FileSystemSecurity security) => TrustedAcl(security, requireProtected: true);

    internal static bool TrustedAcl(FileSystemSecurity security, bool requireProtected)
    {
        if (security == null) return false;
        // Reject NULL or empty DACL explicitly (a NULL DACL grants Everyone FullControl).
        var raw = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (raw.DiscretionaryAcl == null || raw.DiscretionaryAcl.Count == 0) return false;
        if (requireProtected && !security.AreAccessRulesProtected) return false;
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner) return false;
        bool ownerLimited = false, hasTrustedAuthority = false, hasSystem = false;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (sid.Value == "S-1-3-4") ownerLimited = true;
            var mutation = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
                FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
            if (rule.AccessControlType == AccessControlType.Allow)
            {
                if (((rule.FileSystemRights & mutation) != 0 || ((uint)rule.FileSystemRights & 0x50000000u) != 0) &&
                    !TrustedDataDirectory.TrustedOwner(sid)) return false;
                // WindowsApps package files (e.g. winget.exe) are protected by TrustedInstaller + SYSTEM without an Administrators ACE.
                if (sid == Admins || sid == TrustedDataDirectory.TrustedInstallerSid) hasTrustedAuthority = true;
                if (sid == SystemSid) hasSystem = true;
            }
        }
        return (TrustedDataDirectory.TrustedOwner(owner) || ownerLimited) && hasTrustedAuthority && hasSystem;
    }

    internal static bool IsTrustedFile(string path, string anchor)
    {
        try
        {
            string? file = CleanupPaths.Normalize(path), root = CleanupPaths.Normalize(anchor);
            if (file == null || root == null || !file.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) return false;
            if (!SafeFs.IsPlainOrWofFile(file) || !TrustedAcl(new FileInfo(file).GetAccessControl(), requireProtected: false)) return false;
            string? parent = Path.GetDirectoryName(file);
            if (parent == null) return false;
            return IsTrustedDirectory(parent, root);
        }
        catch (Exception ex) { Log.Skip("Проверка защищённого файла не удалась: " + ex.Message); }
        return false;
    }

    internal static bool IsTrustedDirectory(string path, string anchor)
    {
        try
        {
            string? dir = CleanupPaths.Normalize(path), root = CleanupPaths.Normalize(anchor);
            if (dir == null || root == null) return false;
            if (!string.Equals(dir, root, StringComparison.OrdinalIgnoreCase) &&
                !dir.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            for (DirectoryInfo? directory = new(dir); directory != null; directory = directory.Parent)
            {
                bool isAnchor = string.Equals(directory.FullName.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase);
                if (CleanupPaths.ApprovedRoot(directory.FullName, new[] { directory.FullName }) == null ||
                    !TrustedAcl(directory.GetAccessControl(), requireProtected: isAnchor)) return false;
                if (isAnchor) return true;
            }
        }
        catch (Exception ex) { Log.Skip("Проверка защищённой папки не удалась: " + ex.Message); }
        return false;
    }

    internal static FileSecurity FileSecurity()
    {
        var security = new FileSecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        return security;
    }

    internal static FileStream CreateSealedFile(string file) => new FileInfo(file).Create(FileMode.CreateNew,
        FileSystemRights.Write, FileShare.None, 81920, FileOptions.WriteThrough, FileSecurity());
}
