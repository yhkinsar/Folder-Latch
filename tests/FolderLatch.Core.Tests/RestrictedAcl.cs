using System.Security.AccessControl;
using System.Security.Principal;

namespace FolderLatch.Core.Tests;

/// <summary>
/// Gives a test file or folder a protected DACL whose rights for the current user exclude WRITE_DAC, like an item owned by
/// Administrators that the user may only read or modify. An OWNER RIGHTS (S-1-3-4) ACE replaces the owner's implicit
/// READ_CONTROL | WRITE_DAC, so this works without another account or elevation. The test can still delete the item
/// through its parent (FILE_DELETE_CHILD), so <see cref="TempFolder"/> cleans it up.
/// </summary>
internal static class RestrictedAcl
{
    /// <summary>FILE_GENERIC_READ: read data/attributes/EA, READ_CONTROL, SYNCHRONIZE.</summary>
    public const int Read = 0x120089;

    /// <summary>"Modify" without WRITE_DAC / WRITE_OWNER: read, write, execute, delete.</summary>
    public const int Modify = 0x1301BF;

    /// <summary>FILE_READ_ATTRIBUTES | DELETE | SYNCHRONIZE only (no READ_CONTROL).</summary>
    public const int AttributesAndDelete = 0x110080;

    /// <param name="v2Deny">Put this v2 deny mask first (as if FolderLatch had denied the item before), or 0.</param>
    /// <param name="staleV1Deny">Also an inherited copy of the v0.1–v1.0 deny (as left by a cut-off 1.0 lock or walk).</param>
    public static void Apply(string path, int mask, int v2Deny = 0, bool staleV1Deny = false)
    {
        var user = WindowsIdentity.GetCurrent().User!;
        var ownerRights = new SecurityIdentifier("S-1-3-4");
        var acl = new RawAcl(GenericAcl.AclRevision, 3);
        if (v2Deny != 0)
        {
            acl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessDenied, v2Deny, Latch.Everyone, false, null));
        }

        acl.InsertAce(acl.Count, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, mask, ownerRights, false, null));
        acl.InsertAce(acl.Count, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, mask, user, false, null));
        if (staleV1Deny)
        {
            acl.InsertAce(acl.Count, new CommonAce(AceFlags.Inherited, AceQualifier.AccessDenied, (int)Latch.DeniedRights,
                Latch.Everyone, false, null));
        }

        var flags = ControlFlags.DiscretionaryAclPresent | ControlFlags.SelfRelative
                    | (staleV1Deny ? ControlFlags.None : ControlFlags.DiscretionaryAclProtected);
        var descriptor = new RawSecurityDescriptor(flags,
            null, null, null, acl);
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        using var handle = FileIds.OpenForMetadata(path, writeDac: true, noFollow: true);
        FileIds.SetSecurity(handle, bytes);
    }
}
