using System.Security.AccessControl;

namespace FolderLatch.Core.Tests;

/// <summary>
/// The test fixture's own cleanup: a migration test that fails or is cut off mid-walk must not leave a store behind in
/// %TEMP%\FolderLatchTests (seen 2026-12-02: an id folder whose subfolder carried a stale inherited v1.0 deny below a
/// folder-target deny; the recursive delete removed the .origin and stopped at that subfolder).
/// </summary>
public sealed class TempFolderTests
{
    [Fact]
    public void Dispose_RemovesAStoreWithStaleInheritedOldDenyBelowAFolderTargetDeny()
    {
        var temp = new TempFolder();
        var store = Path.Combine(temp.Root, JunctionLatch.StoreName);
        var idFolder = Path.Combine(store, Guid.NewGuid().ToString("N"));
        var sub = Path.Combine(idFolder, "sub");
        var deep = Path.Combine(sub, "deep");
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "d.txt"), "d");
        File.WriteAllText(idFolder + ".origin", temp.Private);

        // A stale inherited copy of the v1.0 deny on "deep" (its parents no longer carry the explicit ACE), written as-is.
        var raw = new RawSecurityDescriptor(FileIds.GetSecurity(deep), 0);
        var acl = raw.DiscretionaryAcl!;
        acl.InsertAce(0, new CommonAce(AceFlags.Inherited | AceFlags.ContainerInherit | AceFlags.ObjectInherit,
            AceQualifier.AccessDenied, DenyAce.FileMask, Latch.Everyone, false, null));
        raw.DiscretionaryAcl = acl;
        var bytes = new byte[raw.BinaryLength];
        raw.GetBinaryForm(bytes, 0);
        FileIds.SetSecurity(deep, bytes);

        // v2 denies on the folder target, the id folder and the store.
        DenyAce.Set(sub, DenyAce.FolderMask, add: true);
        DenyAce.Set(idFolder, DenyAce.FolderMask, add: true);
        DenyAce.Set(store, DenyAce.FolderMask, add: true);
        File.SetAttributes(store, FileAttributes.Hidden | FileAttributes.System);
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(store));

        temp.Dispose();

        Assert.False(Directory.Exists(temp.Root));
    }
}
