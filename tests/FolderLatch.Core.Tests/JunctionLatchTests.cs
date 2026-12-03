namespace FolderLatch.Core.Tests;

/// <summary>Lock v2 on real NTFS in %TEMP%: adopt, lock, unlock, release.</summary>
public sealed class JunctionLatchTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    [Fact]
    public void Adopt_MovesTheFolderIntoTheStore_AndLeavesAJunction()
    {
        var folder = _v2.Adopted();

        V2Folder.AssertUnlocked(folder);
        Assert.Equal(Path.Combine(_v2.Root, ".folderlatch-store", folder.Id), folder.IdFolder);
        Assert.True(File.GetAttributes(folder.Store).HasFlag(FileAttributes.Hidden | FileAttributes.System));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder.Store));
        Assert.Equal(folder.Path + "\r\n", File.ReadAllText(folder.OriginPath));
        Assert.Equal("other", File.ReadAllText(Path.Combine(folder.Path, "other.txt")));
    }

    [Fact]
    public void Lock_HidesTheFolder_AndDeniesEveryTarget()
    {
        var folder = _v2.Adopted();

        var report = JunctionLatch.Lock(folder, _v2.Scanner);

        _v2.AssertLocked(folder);
        Assert.Equal(3, report.Targets);
        Assert.Equal(3, report.NewlyRecorded);
        Assert.Equal(3, report.DeniesWritten);
        Assert.Equal([folder.IdFolder], _v2.Scanner.RootsSeen.Single());
        var record = DenyRecord.Read(folder.RecordPath)!;
        Assert.Equal(DenyRecord.Locked, record.LastState);
        Assert.Equal(FileIds.GetVolumeGuidPath(folder.IdFolder), record.Volume);
        Assert.Equal(3, record.Targets.Count);
        Assert.Equal([false, false, true], record.Targets.Select(t => t.IsDirectory));
    }

    [Fact]
    public void Unlock_RestoresEverything_AndLeavesNoAce()
    {
        var folder = _v2.Locked();

        var report = JunctionLatch.Unlock(folder);

        V2Folder.AssertUnlocked(folder);
        Assert.Equal(3, report.DeniesWritten);
    }

    [Fact]
    public void Unlock_WhenTheRecordCantBeDeleted_FailsInsteadOfReportingUnlocked()
    {
        // Independent review L9: the delete was swallowed, the unlock reported success and the folder read NeedsRepair,
        // so the worker locked it again right after "Unlocked".
        var folder = _v2.Locked();
        using (new FileStream(folder.RecordPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            Assert.Throws<IOException>(() => JunctionLatch.Unlock(folder));
        }

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void LockUnlock_Cycles_KeepWorking()
    {
        var folder = _v2.Adopted();
        for (var i = 0; i < 3; i++)
        {
            JunctionLatch.Lock(folder, _v2.Scanner);
            _v2.AssertLocked(folder);
            JunctionLatch.Unlock(folder);
            V2Folder.AssertUnlocked(folder);
        }
    }

    [Fact]
    public void LockingALockedFolder_WritesNothing_AndDoesNotScan()
    {
        var folder = _v2.Locked();
        var record = new FileInfo(folder.RecordPath);
        var before = (record.Length, record.LastWriteTimeUtc, Directory.GetLastWriteTimeUtc(folder.Store),
            Convert.ToHexString(FileIds.GetSecurity(folder.IdFolder)), Convert.ToHexString(FileIds.GetSecurity(folder.Store)));
        var scans = _v2.Scanner.Calls;

        var report = JunctionLatch.Lock(folder, _v2.Scanner);
        var all = JunctionLatch.LockAll([folder], _v2.Scanner);

        Assert.True(report.NothingToDo);
        Assert.True(Assert.Single(all).Succeeded);
        Assert.Equal(scans, _v2.Scanner.Calls);
        record.Refresh();
        Assert.Equal(before, (record.Length, record.LastWriteTimeUtc, Directory.GetLastWriteTimeUtc(folder.Store),
            Convert.ToHexString(FileIds.GetSecurity(folder.IdFolder)), Convert.ToHexString(FileIds.GetSecurity(folder.Store))));
    }

    [Fact]
    public void UnlockingAnUnlockedFolder_DoesNothing()
    {
        var folder = _v2.Adopted();

        Assert.True(JunctionLatch.Unlock(folder).NothingToDo);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void Release_FromLocked_PutsTheFolderBack_AndRemovesTheStore()
    {
        var file = Path.Combine(_v2.Folder.Path, "a.txt");
        var written = File.GetLastWriteTimeUtc(file);
        var count = Directory.GetFileSystemEntries(_v2.Folder.Path, "*", SearchOption.AllDirectories).Length;
        var folder = _v2.Locked();

        JunctionLatch.Release(folder);

        Assert.False(File.GetAttributes(folder.Path).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        Assert.Equal(count, Directory.GetFileSystemEntries(folder.Path, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.Path));
        Assert.False(Directory.Exists(folder.Store));
        Assert.Equal(LatchState.NotAdopted, JunctionLatch.GetState(folder));
        Assert.Equal(LatchState.Unlocked, Latch.GetState(folder.Path));
    }

    [Fact]
    public void Adopt_IsRefusedWhileAFileInsideIsOpen_AndChangesNothing()
    {
        using (File.OpenRead(Path.Combine(_v2.Folder.Path, "sub", "b.txt")))
        {
            var ex = Assert.Throws<IOException>(() => JunctionLatch.Adopt(_v2.Folder));
            Assert.Contains("Close programs", ex.Message, StringComparison.Ordinal);
        }

        Assert.False(File.GetAttributes(_v2.Folder.Path).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("b", File.ReadAllText(Path.Combine(_v2.Folder.Path, "sub", "b.txt")));
        Assert.False(Directory.Exists(_v2.Folder.Store));
        Assert.Equal(LatchState.NotAdopted, JunctionLatch.GetState(_v2.Folder));
    }

    [Fact]
    public void Release_IsRefusedWhileAFileInsideIsOpen_AndStaysUnlocked()
    {
        var folder = _v2.Adopted();

        using (File.OpenRead(Path.Combine(folder.Path, "a.txt")))
        {
            Assert.Throws<IOException>(() => JunctionLatch.Release(folder));
        }

        V2Folder.AssertUnlocked(folder);
        JunctionLatch.Release(folder);
        Assert.False(Directory.Exists(folder.Store));
    }

    [Fact]
    public void FileOpenThroughTheJunction_KeepsWorkingAfterLock()
    {
        var folder = _v2.Adopted();
        using var stream = new FileStream(Path.Combine(folder.Path, "other.txt"), FileMode.Open, FileAccess.ReadWrite);

        JunctionLatch.Lock(folder, _v2.Scanner);

        stream.Seek(0, SeekOrigin.End);
        stream.WriteByte((byte)'!');
        stream.Seek(0, SeekOrigin.Begin);
        Assert.Equal('o', (char)stream.ReadByte());
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
    }

    [Fact]
    public void LockFails_WhenTheScanFails_ButTheFolderIsHidden_AndTheNextLockFinishes()
    {
        var folder = _v2.Adopted();
        var a = Path.Combine(folder.IdFolder, "a.txt");
        var volume = FileIds.GetVolumeGuidPath(folder.IdFolder);
        DenyRecord.AppendState(folder.RecordPath, volume, DenyRecord.Locking); // an earlier lock recorded a.txt, then stopped
        DenyRecord.AppendTargets(folder.RecordPath, volume, [new RecordedTarget(FileIdsTests.IdOf(a), false, a)]);
        var failing = new FakeScanner { Throw = new IOException("boom") };

        Assert.Throws<IOException>(() => JunctionLatch.Lock(folder, failing));

        Assert.Equal(LatchState.NeedsRepair, JunctionLatch.GetState(folder));
        Assert.False(Path.Exists(folder.Path));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(a)); // recorded targets are still denied
        var result = Assert.Single(JunctionLatch.LockAll([folder], failing));
        Assert.Equal(LatchState.NeedsRepair, result.State);
        Assert.NotNull(result.Error);

        Assert.Equal(LatchState.Locked, JunctionLatch.Repair(folder, _v2.Scanner));
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void TargetsOnAnotherVolumeOrOutside_AreNotRecorded()
    {
        var folder = _v2.Adopted();
        var outside = Path.Combine(_v2.Root, "outside.txt");
        File.WriteAllText(outside, "x");
        var scanner = new FakeScanner("a.txt");
        scanner.Extra.Add(FakeScanner.TargetFor(outside));
        scanner.Extra.Add(FakeScanner.TargetFor(Path.Combine(folder.IdFolder, "other.txt")) with { VolumeGuidPath = @"\\?\Volume{0}\" });

        var report = JunctionLatch.Lock(folder, scanner);

        Assert.Equal(1, report.NewlyRecorded);
        Assert.Equal("x", File.ReadAllText(outside));
        Assert.Equal("other", File.ReadAllText(Path.Combine(folder.IdFolder, "other.txt")));
    }

    [Fact]
    public void RecordedIdThatNowNamesAFileOutside_IsNeverWritten()
    {
        var folder = _v2.Adopted();
        var outside = Path.Combine(_v2.Root, "outside.txt");
        File.WriteAllText(outside, "x");
        var volume = FileIds.GetVolumeGuidPath(folder.IdFolder);
        DenyRecord.AppendState(folder.RecordPath, volume, DenyRecord.Locking);
        DenyRecord.AppendTargets(folder.RecordPath, volume,
            [new RecordedTarget(FileIdsTests.IdOf(outside), false, Path.Combine(folder.IdFolder, "restored.txt"))]);

        var report = JunctionLatch.Lock(folder, _v2.Scanner);

        Assert.Equal(1, report.SkippedOutside);
        Assert.Equal("x", File.ReadAllText(outside));
        Assert.False(DenyAce.Has(outside, DenyAce.FileMask));
        _v2.AssertLocked(folder);
        Assert.Equal(1, JunctionLatch.Unlock(folder).SkippedOutside);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void DeletedTarget_IsSkipped()
    {
        var folder = _v2.Locked();
        JunctionLatch.Unlock(folder);
        JunctionLatch.Lock(folder, _v2.Scanner);
        // Recorded, then deleted while locked (by exact path): unlock skips it.
        File.Delete(Path.Combine(folder.IdFolder, "sub", "b.txt"));

        var report = JunctionLatch.Unlock(folder);

        Assert.Equal(1, report.Missing);
        Assert.Equal(2, report.DeniesWritten);
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
    }

    [Fact]
    public void VolumeMismatchInTheRecord_StillUnlocks()
    {
        var folder = _v2.Adopted();
        DenyRecord.AppendState(folder.RecordPath, @"\\?\Volume{00000000-0000-0000-0000-000000000000}\", DenyRecord.Locking);

        JunctionLatch.Lock(folder, _v2.Scanner);
        _v2.AssertLocked(folder);
        Assert.StartsWith(@"\\?\Volume{00000000", DenyRecord.Read(folder.RecordPath)!.Volume, StringComparison.Ordinal);

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void TwoFoldersWithTheSameParent_ShareOneStore_AndOneScan()
    {
        var second = Path.Combine(_v2.Root, "Second");
        Directory.CreateDirectory(Path.Combine(second, "dir"));
        File.WriteAllText(Path.Combine(second, "a.txt"), "2");
        var first = _v2.Adopted();
        var other = AdoptedFolder.CreateNew(second);
        JunctionLatch.Adopt(other);
        Assert.Equal(first.Store, other.Store);

        var results = JunctionLatch.LockAll([first, other], _v2.Scanner);

        Assert.All(results, r => Assert.True(r.Succeeded, r.Error));
        Assert.Equal([first.IdFolder, other.IdFolder], _v2.Scanner.RootsSeen.Single());
        _v2.AssertLocked(first);
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(other.IdFolder, "a.txt")));
        Assert.Equal(2, DenyRecord.Read(other.RecordPath)!.Targets.Count);
        Assert.Equal(3, DenyRecord.Read(first.RecordPath)!.Targets.Count);

        JunctionLatch.Release(first);
        Assert.True(Directory.Exists(other.Store));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(other.Store));
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(other));

        JunctionLatch.Release(other);
        Assert.False(Directory.Exists(other.Store));
        Assert.Equal("2", File.ReadAllText(Path.Combine(second, "a.txt")));
    }

    [Fact]
    public void LockAll_SkipsMissingDriveAndMissingFolder_AndLocksTheRest()
    {
        var folder = _v2.Adopted();
        var drive = UnusedDriveLetter();
        var onMissingDrive = new AdoptedFolder($@"{drive}:\flmissing\tree", folder.Id);
        var inDeletedParent = new AdoptedFolder(Path.Combine(_v2.Root, "deleted-parent", "tree"), folder.Id);

        var results = JunctionLatch.LockAll([onMissingDrive, folder, inDeletedParent], _v2.Scanner);

        Assert.Equal([LatchState.Missing, LatchState.Locked, LatchState.Missing], results.Select(r => r.State));
        Assert.All(results, r => Assert.Null(r.Error));
        Assert.False(Directory.Exists(Path.Combine(_v2.Root, "deleted-parent")));
        Assert.Throws<DirectoryNotFoundException>(() => JunctionLatch.Lock(onMissingDrive, _v2.Scanner));
        Assert.Throws<DirectoryNotFoundException>(() => JunctionLatch.Unlock(inDeletedParent));
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void Conflict_RealFolderAtTheOldPath_IsLeftAlone()
    {
        var folder = _v2.Locked();
        Directory.CreateDirectory(folder.Path);
        File.WriteAllText(Path.Combine(folder.Path, "new.txt"), "mine");

        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder));
        Assert.Throws<IOException>(() => JunctionLatch.Lock(folder, _v2.Scanner));
        Assert.Throws<IOException>(() => JunctionLatch.Unlock(folder));
        Assert.Throws<IOException>(() => JunctionLatch.Release(folder));
        var result = Assert.Single(JunctionLatch.LockAll([folder], _v2.Scanner));
        Assert.Equal(LatchState.Conflict, result.State);
        Assert.NotNull(result.Error);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder.Path, "new.txt")));

        Directory.Delete(folder.Path, recursive: true);
        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Fact]
    public void Conflict_JunctionElsewhereAtTheOldPath()
    {
        var folder = _v2.Locked();
        var elsewhere = Path.Combine(_v2.Root, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        Junction.Create(folder.Path, elsewhere);

        Assert.Equal(LatchState.Conflict, JunctionLatch.GetState(folder));
        Assert.Throws<IOException>(() => JunctionLatch.Unlock(folder));
        Assert.True(Junction.PointsTo(folder.Path, elsewhere));

        Junction.Remove(folder.Path);
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
    }

    [Fact]
    public void NotAdopted_CannotBeLockedOrUnlocked()
    {
        Assert.Equal(LatchState.NotAdopted, JunctionLatch.GetState(_v2.Folder));
        Assert.Throws<InvalidOperationException>(() => JunctionLatch.Lock(_v2.Folder, _v2.Scanner));
        Assert.Throws<InvalidOperationException>(() => JunctionLatch.Unlock(_v2.Folder));
        Assert.Equal(LatchState.NotAdopted, Assert.Single(JunctionLatch.LockAll([_v2.Folder], _v2.Scanner)).State);
        Assert.Equal(0, _v2.Scanner.Calls);
    }

    internal static char UnusedDriveLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        return Enumerable.Range('M', 'Z' - 'M' + 1).Select(i => (char)i).Last(c => c != 'G' && !used.Contains(c));
    }
}
