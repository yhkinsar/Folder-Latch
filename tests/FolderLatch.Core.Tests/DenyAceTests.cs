using System.Security.AccessControl;

namespace FolderLatch.Core.Tests;

public sealed class DenyAceTests
{
    private static byte[] Bytes(RawSecurityDescriptor descriptor)
    {
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return bytes;
    }

    [Fact]
    public void AddingToANullDacl_KeepsEveryoneElsesAccess()
    {
        // Independent review L8: a NULL DACL means "everyone has full access". Adding the deny to it made a DACL with
        // the deny only (nobody but the owner had any access), and removing it left an empty DACL (no access at all).
        var nullDacl = Bytes(new RawSecurityDescriptor("D:NO_ACCESS_CONTROL"));

        var locked = DenyAce.With(nullDacl, DenyAce.FileMask, add: true)!;
        var lockedAcl = new RawSecurityDescriptor(locked, 0).DiscretionaryAcl!;
        Assert.True(DenyAce.Has(locked, DenyAce.FileMask));
        Assert.Contains(lockedAcl.OfType<CommonAce>(), ace => ace.AceQualifier == AceQualifier.AccessAllowed
            && ace.SecurityIdentifier.Equals(Latch.Everyone) && ace.AccessMask == DenyAce.FullAccess);

        var unlocked = DenyAce.With(locked, DenyAce.FileMask, add: false)!;
        var ace = Assert.Single(new RawSecurityDescriptor(unlocked, 0).DiscretionaryAcl!.OfType<CommonAce>());
        Assert.Equal(AceQualifier.AccessAllowed, ace.AceQualifier);
        Assert.Equal(DenyAce.FullAccess, ace.AccessMask);
    }
}
