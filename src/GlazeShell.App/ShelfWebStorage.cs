using System.Security.AccessControl;
using System.Security.Principal;
using GlazeShell.Infrastructure.System;

namespace GlazeShell.App;

internal static class ShelfWebStorage
{
    internal static string Prepare()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local) || !LocalFileGuard.IsRegularDirectory(local))
            throw new IOException("The local Windows profile is unavailable.");
        var root = Path.Combine(local, "GlazeShell");
        if (!LocalFileGuard.IsRegularDirectory(root))
            Directory.CreateDirectory(root);
        var folder = Path.Combine(root, "active-window-web-v1");
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("No Windows user identity.");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var info = new DirectoryInfo(folder);
        if (!LocalFileGuard.IsRegularDirectory(folder))
        {
            var security = new DirectorySecurity();
            security.SetOwner(user);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var principal in new[] { user, system })
                security.AddAccessRule(new FileSystemAccessRule(principal, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            info.Create(security);
        }

        if (!LocalFileGuard.IsRegularDirectory(folder))
            throw new IOException("The private shelf folder is unavailable.");
        var existing = info.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        if (!user.Equals(existing.GetOwner(typeof(SecurityIdentifier))) || !existing.AreAccessRulesProtected ||
            existing.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(rule =>
                rule.AccessControlType == AccessControlType.Allow && !user.Equals(rule.IdentityReference) &&
                !system.Equals(rule.IdentityReference)))
            throw new IOException("Shelf storage permissions do not match the current Windows user.");
        return folder;
    }

    internal static bool MatchesFolder(string expected, string actual) =>
        Path.IsPathFullyQualified(actual) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(actual)), StringComparison.OrdinalIgnoreCase);
}
