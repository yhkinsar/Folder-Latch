using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;

namespace FolderLatch.Core;

/// <summary>
/// The v2 ACE: one explicit, NON-inherited Deny Everyone (S-1-1-0) with an exact mask, on exactly one object.
/// v0.1–v1.0 ACEs always carry ContainerInherit | ObjectInherit; that is how the two are told apart
/// (docs/LOCK-V2-DESIGN.md section 2). Writes go through <see cref="FileIds"/> (one object, no tree walk).
/// </summary>
internal static class DenyAce
{
    /// <summary>List folder (ReadData). Store, id folder and folder targets.</summary>
    public const int FolderMask = 0x1;

    /// <summary>Read data | Execute. File targets.</summary>
    public const int FileMask = 0x21;

    /// <summary>FILE_ALL_ACCESS: what a NULL DACL grants everyone.</summary>
    public const int FullAccess = 0x1F01FF;

    public static int MaskFor(bool isDirectory) => isDirectory ? FolderMask : FileMask;

    /// <summary>True if the descriptor has the v2 deny with exactly this mask.</summary>
    public static bool Has(byte[] descriptor, int mask) => Find(new RawSecurityDescriptor(descriptor, 0), mask).Count > 0;

    /// <summary>True if the descriptor has a v0.1–v1.0 style deny: explicit, inheritable, Everyone, ReadData or Execute.</summary>
    public static bool HasOldStyle(byte[] descriptor)
    {
        var acl = new RawSecurityDescriptor(descriptor, 0).DiscretionaryAcl;
        return acl is not null && acl.OfType<CommonAce>().Any(ace =>
            ace.AceQualifier == AceQualifier.AccessDenied && !ace.IsInherited && ace.SecurityIdentifier.Equals(Latch.Everyone)
            && (ace.InheritanceFlags & (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) != 0
            && (ace.AccessMask & FileMask) != 0);
    }

    /// <summary>A new descriptor with the deny added (first) or removed; null if nothing would change.</summary>
    public static byte[]? With(byte[] descriptor, int mask, bool add)
    {
        var raw = new RawSecurityDescriptor(descriptor, 0);
        var hits = Find(raw, mask);
        if (add == hits.Count > 0)
        {
            return null;
        }

        var acl = raw.DiscretionaryAcl;
        if (acl is null)
        {
            // A NULL DACL grants everyone full access: keep that as an explicit Allow Everyone after the deny (and after
            // the unlock), never a DACL with the deny only, which would shut everyone but the owner out.
            acl = new RawAcl(GenericAcl.AclRevision, 2);
            acl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, FullAccess, Latch.Everyone, false, null));
        }

        if (add)
        {
            acl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessDenied, mask, Latch.Everyone, false, null));
        }
        else
        {
            for (var i = hits.Count - 1; i >= 0; i--)
            {
                acl.RemoveAce(hits[i]);
            }
        }

        raw.DiscretionaryAcl = acl;
        raw.SetFlags(raw.ControlFlags | ControlFlags.DiscretionaryAclPresent);
        var result = new byte[raw.BinaryLength];
        raw.GetBinaryForm(result, 0);
        return result;
    }

    /// <summary>Adds or removes the deny on an open handle (needs READ_CONTROL | WRITE_DAC). True if written.</summary>
    public static bool Set(SafeFileHandle handle, int mask, bool add)
    {
        var updated = With(FileIds.GetSecurity(handle), mask, add);
        if (updated is null)
        {
            return false;
        }

        FileIds.SetSecurity(handle, updated);
        return true;
    }

    /// <summary>Adds or removes the deny on one path (SetFileSecurity). True if written.</summary>
    public static bool Set(string path, int mask, bool add)
    {
        var updated = With(FileIds.GetSecurity(path), mask, add);
        if (updated is null)
        {
            return false;
        }

        FileIds.SetSecurity(path, updated);
        return true;
    }

    public static bool Has(string path, int mask) => Has(FileIds.GetSecurity(path), mask);

    private static List<int> Find(RawSecurityDescriptor raw, int mask)
    {
        var hits = new List<int>();
        var acl = raw.DiscretionaryAcl;
        if (acl is null)
        {
            return hits;
        }

        for (var i = 0; i < acl.Count; i++)
        {
            if (acl[i] is CommonAce ace && ace.AceQualifier == AceQualifier.AccessDenied && ace.AceFlags == AceFlags.None
                && ace.SecurityIdentifier.Equals(Latch.Everyone) && ace.AccessMask == mask)
            {
                hits.Add(i);
            }
        }

        return hits;
    }
}
