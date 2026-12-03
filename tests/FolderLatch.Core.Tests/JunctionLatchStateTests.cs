namespace FolderLatch.Core.Tests;

/// <summary>GetState rows that come from outside changes (docs/LOCK-V2-DESIGN.md section 3), and the adopt checks.</summary>
public sealed class JunctionLatchStateTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    [Fact]
    public void JunctionDeletedWhileUnlocked_LikeTheRecycleBin_NeedsRepair_AndLockRepairs()
    {
        var folder = _v2.Adopted();
        Junction.Remove(folder.Path);

        Assert.Equal(LatchState.NeedsRepair, JunctionLatch.GetState(folder));
        Assert.Equal(LatchState.Locked, JunctionLatch.Repair(folder, _v2.Scanner));
        _v2.AssertLocked(folder);
        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void JunctionRestoredWhileLocked_NeedsRepair()
    {
        var folder = _v2.Locked();
        Junction.Create(folder.Path, folder.IdFolder);

        Assert.Equal(LatchState.NeedsRepair, JunctionLatch.GetState(folder));
        Assert.Equal(LatchState.Locked, JunctionLatch.Repair(folder, _v2.Scanner));
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void ExtraJunctionToTheIdFolder_NeedsRepair_AndLockRemovesIt()
    {
        // A Recycle Bin restore with "rename on collision" adds "<name> - Copy" (docs/BENCHMARKS.md section 8a).
        var folder = _v2.Locked();
        var copy = folder.Path + " - Copy";
        Junction.Create(copy, folder.IdFolder);

        Assert.Equal([copy], JunctionLatch.FindExtraJunctions(folder));
        Assert.Equal(LatchState.NeedsRepair, JunctionLatch.GetState(folder));
        Assert.Equal(LatchState.Locked, JunctionLatch.Repair(folder, _v2.Scanner));
        Assert.False(Path.Exists(copy));
        Assert.True(Directory.Exists(folder.IdFolder));

        JunctionLatch.Unlock(folder);
        Junction.Create(copy, folder.IdFolder); // unlocked: harmless, but the next lock removes it
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        JunctionLatch.Lock(folder, _v2.Scanner);
        Assert.False(Path.Exists(copy));
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void UnreadableLinkInTheParent_DoesNotBreakTheState()
    {
        // Independent review L6: a link next to the folder whose target can't be read made GetState throw (the folder
        // read as Missing). It is not ours, so it is ignored; the same at the old path reads as a conflict.
        var elsewhere = Path.Combine(_v2.Root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        var link = Path.Combine(_v2.Root, "link");
        Junction.Create(link, elsewhere);
        RestrictedAcl.Apply(link, RestrictedAcl.AttributesAndDelete);
        var folder = _v2.Locked();

        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        Assert.Empty(JunctionLatch.FindExtraJunctions(folder));

        Directory.Move(link, folder.Path); // the unreadable link now sits at the old path
        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder));
        Directory.Delete(folder.Path); // the link only
    }

    [Fact]
    public void IdFolderDenyRemovedFromOutside_NeedsRepair()
    {
        var folder = _v2.Locked();
        DenyAce.Set(folder.IdFolder, DenyAce.FolderMask, add: false); // icacls /remove:d

        Assert.Equal(LatchState.NeedsRepair, JunctionLatch.GetState(folder));
        Assert.Equal(LatchState.Locked, JunctionLatch.Repair(folder, _v2.Scanner));
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void StoreDenyRemovedFromOutside_NeedsRepair()
    {
        var folder = _v2.Locked();
        DenyAce.Set(folder.Store, DenyAce.FolderMask, add: false);

        Assert.Equal(LatchState.NeedsRepair, JunctionLatch.GetState(folder));
        Assert.Equal(LatchState.Locked, JunctionLatch.Repair(folder, _v2.Scanner));
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void RecordDeletedWhileLocked_IsStillLocked()
    {
        var folder = _v2.Locked();
        File.Delete(folder.RecordPath);

        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        JunctionLatch.Unlock(folder); // the per-file denies can't be found any more: RECOVERY's /t fallback
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        Assert.Equal(3, V2Folder.FilesWithV2Deny(folder.IdFolder).Count);
        TempFolder.RemoveV2Denies(folder.IdFolder);
    }

    [Fact]
    public void IdFolderGone_IsMissing()
    {
        var folder = _v2.Locked();
        var moved = Path.Combine(_v2.Root, "moved-store");
        Directory.Move(folder.Store, moved); // a same-volume cut/paste of the store (docs/BENCHMARKS.md section 8c)

        Assert.Equal(LatchState.Missing, JunctionLatch.GetState(folder));
        Assert.Throws<DirectoryNotFoundException>(() => JunctionLatch.Unlock(folder));
        Directory.Move(moved, folder.Store);
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
    }

    [Fact]
    public void Repair_DoesNothingToUnlockedOrLocked()
    {
        var folder = _v2.Adopted();
        Assert.Equal(LatchState.Unlocked, JunctionLatch.Repair(folder, _v2.Scanner));
        Assert.Equal(0, _v2.Scanner.Calls);
    }

    [Fact]
    public void Checks_RefuseLinksStorageAndOldLocks()
    {
        var root = _v2.Root;
        var target = Path.Combine(root, "real");
        Directory.CreateDirectory(Path.Combine(target, "inner"));
        var link = Path.Combine(root, "link");
        Junction.Create(link, target);
        var storage = Path.Combine(root, ".folderlatch-store", "x");
        Directory.CreateDirectory(storage);
        var holdsStore = Path.Combine(root, "holds");
        Directory.CreateDirectory(Path.Combine(holdsStore, ".folderlatch-store"));
        var oldLocked = Path.Combine(root, "old");
        Directory.CreateDirectory(oldLocked);
        Latch.Lock(oldLocked);

        Assert.Null(JunctionLatch.CheckAdoptable(target));
        Assert.Contains("link", JunctionLatch.CheckAdoptable(link), StringComparison.Ordinal);
        Assert.Contains("link", JunctionLatch.CheckAdoptable(Path.Combine(link, "inner")), StringComparison.Ordinal);
        Assert.Contains("storage", JunctionLatch.CheckAdoptable(storage), StringComparison.Ordinal);
        Assert.Contains("contains FolderLatch storage", JunctionLatch.CheckAdoptable(holdsStore), StringComparison.Ordinal);
        Assert.Contains("earlier FolderLatch", JunctionLatch.CheckAdoptable(oldLocked), StringComparison.Ordinal);
        Assert.Equal("Folder not found.", JunctionLatch.CheckAdoptable(Path.Combine(root, "nope")));
        Assert.NotNull(JunctionLatch.CheckAdoptable(@"C:\"));
        Assert.NotNull(JunctionLatch.CheckAdoptable(@"\\server\share\x"));
        Assert.NotNull(JunctionLatch.CheckAdoptable("relative"));
        Assert.Throws<InvalidOperationException>(() => JunctionLatch.Adopt(AdoptedFolder.CreateNew(link)));
        Assert.True(Junction.PointsTo(link, target));

        Latch.Unlock(oldLocked);
    }

    [Fact]
    public void Check_RefusesAFolderOnAnotherVolumeThanItsParent()
    {
        var path = _v2.Folder.Path;

        var reason = JunctionLatch.CheckAdoptable(path,
            p => Junction.SamePath(p, path) ? @"\\?\Volume{a}\" : @"\\?\Volume{b}\");

        Assert.Contains("different drive", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AdoptedFolder_RejectsBadIdsAndRoots()
    {
        Assert.Throws<ArgumentException>(() => new AdoptedFolder(_v2.Folder.Path, @"..\..\x"));
        Assert.Throws<ArgumentException>(() => new AdoptedFolder(_v2.Folder.Path, "0123456789abcdef0123456789abcdeg"));
        Assert.Throws<ArgumentException>(() => new AdoptedFolder(@"C:\", "0123456789abcdef0123456789abcdef"));
        Assert.Throws<ArgumentException>(() => new AdoptedFolder("relative", "0123456789abcdef0123456789abcdef"));
        var folder = new AdoptedFolder(_v2.Folder.Path + @"\", "0123456789ABCDEF0123456789ABCDEF");
        Assert.Equal(_v2.Folder.Path, folder.Path);
        Assert.Equal("0123456789abcdef0123456789abcdef", folder.Id);
        Assert.NotEqual(AdoptedFolder.CreateNew(folder.Path).Id, AdoptedFolder.CreateNew(folder.Path).Id);
    }
}
