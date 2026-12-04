namespace FolderLatch.Core.Tests;

/// <summary>
/// An adopted folder put back by hand (docs/RECOVERY.md 2.3 A) while FolderLatch still lists it: honest state
/// (NotAdopted, "needs attention"), Remove forgets it and cleans up only FolderLatch's own files, Lock all does not report
/// success, a partly put back folder is refused and nothing is deleted, and the app's reset adopts it again.
/// Real NTFS temp trees.
/// </summary>
public sealed class PutBackTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    private AdoptedFolder Folder => _v2.Folder;

    private FolderEntry Entry()
    {
        var entry = new FolderEntry(Folder.Path) { Status = FolderStatus.Adopted };
        entry.SetStoreId(Folder.Id);
        return entry;
    }

    /// <summary>RECOVERY 2.2 + 2.3 A exactly: remove the blocks, move the id folder back, delete the record and origin.</summary>
    private void PutBackFollowingRecovery()
    {
        DenyAce.Set(Folder.Store, DenyAce.FolderMask, add: false);
        DenyAce.Set(Folder.IdFolder, DenyAce.FolderMask, add: false);
        foreach (var target in V2Folder.TargetNames)
        {
            DenyAce.Set(Path.Combine(Folder.IdFolder, target), DenyAce.MaskFor(Directory.Exists(Path.Combine(Folder.IdFolder, target))), add: false);
        }

        Directory.Move(Folder.IdFolder, Folder.Path);
        File.Delete(Folder.RecordPath);
        File.Delete(Folder.OriginPath);
    }

    /// <summary>The id folder moved back with every deny still on it and the record left in the store.</summary>
    private void PutBackSkippingTheBlocks() => Directory.Move(Folder.IdFolder, Folder.Path);

    /// <summary>The folder's contents moved out of an unlocked id folder into a new folder at the old path.</summary>
    private void MoveContentsBack(bool all = true)
    {
        Junction.Remove(Folder.Path);
        Directory.CreateDirectory(Folder.Path);
        foreach (var item in Directory.EnumerateFileSystemEntries(Folder.IdFolder).ToList())
        {
            if (!all && Path.GetFileName(item) != "a.txt")
            {
                continue;
            }

            var to = Path.Combine(Folder.Path, Path.GetFileName(item));
            if (Directory.Exists(item))
            {
                Directory.Move(item, to);
            }
            else
            {
                File.Move(item, to);
            }
        }
    }

    private void AssertUserFolderIntact()
    {
        Assert.False(File.GetAttributes(Folder.Path).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("a", File.ReadAllText(Path.Combine(Folder.Path, "a.txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(Folder.Path, "sub", "b.txt")));
        Assert.Equal("c", File.ReadAllText(Path.Combine(Folder.Path, "dir", "c.txt")));
        Assert.Equal("other", File.ReadAllText(Path.Combine(Folder.Path, "other.txt")));
        Assert.Empty(V2Folder.FilesWithV2Deny(Folder.Path));
    }

    private void AssertNothingOfFolderLatchLeft()
    {
        Assert.False(Directory.Exists(Folder.IdFolder));
        Assert.False(File.Exists(Folder.RecordPath));
        Assert.False(File.Exists(Folder.OriginPath));
        Assert.False(Directory.Exists(Folder.Store));
    }

    [Fact]
    public void PutBackFollowingRecovery_ReadsNotAdopted_AndRemoveForgetsIt()
    {
        _v2.Locked();
        PutBackFollowingRecovery();
        var entry = Entry();

        Assert.Equal(LatchState.NotAdopted, JunctionLatch.GetState(Folder));
        Assert.Equal(LatchState.NotAdopted, EntryLatch.GetState(entry));
        Assert.True(EntryLatch.NeedsAttention(EntryLatch.ToDisplay(EntryLatch.GetState(entry), entry.Path)));

        EntryLatch.Release(entry);

        AssertUserFolderIntact();
        AssertNothingOfFolderLatchLeft();
    }

    [Fact]
    public void PutBackWithTheDeniesStillOn_RemoveLiftsEveryDeny_AndKeepsEveryFile()
    {
        _v2.Locked();
        PutBackSkippingTheBlocks();
        Assert.True(DenyAce.Has(Folder.Path, DenyAce.FolderMask));
        Assert.True(DenyAce.Has(Path.Combine(Folder.Path, "a.txt"), DenyAce.FileMask));
        var entry = Entry();
        Assert.Equal(LatchState.NotAdopted, EntryLatch.GetState(entry));

        EntryLatch.Release(entry);

        AssertUserFolderIntact();
        AssertNothingOfFolderLatchLeft();
    }

    [Fact]
    public void PutBackWithTheDeniesStillOn_ATargetMovedOutIsNeverTouched()
    {
        _v2.Locked();
        PutBackSkippingTheBlocks();
        DenyAce.Set(Folder.Path, DenyAce.FolderMask, add: false);
        var outside = Path.Combine(_v2.Root, "moved-out.txt");
        File.Move(Path.Combine(Folder.Path, "a.txt"), outside); // keeps its file ID and its deny
        var before = Convert.ToHexString(FileIds.GetSecurity(outside));

        JunctionLatch.Release(Folder);

        Assert.Equal(before, Convert.ToHexString(FileIds.GetSecurity(outside)));
        Assert.Empty(V2Folder.FilesWithV2Deny(Folder.Path));
        AssertNothingOfFolderLatchLeft();
        DenyAce.Set(outside, DenyAce.FileMask, add: false);
    }

    [Fact]
    public void ContentsMovedBack_EmptyIdFolderLeft_ReadsNotAdopted_AndRemoveDeletesOnlyTheEmptyIdFolder()
    {
        _v2.Adopted();
        MoveContentsBack();
        Assert.True(Directory.Exists(Folder.IdFolder));
        var entry = Entry();

        Assert.Equal(LatchState.NotAdopted, JunctionLatch.GetState(Folder));
        Assert.Equal(LatchState.NotAdopted, EntryLatch.GetState(entry));
        var lockResult = Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner));
        Assert.False(lockResult.Succeeded);
        Assert.Equal(JunctionLatch.NotAdoptedMessage, lockResult.Error);

        EntryLatch.Release(entry);

        AssertUserFolderIntact();
        AssertNothingOfFolderLatchLeft();
    }

    [Fact]
    public void PartlyPutBack_IsAConflict_RemoveIsRefused_AndNothingIsDeleted()
    {
        _v2.Adopted();
        MoveContentsBack(all: false);
        var entry = Entry();

        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(Folder));
        Assert.Equal(LatchState.Conflict, EntryLatch.GetState(entry));
        var ex = Assert.Throws<IOException>(() => EntryLatch.Release(entry));
        Assert.Equal(EntryLatch.ConflictReleaseMessage, ex.Message);
        Assert.Throws<IOException>(() => JunctionLatch.Release(Folder));
        Assert.Equal("b", File.ReadAllText(Path.Combine(Folder.IdFolder, "sub", "b.txt")));
        Assert.NotNull(Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner)).Error);

        // Nothing at the path is touched; what is still in the store is locked again (toward Locked, 2.0.2).
        Assert.Equal("a", File.ReadAllText(Path.Combine(Folder.Path, "a.txt")));
        Assert.Empty(V2Folder.FilesWithV2Deny(Folder.Path));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(Folder.IdFolder));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(Folder.IdFolder, "sub", "b.txt")));
        Assert.Equal("other", File.ReadAllText(Path.Combine(Folder.IdFolder, "other.txt")));
        Assert.True(File.Exists(Folder.OriginPath));
    }

    [Fact]
    public void LockEntries_DoesNotReportSuccessForAPutBackFolder_AndLeavesItAlone()
    {
        _v2.Locked();
        PutBackFollowingRecovery();
        var entry = Entry();
        var calls = _v2.Scanner.Calls;

        var result = Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner));

        Assert.False(result.Succeeded);
        Assert.Equal(LatchState.NotAdopted, result.State);
        Assert.Equal(JunctionLatch.NotAdoptedMessage, result.Error);
        Assert.Equal(calls, _v2.Scanner.Calls);
        AssertUserFolderIntact();
    }

    [Fact]
    public void ResetPutBack_ThenConvert_AdoptsItAgain_AndItLocks()
    {
        _v2.Locked();
        PutBackSkippingTheBlocks();
        var store = new SettingsStoreV3(Path.Combine(_v2.Root, "app", SettingsStoreV3.FileName));
        var entry = Entry();
        var settings = new LatchSettings { Folders = [entry] };
        settings.SetCode(UnlockCode.Create("1234", 1_000));

        Assert.True(FolderMigration.ResetPutBack(settings, entry, store));

        Assert.Equal(FolderStatus.NotAdopted, entry.Status);
        Assert.Equal(FolderStatus.NotAdopted, store.Load()!.Folders.Single().Status);
        Assert.Equal(LatchState.Unlocked, EntryLatch.GetState(entry));
        AssertUserFolderIntact();
        AssertNothingOfFolderLatchLeft();
        Assert.False(FolderMigration.ResetPutBack(settings, entry, store)); // nothing more to do

        Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(settings, entry, store));
        var folder = entry.ToAdoptedFolder()!;
        V2Folder.AssertUnlocked(folder);
        Assert.True(Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner)).Succeeded);
        Assert.Equal(LatchState.Locked, EntryLatch.GetState(entry));
        EntryLatch.Unlock(entry);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void ResetPutBack_LeavesOtherEntriesAlone()
    {
        _v2.Adopted();
        var store = new SettingsStoreV3(Path.Combine(_v2.Root, "app", SettingsStoreV3.FileName));
        var entry = Entry();
        var settings = new LatchSettings { Folders = [entry] };

        Assert.False(FolderMigration.ResetPutBack(settings, entry, store));
        Assert.Equal(FolderStatus.Adopted, entry.Status);
        Assert.False(File.Exists(store.SettingsPath));
        V2Folder.AssertUnlocked(Folder);
    }
}
