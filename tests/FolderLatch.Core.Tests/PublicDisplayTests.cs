namespace FolderLatch.Core.Tests;

/// <summary>
/// What the app shows BEFORE the code (<see cref="EntryLatch.ToPublic"/>: tray, balloons, start screen, Lock all enabled)
/// and AFTER it (<see cref="EntryLatch.ToDisplay"/>: folder list, Settings). Before the code only Locked, Unlocked or
/// Missing; after it the real state with "needs attention".
/// </summary>
public sealed class PublicDisplayTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    private string Gone => _v2.Folder.Path + "-gone";

    [Fact]
    public void ToPublic_maps_every_state_to_Locked_Unlocked_or_Missing()
    {
        var folder = _v2.Adopted(); // our junction at the path: the data is reachable there
        var path = folder.Path;

        Assert.Equal(LatchState.Unlocked, EntryLatch.ToPublic(LatchState.Unlocked, path));
        Assert.Equal(LatchState.Locked, EntryLatch.ToPublic(LatchState.Locked, Gone));
        Assert.Equal(LatchState.Missing, EntryLatch.ToPublic(LatchState.Missing, Gone));
        Assert.Equal(LatchState.Unlocked, EntryLatch.ToPublic(LatchState.NotAdopted, path)); // put back by hand: a normal folder
        Assert.Equal(LatchState.Locked, EntryLatch.ToPublic(LatchState.Conflict, path)); // the item at the path is not the folder
        Assert.Equal(LatchState.Unlocked, EntryLatch.ToPublic(LatchState.NeedsRepair, path));
        Assert.Equal(LatchState.Locked, EntryLatch.ToPublic(LatchState.NeedsRepair, Gone));
        Assert.Equal(LatchState.Unlocked, EntryLatch.ToPublic(LatchState.NeedsRecovery, path)); // junction into its store
        Assert.Equal(LatchState.Locked, EntryLatch.ToPublic(LatchState.NeedsRecovery, Gone));

        foreach (var state in Enum.GetValues<LatchState>())
        {
            Assert.Contains(EntryLatch.ToPublic(state, path), new[] { LatchState.Locked, LatchState.Unlocked, LatchState.Missing });
            Assert.False(EntryLatch.NeedsAttention(EntryLatch.ToPublic(state, path)));
            Assert.False(EntryLatch.NeedsAttention(EntryLatch.ToPublic(state, Gone)));
        }
    }

    [Fact]
    public void ToPublic_NeedsRecovery_with_a_real_folder_at_the_path_is_Locked()
    {
        Directory.CreateDirectory(Gone); // not a junction into the store
        Assert.Equal(LatchState.Locked, EntryLatch.ToPublic(LatchState.NeedsRecovery, Gone));
    }

    [Theory]
    [InlineData(new[] { LatchState.Locked, LatchState.Conflict }, LatchState.Locked)]
    [InlineData(new[] { LatchState.Locked, LatchState.NeedsRecovery }, LatchState.Locked)]
    [InlineData(new[] { LatchState.Conflict }, LatchState.Locked)]
    [InlineData(new[] { LatchState.Locked, LatchState.NotAdopted }, LatchState.Unlocked)]
    [InlineData(new[] { LatchState.Missing, LatchState.Conflict }, LatchState.Locked)]
    [InlineData(new[] { LatchState.Missing }, LatchState.Missing)]
    [InlineData(new[] { LatchState.Unlocked, LatchState.Conflict }, LatchState.Unlocked)]
    public void Before_the_code_the_tray_shows_only_Locked_Unlocked_or_Missing(LatchState[] raw, LatchState expected)
    {
        var overall = EntryLatch.Combine(raw.Select(s => EntryLatch.ToPublic(s, Gone)));
        Assert.Equal(expected, overall);
    }

    [Theory]
    [InlineData(new[] { LatchState.Locked, LatchState.Conflict }, false)]
    [InlineData(new[] { LatchState.Locked, LatchState.NeedsRecovery }, false)]
    [InlineData(new[] { LatchState.Locked, LatchState.NeedsRepair }, false)] // hidden: repaired in the background, no sign
    [InlineData(new[] { LatchState.Missing, LatchState.Conflict }, false)]
    [InlineData(new[] { LatchState.Locked, LatchState.NotAdopted }, true)]
    [InlineData(new[] { LatchState.Locked, LatchState.Unlocked }, true)]
    public void Before_the_code_Lock_all_is_enabled_only_when_a_folder_shows_Unlocked(LatchState[] raw, bool expected)
    {
        var overall = EntryLatch.Combine(raw.Select(s => EntryLatch.ToPublic(s, Gone)));
        Assert.Equal(expected, EntryLatch.CanLockAll(overall, anyNeedsRepair: false));
    }

    [Fact]
    public void After_the_code_the_real_state_shows_as_before()
    {
        foreach (var state in new[] { LatchState.Conflict, LatchState.NotAdopted, LatchState.NeedsRecovery })
        {
            Assert.Equal(state, EntryLatch.ToDisplay(state, Gone));
            Assert.True(EntryLatch.NeedsAttention(state));
            Assert.Equal(LatchState.Conflict, EntryLatch.Combine([LatchState.Locked, state])); // "needs attention"
            Assert.True(EntryLatch.CanLockAll(EntryLatch.Combine([LatchState.Locked, state]), anyNeedsRepair: false));
        }

        Assert.True(EntryLatch.CanLockAll(LatchState.Locked, anyNeedsRepair: true)); // independent review L11, after the code
        Assert.Equal(LatchState.Unlocked, EntryLatch.Combine([LatchState.Conflict, LatchState.Unlocked]));
    }

    [Fact]
    public void Lock_all_failures_before_the_code_count_only_folders_that_still_show_Unlocked()
    {
        var folder = _v2.Adopted();
        LockResult[] results =
        [
            new(Gone, LatchState.Conflict, "Something else is now at this path."),
            new(Gone, LatchState.NeedsRepair, "The folder is hidden, but looking for shortcuts to it failed."),
            new(Gone, LatchState.NeedsRecovery, "Can't open its storage."),
            new(folder.Path, LatchState.Unlocked, "Close programs using this folder."),
            new(folder.Path, LatchState.NotAdopted, JunctionLatch.NotAdoptedMessage),
            new(Gone, LatchState.Locked, null),
        ];

        Assert.Equal(2, EntryLatch.CountVisibleFailures(results));
    }

    [Fact]
    public void Conversion_failures_are_row_notes_that_say_what_happened_and_what_happens_next()
    {
        // Shown only on the folder's row after the code (no tray message before the code).
        var notUpdated = EntryLatch.NotUpdatedNote("Close programs using this folder.");
        Assert.StartsWith("Not updated to the new lock yet", notUpdated, StringComparison.Ordinal);
        Assert.Contains("next start", notUpdated, StringComparison.Ordinal);
        Assert.EndsWith("Close programs using this folder.", notUpdated, StringComparison.Ordinal);

        var notFinished = EntryLatch.UpdateNotFinishedNote("2 item(s) inside could not be updated.");
        Assert.Contains("did not finish", notFinished, StringComparison.Ordinal); // functional test s6 looks for it
        Assert.Contains("stays locked", notFinished, StringComparison.Ordinal);
        Assert.EndsWith("2 item(s) inside could not be updated.", notFinished, StringComparison.Ordinal);
        Assert.DoesNotContain(_v2.Folder.Path, notUpdated + notFinished, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Migrating_entry_with_an_empty_folder_at_its_path_shows_Locked_and_nothing_is_removed()
    {
        // Independent review (2.0.2) B8: it displayed Unlocked while hidden.
        var folder = _v2.Locked();
        var entry = new FolderEntry(folder.Path) { Status = FolderStatus.Migrating };
        entry.SetStoreId(folder.Id);
        Directory.CreateDirectory(folder.Path);

        var state = EntryLatch.GetState(entry);
        Assert.Equal(LatchState.Conflict, state);
        Assert.Equal(LatchState.Locked, EntryLatch.ToPublic(state, entry.Path));
        Assert.False(EntryLatch.NeedsHiding(entry)); // never during a conversion
        Assert.True(EntryLatch.IsEmptyFolderAtPath(entry));

        var result = Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner));

        Assert.Equal(LatchState.Conflict, result.State);
        Assert.True(Directory.Exists(folder.Path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(folder.Path));
        Directory.Delete(folder.Path);
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void LockEntries_with_an_empty_folder_at_the_path_locks_the_data_and_leaves_the_folder()
    {
        var folder = _v2.Adopted();
        var entry = new FolderEntry(folder.Path) { Status = FolderStatus.Adopted };
        entry.SetStoreId(folder.Id);
        Junction.Remove(folder.Path);
        Directory.CreateDirectory(folder.Path);
        Assert.True(EntryLatch.NeedsHiding(entry));

        var result = Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner));

        Assert.Equal(LatchState.Conflict, result.State);
        Assert.Equal(0, EntryLatch.CountVisibleFailures([result]));
        Assert.False(EntryLatch.NeedsHiding(entry));
        Assert.True(Directory.Exists(folder.Path));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder.IdFolder));
        Directory.Delete(folder.Path);
        _v2.AssertLocked(folder);
    }
}
