using System.Security.AccessControl;
using System.Security.Principal;

namespace FolderLatch.Core;

/// <summary>
/// Locks and unlocks a folder. The lock is exactly:
/// 1. one explicit Deny ACE for Everyone (S-1-1-0) with ReadData | ExecuteFile,
///    inherited by files and subfolders (ContainerInherit | ObjectInherit);
/// 2. the Hidden + System attributes on the folder.
/// See docs/DESIGN.md and docs/RECOVERY.md before changing anything here.
/// </summary>
public static class Latch
{
    /// <summary>Everyone (S-1-1-0). Same SID on every Windows install.</summary>
    public static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

    /// <summary>Rights denied while locked: List folder / Read data and Traverse / Execute.</summary>
    public const FileSystemRights DeniedRights = FileSystemRights.ReadData | FileSystemRights.ExecuteFile;

    private const InheritanceFlags DenyInheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    private const FileAttributes LockAttributes = FileAttributes.Hidden | FileAttributes.System;

    /// <summary>The only place that decides whether a folder is locked.</summary>
    public static LatchState GetState(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return LatchState.Missing;
        }

        var dir = new DirectoryInfo(path);
        if (!dir.Exists)
        {
            return LatchState.Missing;
        }

        var security = dir.GetAccessControl(AccessControlSections.Access);
        return FindLatchRules(security).Count > 0 ? LatchState.Locked : LatchState.Unlocked;
    }

    /// <summary>Locks the folder. Idempotent: locking a locked folder changes nothing.</summary>
    /// <exception cref="DirectoryNotFoundException">The folder does not exist.</exception>
    public static void Lock(string path)
    {
        var dir = RequireDirectory(path);

        var security = dir.GetAccessControl(AccessControlSections.Access);
        if (FindLatchRules(security).Count == 0)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                Everyone, DeniedRights, DenyInheritance, PropagationFlags.None, AccessControlType.Deny));

            // SetAccessControl uses SetNamedSecurityInfo, which also propagates the inherited ACE to children.
            dir.SetAccessControl(security);
        }

        dir.Attributes |= LockAttributes;
    }

    /// <summary>
    /// Unlocks the folder: removes every explicit FolderLatch Deny ACE for Everyone and clears Hidden + System.
    /// Idempotent. Must keep removing locks made by every earlier version.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">The folder does not exist.</exception>
    public static void Unlock(string path)
    {
        var dir = RequireDirectory(path);

        var security = dir.GetAccessControl(AccessControlSections.Access);
        var rules = FindLatchRules(security);
        if (rules.Count > 0)
        {
            foreach (var rule in rules)
            {
                security.RemoveAccessRuleSpecific(rule);
            }

            dir.SetAccessControl(security);
        }

        dir.Attributes &= ~LockAttributes;
    }

    /// <summary>
    /// Explicit, inheritable Deny rules for Everyone that deny read or execute (v0.1.0 to v1.0). Lock v2 ACEs are never
    /// inheritable (docs/LOCK-V2-DESIGN.md section 2), so they are not matched here and never removed by this class.
    /// </summary>
    private static List<FileSystemAccessRule> FindLatchRules(DirectorySecurity security)
    {
        var result = new List<FileSystemAccessRule>();
        foreach (FileSystemAccessRule rule in security.GetAccessRules(
                     includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Deny
                && rule.IdentityReference.Equals(Everyone)
                && (rule.InheritanceFlags & DenyInheritance) != 0
                && (rule.FileSystemRights & DeniedRights) != 0)
            {
                result.Add(rule);
            }
        }

        return result;
    }

    private static DirectoryInfo RequireDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var dir = new DirectoryInfo(Path.GetFullPath(path));
        if (!dir.Exists)
        {
            throw new DirectoryNotFoundException($"Folder not found: {dir.FullName}");
        }

        return dir;
    }
}
