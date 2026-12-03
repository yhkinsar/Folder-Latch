using System.Security.AccessControl;
using System.Security.Principal;

namespace FolderLatch.Core.Tests;

/// <summary>A throw-away folder under %TEMP% that is always unlocked and deleted afterwards.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "FolderLatchTests", Guid.NewGuid().ToString("N"));
        Private = Path.Combine(Root, "Private");
        Directory.CreateDirectory(Private);
    }

    /// <summary>Parent folder (never latched).</summary>
    public string Root { get; }

    /// <summary>The folder the tests latch.</summary>
    public string Private { get; }

    public string WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(Private, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Private) && !File.GetAttributes(Private).HasFlag(FileAttributes.ReparsePoint))
            {
                Latch.Unlock(Private);
            }

            RemoveV2Denies(Root);

            // Remove junctions as links first: .NET's recursive delete treats a junction like a volume mount point
            // (DeleteVolumeMountPoint), which fails with access denied.
            foreach (var link in Directory.EnumerateDirectories(Root, "*", new EnumerationOptions { AttributesToSkip = 0 }))
            {
                if (File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint))
                {
                    Directory.Delete(link);
                }
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Leave it for manual cleanup (see docs/RECOVERY.md) rather than hide the real test failure.
        }
    }

    /// <summary>
    /// Removes every v2 deny (store, id folders, targets) below <paramref name="folder"/>, top-down. A folder that still
    /// can't be listed carries a v1.0 deny or a stale inherited copy of it (a migration test that failed or was cut off
    /// mid-walk, or a folder-target deny that stopped the walk): its permissions are rewritten first
    /// (<see cref="ResetOldDenies"/>), so the recursive delete never stops half-way and leaves a store behind in %TEMP%.
    /// </summary>
    internal static void RemoveV2Denies(string folder)
    {
        DenyAce.Set(folder, DenyAce.FolderMask, add: false);
        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
        FileSystemInfo[] entries;
        try
        {
            entries = new DirectoryInfo(folder).GetFileSystemInfos("*", options);
        }
        catch (UnauthorizedAccessException)
        {
            try
            {
                ResetOldDenies(folder);
                entries = new DirectoryInfo(folder).GetFileSystemInfos("*", options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return; // the delete below reports nothing; see Dispose
            }
        }

        foreach (var entry in entries)
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            if (entry.Attributes.HasFlag(FileAttributes.Directory))
            {
                RemoveV2Denies(entry.FullName);
            }
            else
            {
                DenyAce.Set(entry.FullName, DenyAce.FileMask, add: false);
            }
        }
    }

    /// <summary>
    /// Rewrites the folder's DACL without explicit v1.0-style denies (SetSecurityInfo): Windows recomputes its inherited
    /// ACEs from the parent, so a stale inherited copy is dropped, and propagates the result to the items below.
    /// TreeResetNamedSecurityInfo can't be used here: it fails on a folder it can't list.
    /// </summary>
    private static void ResetOldDenies(string folder)
    {
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl();
        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Deny && rule.IdentityReference.Equals(Latch.Everyone)
                && rule.InheritanceFlags != InheritanceFlags.None)
            {
                security.RemoveAccessRuleSpecific(rule);
            }
        }

        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: true); // marks the DACL as changed: always written
        info.SetAccessControl(security);
    }
}
