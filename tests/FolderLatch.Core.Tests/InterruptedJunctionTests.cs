namespace FolderLatch.Core.Tests;

/// <summary>
/// Something at a latched folder's path that is not our junction (independent review L5 and the 2.0.2 owner decision):
/// <see cref="Junction.Create"/> makes the folder first and writes the reparse point next, so a kill in between (adopt A5,
/// unlock U3, the release roll-back) leaves an EMPTY real folder at the old path while the id folder holds the data. That
/// is a Conflict like anything else at the path: FolderLatch NEVER removes or changes anything at the path. Its data is
/// still locked silently where it is (id-folder deny, record, target denies), toward Locked only.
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

    /// <summary>The empty folder is still there, untouched (a real folder, nothing inside).</summary>
    private static void AssertEmptyFolderLeftAlone(AdoptedFolder folder)
    {
        var attributes = File.GetAttributes(folder.Path);
        Assert.True(attributes.HasFlag(FileAttributes.Directory));
        Assert.False(attributes.HasFlag(FileAttributes.ReparsePoint));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.Path));
    }

    /// <summary>The data is locked where it is: store and id folder unlistable, every target denied, record finished.</summary>
    private static void AssertDataHidden(AdoptedFolder folder)
    {
        Assert.False(JunctionLatch.NeedsHiding(folder));
        Assert.Equal(DenyRecord.Locked, DenyRecord.Read(folder.RecordPath)?.LastState);
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder.Store));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder.IdFolder));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "a.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "sub", "b.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(Path.Combine(folder.IdFolder, "dir")));
    }

    [Fact]
    public void CutOffWhileUnlocked_IsAConflict_DataLockedSilently_PathNeverTouched()
    {
        var folder = _v2.Adopted();
        CutOffJunction(folder); // e.g. the release roll-back cut off: no deny, no record, data reachable by its real path

        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder));
        Assert.True(JunctionLatch.IsEmptyFolderAtPath(folder));
        Assert.True(JunctionLatch.NeedsHiding(folder));

        Assert.Equal(LatchState.Conflict, JunctionLatch.Repair(folder, _v2.Scanner));

        AssertEmptyFolderLeftAlone(folder);
        AssertDataHidden(folder);

        // The owner deletes the empty folder (after the code the list says so): plainly Locked, nothing else to do.
        Directory.Delete(folder.Path);
        _v2.AssertLocked(folder);
        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void CutOffDuringUnlock_IsAConflict_TargetsDeniedAgain_UnlockRefused()
    {
        // U3 cut off: target denies already removed, record "unlocking", id folder still denied (unlistable).
        var folder = _v2.Locked();
        Assert.Throws<CutOff>(() => JunctionLatch.Unlock(folder, V2Folder.StopAt("U2")));
        Directory.CreateDirectory(folder.Path);

        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder));
        Assert.True(JunctionLatch.NeedsHiding(folder));
        Assert.Throws<IOException>(() => JunctionLatch.Unlock(folder));
        AssertEmptyFolderLeftAlone(folder);

        Assert.Throws<IOException>(() => JunctionLatch.Lock(folder, _v2.Scanner)); // locks the data, reports the conflict
        AssertEmptyFolderLeftAlone(folder);
        AssertDataHidden(folder);

        Directory.Delete(folder.Path);
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void CutOffAtAdopt_AdoptRefused_DataLocked_ThenAdoptFinishesHidden()
    {
        var folder = _v2.Adopted();
        CutOffJunction(folder); // A5 cut off: the id folder has no deny and no record yet

        Assert.Throws<IOException>(() => JunctionLatch.Adopt(folder)); // the app resumes a Pending entry this way
        AssertEmptyFolderLeftAlone(folder);
        Assert.Equal(LatchState.Conflict, JunctionLatch.Repair(folder, _v2.Scanner));
        AssertDataHidden(folder);

        Directory.Delete(folder.Path);
        JunctionLatch.Adopt(folder); // hidden since the cut: no junction (it would only show the folder until the next repair)
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void CutOffAtTheReleaseRollBack_ReleaseRefused_NothingAtThePathChanges()
    {
        var folder = _v2.Adopted();
        CutOffJunction(folder);

        Assert.Throws<IOException>(() => JunctionLatch.Release(folder));

        AssertEmptyFolderLeftAlone(folder);
        Assert.True(Directory.Exists(folder.IdFolder));
    }

    [Fact]
    public void ANonEmptyFolderAtThePath_StaysAConflict_AndIsNeverRemoved()
    {
        var folder = _v2.Locked();
        Directory.CreateDirectory(folder.Path);
        File.WriteAllText(Path.Combine(folder.Path, "mine.txt"), "mine");

        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder));
        Assert.False(JunctionLatch.IsEmptyFolderAtPath(folder));
        Assert.False(JunctionLatch.NeedsHiding(folder)); // the data is still locked
        Assert.Throws<IOException>(() => JunctionLatch.Lock(folder, _v2.Scanner));
        Assert.Throws<IOException>(() => JunctionLatch.Adopt(folder));
        Assert.Throws<IOException>(() => JunctionLatch.Unlock(folder));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder.Path, "mine.txt")));

        Directory.Delete(folder.Path, recursive: true);
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void Unlock_ChecksThePathBeforeAnyChange()
    {
        // Independent review (2.0.2) B6: the target denies were removed (U2) before U3 found the path occupied.
        var folder = _v2.Locked();
        var recordBefore = File.ReadAllText(folder.RecordPath);
        File.WriteAllText(folder.Path, "a file where the folder was");

        Assert.Throws<IOException>(() => JunctionLatch.Unlock(folder));

        Assert.Equal(recordBefore, File.ReadAllText(folder.RecordPath)); // no "unlocking" line
        Assert.False(JunctionLatch.NeedsHiding(folder));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "a.txt")));
        File.Delete(folder.Path);
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void SomethingAppearsAtThePathDuringUnlock_U3LeavesItAlone_FolderStaysHidden_RepairDeniesAgain()
    {
        var folder = _v2.Locked();
        Action<string> appearsAfterU2 = step =>
        {
            if (step == "U2")
            {
                Directory.CreateDirectory(folder.Path); // made by someone else between the check and U3
            }
        };

        Assert.Throws<IOException>(() => JunctionLatch.Unlock(folder, appearsAfterU2));

        AssertEmptyFolderLeftAlone(folder);
        Assert.Equal(DenyRecord.Unlocking, DenyRecord.Read(folder.RecordPath)?.LastState);
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder.IdFolder)); // still unlistable
        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder));
        Assert.True(JunctionLatch.NeedsHiding(folder)); // its targets lost their deny at U2

        Assert.Equal(LatchState.Conflict, JunctionLatch.Repair(folder, _v2.Scanner));
        AssertDataHidden(folder);
        Directory.Delete(folder.Path);
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void Junction_Remove_with_an_expected_target_leaves_a_junction_that_points_elsewhere()
    {
        var folder = _v2.Adopted();
        var elsewhere = Path.Combine(_v2.Root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Junction.Remove(folder.Path, folder.IdFolder);
        Junction.Create(folder.Path, elsewhere);

        Assert.Throws<IOException>(() => Junction.Remove(folder.Path, folder.IdFolder));

        Assert.True(Junction.PointsTo(folder.Path, elsewhere));
        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder)); // not ours: a conflict, left alone
        Assert.Throws<IOException>(() => JunctionLatch.Lock(folder, _v2.Scanner));
        Assert.True(Junction.PointsTo(folder.Path, elsewhere));
        Junction.Remove(folder.Path);
    }

    [Fact]
    public void Hard_link_names_that_cant_be_read_count_as_an_error_not_as_deleted()
    {
        // Independent review (2.0.2) L4: a not-found from FindFirstFileNameW counted as "deleted": the record went, the deny stayed.
        Assert.Throws<IOException>(() => JunctionLatch.HasNameInsideForTest(Path.Combine(_v2.Root, "gone.txt"), _v2.Root));
    }

    [Fact]
    public void The_silent_repair_covers_NeedsRepair_and_a_Conflict_whose_data_is_not_locked_only()
    {
        var folder = _v2.Adopted();
        var entry = new FolderEntry(folder.Path) { Status = FolderStatus.Adopted };
        entry.SetStoreId(folder.Id);
        Assert.False(EntryLatch.NeedsSilentRepair(entry, LatchState.Unlocked));

        CutOffJunction(folder); // Conflict, data reachable
        Assert.True(EntryLatch.NeedsSilentRepair(entry, EntryLatch.GetState(entry)));
        entry.Status = FolderStatus.Migrating;
        Assert.False(EntryLatch.NeedsSilentRepair(entry, LatchState.Conflict)); // never during a conversion
        entry.Status = FolderStatus.Adopted;

        JunctionLatch.Repair(folder, _v2.Scanner);
        Assert.False(EntryLatch.NeedsSilentRepair(entry, EntryLatch.GetState(entry))); // data locked: nothing more to do
        Assert.True(EntryLatch.NeedsSilentRepair(entry, LatchState.NeedsRepair));
        Directory.Delete(folder.Path);
    }

    [Fact]
    public void LockAll_ConflictWithHiddenData_WritesNothing()
    {
        var folder = _v2.Locked();
        Directory.CreateDirectory(folder.Path);
        var recordBefore = File.ReadAllText(folder.RecordPath);
        var calls = _v2.Scanner.Calls;

        var result = Assert.Single(JunctionLatch.LockAll([folder], _v2.Scanner));

        Assert.Equal(LatchState.Conflict, result.State);
        Assert.NotNull(result.Error);
        Assert.Equal(recordBefore, File.ReadAllText(folder.RecordPath));
        Assert.Equal(calls, _v2.Scanner.Calls);
        AssertEmptyFolderLeftAlone(folder);
        Directory.Delete(folder.Path);
    }

    [Fact]
    public void LockAll_ConflictWithReachableData_LocksTheDataOnly()
    {
        var folder = _v2.Adopted();
        CutOffJunction(folder);

        var result = Assert.Single(JunctionLatch.LockAll([folder], _v2.Scanner));

        Assert.Equal(LatchState.Conflict, result.State);
        Assert.NotNull(result.Error);
        Assert.False(result.Succeeded);
        AssertEmptyFolderLeftAlone(folder);
        AssertDataHidden(folder);
        Directory.Delete(folder.Path);
        _v2.AssertLocked(folder);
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
