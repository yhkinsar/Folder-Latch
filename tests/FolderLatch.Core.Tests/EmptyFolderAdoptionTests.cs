namespace FolderLatch.Core.Tests;

/// <summary>
/// Adopting an EMPTY folder cut off at A5 (2.0.2, independent review M3): the id folder is empty and an empty folder is
/// at the path again. It was stuck (shown Unlocked, every lock "could not lock"); now the next adoption removes only
/// FolderLatch's own empty id folder and adopts the folder at the path as a new one.
/// </summary>
public sealed class EmptyFolderAdoptionTests : IDisposable
{
    private readonly TempFolder _temp = new(); // Private is empty
    private readonly SettingsStoreV3 _store;

    public EmptyFolderAdoptionTests() => _store = new SettingsStoreV3(Path.Combine(_temp.Root, "app", SettingsStoreV3.FileName));

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Empty_folder_cut_at_A5_is_adopted_again_then_locks()
    {
        var settings = new LatchSettings { Folders = [new FolderEntry(_temp.Private)] };
        settings.SetCode(UnlockCode.Create("1234", 1_000));
        var entry = settings.Folders[0];
        Assert.Throws<CutOff>(() => FolderMigration.Convert(settings, entry, _store, V2Folder.StopAt("A4")));
        Directory.CreateDirectory(_temp.Private); // the junction's CreateDirectoryW ran, the reparse write did not
        var folder = entry.ToAdoptedFolder()!;
        Assert.Equal(FolderStatus.Pending, entry.Status);
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.IdFolder));
        Assert.Equal(LatchState.NotAdopted, JunctionLatch.GetState(folder));
        Assert.True(EntryLatch.NeedsAdoption(entry)); // the app converts it before locking

        Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(settings, entry, _store));

        var adopted = entry.ToAdoptedFolder()!;
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(adopted));
        Assert.True(Junction.PointsTo(_temp.Private, adopted.IdFolder));
        Assert.False(EntryLatch.NeedsAdoption(entry));
        var result = Assert.Single(EntryLatch.LockEntries([entry], new FakeScanner()));
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(LatchState.Locked, EntryLatch.GetState(entry));
        EntryLatch.Unlock(entry);
        Assert.Equal(LatchState.Unlocked, EntryLatch.GetState(entry));
    }

    [Fact]
    public void A_folder_with_files_at_the_path_and_an_empty_id_folder_is_adopted_again_without_touching_the_files()
    {
        var settings = new LatchSettings { Folders = [new FolderEntry(_temp.Private)] };
        settings.SetCode(UnlockCode.Create("1234", 1_000));
        var entry = settings.Folders[0];
        Assert.Throws<CutOff>(() => FolderMigration.Convert(settings, entry, _store, V2Folder.StopAt("A4")));
        Directory.CreateDirectory(_temp.Private);
        _temp.WriteFile("new.txt", "new");

        Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(settings, entry, _store));

        Assert.Equal("new", File.ReadAllText(Path.Combine(_temp.Private, "new.txt"))); // through the junction
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(entry.ToAdoptedFolder()!));
    }
}
