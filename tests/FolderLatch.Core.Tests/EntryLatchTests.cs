namespace FolderLatch.Core.Tests;

/// <summary>
/// <see cref="EntryLatch"/>: settings-free lock/unlock/release for entries of every status, and <see cref="StoreGate"/>.
/// Real NTFS temp trees.
/// </summary>
public sealed class EntryLatchTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    private FolderEntry AdoptedEntry()
    {
        _v2.Adopted();
        var entry = new FolderEntry(_v2.Folder.Path) { Status = FolderStatus.Adopted };
        entry.SetStoreId(_v2.Folder.Id);
        return entry;
    }

    [Fact]
    public void LockEntries_locks_an_adopted_folder_and_Unlock_brings_it_back()
    {
        var entry = AdoptedEntry();
        var result = Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner));

        Assert.True(result.Succeeded, result.Error);
        _v2.AssertLocked(_v2.Folder);
        Assert.Equal(LatchState.Locked, EntryLatch.GetState(entry));

        EntryLatch.Unlock(entry);
        V2Folder.AssertUnlocked(_v2.Folder);
    }

    [Fact]
    public void LockEntries_gives_a_folder_that_is_not_converted_the_old_lock()
    {
        var entry = new FolderEntry(_v2.Folder.Path); // v1 entry, NotAdopted
        var result = Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(LatchState.Locked, Latch.GetState(entry.Path));
        Assert.Equal(0, _v2.Scanner.Calls);

        EntryLatch.Release(entry); // removes the old lock, folder stays where it is
        Assert.Equal(LatchState.Unlocked, Latch.GetState(entry.Path));
    }

    [Fact]
    public void LockEntries_hides_v2_folders_before_the_slow_old_lock()
    {
        // Independent review M3: the old lock walks the whole tree (minutes for a big folder); at sign-out the v2 folders
        // must already be hidden by then. The scan runs after the v2 folders are hidden: the old folder must still be
        // unlocked at that moment, and locked at the end.
        using var other = new TempFolder();
        other.WriteFile("x.txt", "x");
        var old = new FolderEntry(other.Private); // v1 entry, NotAdopted, unlocked
        var entry = AdoptedEntry();
        LatchState? oldStateDuringScan = null;
        var scanner = new CallbackScanner(() => oldStateDuringScan = Latch.GetState(old.Path));

        var results = EntryLatch.LockEntries([old, entry], scanner);

        Assert.Equal(LatchState.Unlocked, oldStateDuringScan);
        Assert.All(results, r => Assert.True(r.Succeeded, r.Error));
        Assert.Equal([old.Path, entry.Path], results.Select(r => r.Path));
        Assert.Equal(LatchState.Locked, Latch.GetState(old.Path));
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(_v2.Folder));
        Latch.Unlock(old.Path);
    }

    private sealed class CallbackScanner(Action onScan) : IShortcutScanner
    {
        public IReadOnlyList<ShortcutTarget> FindTargets(IReadOnlyList<string> realFolderRoots, CancellationToken cancellationToken = default)
        {
            onScan();
            return [];
        }
    }

    [Fact]
    public void LockEntries_skips_a_migrating_entry()
    {
        var entry = AdoptedEntry();
        entry.Status = FolderStatus.Migrating;

        var result = Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner));

        Assert.Null(result.Error);
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(_v2.Folder));
        Assert.Equal(0, _v2.Scanner.Calls);
    }

    [Fact]
    public void LockEntries_skips_missing_entries_and_keeps_their_order()
    {
        var entry = AdoptedEntry();
        var missing = new FolderEntry(@"Q:\Nowhere\Folder");

        var results = EntryLatch.LockEntries([missing, entry], _v2.Scanner);

        Assert.Equal(2, results.Count);
        Assert.Equal(LatchState.Missing, results[0].State);
        Assert.Null(results[0].Error);
        Assert.True(results[1].Succeeded);
    }

    [Fact]
    public void Release_moves_an_adopted_folder_back()
    {
        var entry = AdoptedEntry();
        EntryLatch.LockEntries([entry], _v2.Scanner);

        EntryLatch.Release(entry);

        Assert.False(File.GetAttributes(entry.Path).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("a", File.ReadAllText(Path.Combine(entry.Path, "a.txt")));
        Assert.False(Directory.Exists(_v2.Folder.Store));
    }

    [Fact]
    public void Release_fails_when_the_state_cant_be_read_instead_of_treating_the_folder_as_missing()
    {
        // Independent review L1: a read error counted as Missing, and Remove then forgot a locked, hidden folder.
        var entry = AdoptedEntry();
        EntryLatch.LockEntries([entry], _v2.Scanner);
        using (new FileStream(_v2.Folder.RecordPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => EntryLatch.Release(entry));
        }

        _v2.AssertLocked(_v2.Folder);
        EntryLatch.Release(entry);
        Assert.False(File.GetAttributes(entry.Path).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("a", File.ReadAllText(Path.Combine(entry.Path, "a.txt")));
    }

    [Fact]
    public void Release_is_refused_while_a_file_inside_is_open()
    {
        var entry = AdoptedEntry();
        using (File.OpenRead(Path.Combine(entry.Path, "a.txt")))
        {
            Assert.Throws<IOException>(() => EntryLatch.Release(entry));
        }

        V2Folder.AssertUnlocked(_v2.Folder);
    }

    [Fact]
    public void Unlock_of_a_migrating_entry_is_refused()
    {
        var entry = AdoptedEntry();
        entry.Status = FolderStatus.Migrating;
        Assert.Throws<InvalidOperationException>(() => EntryLatch.Unlock(entry));
    }

    [Fact]
    public void ToDisplay_shows_a_hidden_NeedsRepair_as_Locked_and_a_visible_one_as_Unlocked()
    {
        var entry = AdoptedEntry();
        Assert.Equal(LatchState.Unlocked, EntryLatch.ToDisplay(LatchState.NeedsRepair, entry.Path));
        Assert.Equal(LatchState.Locked, EntryLatch.ToDisplay(LatchState.NeedsRepair, entry.Path + "-gone"));
        Assert.Equal(LatchState.Conflict, EntryLatch.ToDisplay(LatchState.Conflict, entry.Path));
        Assert.True(EntryLatch.NeedsAttention(LatchState.Conflict));
        Assert.False(EntryLatch.NeedsAttention(LatchState.Missing));
    }

    [Theory]
    [InlineData(LatchState.Locked, false, false)]
    [InlineData(LatchState.Missing, false, false)]
    [InlineData(LatchState.Locked, true, true)] // independent review L11: hidden, shown as Locked, but needs a repair
    [InlineData(LatchState.Missing, true, true)]
    [InlineData(LatchState.Unlocked, false, true)]
    [InlineData(LatchState.Conflict, false, true)]
    public void CanLockAll_also_when_a_folder_shown_as_Locked_needs_a_repair(LatchState overall, bool anyNeedsRepair, bool expected)
    {
        Assert.Equal(expected, EntryLatch.CanLockAll(overall, anyNeedsRepair));
    }

    [Fact]
    public void Scan_incomplete_is_reported_until_the_next_full_lock()
    {
        var entry = AdoptedEntry();
        EntryLatch.LockEntries([entry], _v2.Scanner);
        Assert.False(EntryLatch.IsScanIncomplete(entry));

        DenyRecord.AppendState(_v2.Folder.RecordPath, FileIds.GetVolumeGuidPath(_v2.Folder.IdFolder), DenyRecord.Locking);
        DenyRecord.AppendScanIncomplete(_v2.Folder.RecordPath, FileIds.GetVolumeGuidPath(_v2.Folder.IdFolder), 2);
        Assert.True(EntryLatch.IsScanIncomplete(entry));
        Assert.Equal(LatchState.NeedsRepair, EntryLatch.GetState(entry));
        Assert.Equal(LatchState.Locked, EntryLatch.ToDisplay(LatchState.NeedsRepair, entry.Path));
    }

    [Fact]
    public void Unlock_asks_whether_it_is_still_wanted_after_it_got_the_gate()
    {
        // Independent review M5: an unlock that waited for the gate while a sign-out lock held it must not undo that lock.
        var entry = AdoptedEntry();
        EntryLatch.LockEntries([entry], _v2.Scanner);
        var wanted = true;
        bool? unlocked = null;
        Thread unlocker;
        using (StoreGate.TryEnter([entry.Path], TimeSpan.Zero)) // the sign-out lock holds the gate...
        {
            unlocker = new Thread(() => unlocked = EntryLatch.Unlock(entry, () => wanted));
            unlocker.Start();
            Thread.Sleep(100);
            wanted = false; // ...and has run (LockNow counts it) before the unlock gets the gate
        }

        unlocker.Join();
        Assert.False(unlocked);
        _v2.AssertLocked(_v2.Folder);

        Assert.True(EntryLatch.Unlock(entry, () => true));
        V2Folder.AssertUnlocked(_v2.Folder);
    }

    [Fact]
    public void StoreGate_excludes_another_thread_for_folders_with_the_same_parent()
    {
        var a = Path.Combine(_v2.Root, "A");
        var b = Path.Combine(_v2.Root, "B");
        Assert.Equal(StoreGate.NameFor(a), StoreGate.NameFor(b));
        Assert.NotEqual(StoreGate.NameFor(a), StoreGate.NameFor(Path.Combine(_v2.Root, "sub", "A")));

        using var held = StoreGate.TryEnter([a], TimeSpan.Zero);
        Assert.NotNull(held);

        StoreGate? other = null;
        StoreGate? proceeded = null;
        var thread = new Thread(() =>
        {
            other = StoreGate.TryEnter([b], TimeSpan.FromMilliseconds(50));
            proceeded = StoreGate.EnterOrProceed([b], TimeSpan.FromMilliseconds(50));
            proceeded.Dispose();
        });
        thread.Start();
        thread.Join();

        Assert.Null(other);
        Assert.NotNull(proceeded);
    }

    [Fact]
    public void StoreGate_EnterOrProceed_waits_at_most_the_timeout_in_total()
    {
        // Independent review L4: it waited the full timeout for EACH busy store (5 s × up to 10 at sign-out).
        var a = Path.Combine(_v2.Root, "one", "A");
        var b = Path.Combine(_v2.Root, "two", "B");
        Assert.NotEqual(StoreGate.NameFor(a), StoreGate.NameFor(b));
        using var held = StoreGate.TryEnter([a, b], TimeSpan.Zero);
        Assert.NotNull(held);

        long elapsed = 0;
        var thread = new Thread(() =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            StoreGate.EnterOrProceed([a, b], TimeSpan.FromMilliseconds(400)).Dispose();
            elapsed = watch.ElapsedMilliseconds;
        });
        thread.Start();
        thread.Join();

        Assert.InRange(elapsed, 350, 700); // not 800 (400 per store)
    }

    [Fact]
    public void StoreGate_is_free_again_after_dispose()
    {
        var path = Path.Combine(_v2.Root, "A");
        StoreGate.TryEnter([path], TimeSpan.Zero)!.Dispose();

        StoreGate? again = null;
        var thread = new Thread(() =>
        {
            again = StoreGate.TryEnter([path], TimeSpan.Zero);
            again?.Dispose();
        });
        thread.Start();
        thread.Join();
        Assert.NotNull(again);
    }
}
