namespace FolderLatch.Core.Tests;

/// <summary>
/// Independent review L5: <see cref="Junction.Create"/> makes the folder first and writes the reparse point next, so a kill
/// in between (adopt A5, unlock U3, the release roll-back) leaves an EMPTY real folder at the old path while the id folder
/// holds the data. Until 2.0.1 that read as Conflict ("Something else is now at this path"); now it is NeedsRepair and
/// the next lock removes the empty folder. A folder with anything in it is never removed.
/// </summary>
public sealed class InterruptedJunctionTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    /// <summary>The empty folder a cut-off <see cref="Junction.Create"/> leaves at the old path.</summary>
    private static void CutOffJunction(AdoptedFolder folder)
    {
        if (Junction.GetTarget(folder.Path) is not null)
        {
            Junction.Remove(folder.Path);
        }

        Directory.CreateDirectory(folder.Path);
    }

    [Fact]
    public void CutOffWhileUnlocked_NeedsRepair_AndRepairLocks()
    {
        var folder = _v2.Adopted();
        CutOffJunction(folder);

        Assert.Equal(LatchState.NeedsRepair, JunctionLatch.GetState(folder));
        Assert.Equal(LatchState.Locked, JunctionLatch.Repair(folder, _v2.Scanner));
        _v2.AssertLocked(folder);

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void CutOffDuringUnlock_NeedsRepair_LockOrUnlockFinishes()
    {
        // U3 cut off: target denies already removed, record "unlocking", id folder still denied (unlistable).
        var folder = _v2.Locked();
        Assert.Throws<CutOff>(() => JunctionLatch.Unlock(folder, V2Folder.StopAt("U2")));
        Directory.CreateDirectory(folder.Path);

        Assert.Equal(LatchState.NeedsRepair, JunctionLatch.GetState(folder));
        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);

        CutOffJunction(folder);
        JunctionLatch.Lock(folder, _v2.Scanner);
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void CutOffAtAdopt_AdoptResumes()
    {
        var folder = _v2.Adopted();
        CutOffJunction(folder);

        JunctionLatch.Adopt(folder); // the app resumes a Pending entry this way

        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void CutOffAtTheReleaseRollBack_ReleaseFinishes()
    {
        var folder = _v2.Adopted();
        CutOffJunction(folder);

        JunctionLatch.Release(folder);

        Assert.False(File.GetAttributes(folder.Path).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("a", File.ReadAllText(Path.Combine(folder.Path, "a.txt")));
        Assert.False(Directory.Exists(folder.Store));
    }

    [Fact]
    public void ANonEmptyFolderAtThePath_StaysAConflict_AndIsNeverRemoved()
    {
        var folder = _v2.Locked();
        Directory.CreateDirectory(folder.Path);
        File.WriteAllText(Path.Combine(folder.Path, "mine.txt"), "mine");

        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder));
        Assert.Throws<IOException>(() => JunctionLatch.Lock(folder, _v2.Scanner));
        Assert.Throws<IOException>(() => JunctionLatch.Adopt(folder));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder.Path, "mine.txt")));

        Directory.Delete(folder.Path, recursive: true);
    }

    [Fact]
    public void EmptyFolderAndEmptyIdFolder_IsStillPutBackByHand()
    {
        // RECOVERY 2.3 A with nothing in the folder: NotAdopted, as before (nothing to repair toward Locked).
        var folder = _v2.Adopted();
        JunctionLatch.Unlock(folder);
        Junction.Remove(folder.Path);
        Directory.CreateDirectory(folder.Path);
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder.IdFolder))
        {
            Directory.Move(entry, Path.Combine(folder.Path, Path.GetFileName(entry)));
        }

        Assert.Equal(LatchState.NotAdopted, JunctionLatch.GetState(folder));
    }
}
