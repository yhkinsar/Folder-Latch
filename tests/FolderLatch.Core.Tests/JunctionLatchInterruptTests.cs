namespace FolderLatch.Core.Tests;

/// <summary>
/// Cut-off points: a step hook throws right after step N (as if the process died there). Then GetState must show the
/// state of docs/LOCK-V2-DESIGN.md section 3, and both a later lock and a later unlock must finish cleanly.
/// </summary>
public sealed class JunctionLatchInterruptTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    public static TheoryData<string, LatchState> LockCuts => new()
    {
        { "L1", LatchState.NeedsRepair },   // record says locking, junction still there
        { "L2", LatchState.NeedsRepair },   // id folder denied, junction still there
        { "L3", LatchState.NeedsRepair },   // hidden, nothing scanned
        { "L4", LatchState.NeedsRepair },   // scanned, nothing recorded
        { "L5", LatchState.NeedsRepair },   // recorded, no target denied
        { "L6:1", LatchState.NeedsRepair }, // one of three targets denied
        { "L6", LatchState.NeedsRepair },   // all denied, "state locked" missing
        { "L7", LatchState.Locked },        // done
    };

    public static TheoryData<string, LatchState> UnlockCuts => new()
    {
        { "U1", LatchState.NeedsRepair },   // record says unlocking, still hidden
        { "U2:1", LatchState.NeedsRepair }, // one target deny removed
        { "U2", LatchState.NeedsRepair },   // all target denies removed
        { "U3", LatchState.NeedsRepair },   // junction back, id folder still denied
        { "U4", LatchState.NeedsRepair },   // record deleted, id folder still denied
        { "U5", LatchState.Unlocked },      // done
    };

    [Theory]
    [MemberData(nameof(LockCuts))]
    public void CutLock_ThenLock_Locks_ThenUnlockIsClean(string step, LatchState expected)
    {
        var folder = _v2.Adopted();
        CutLock(folder, step);
        Assert.Equal(expected, JunctionLatch.GetState(folder));

        JunctionLatch.Lock(folder, _v2.Scanner);
        _v2.AssertLocked(folder);
        Assert.Equal(3, DenyRecord.Read(folder.RecordPath)!.Targets.Count);

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Theory]
    [MemberData(nameof(LockCuts))]
    public void CutLock_ThenUnlock_IsClean(string step, LatchState expected)
    {
        var folder = _v2.Adopted();
        CutLock(folder, step);
        Assert.Equal(expected, JunctionLatch.GetState(folder));

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Theory]
    [MemberData(nameof(UnlockCuts))]
    public void CutUnlock_ThenLock_Locks_ThenUnlockIsClean(string step, LatchState expected)
    {
        var folder = _v2.Locked();
        CutUnlock(folder, step);
        Assert.Equal(expected, JunctionLatch.GetState(folder));

        JunctionLatch.Lock(folder, _v2.Scanner);
        _v2.AssertLocked(folder);

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Theory]
    [MemberData(nameof(UnlockCuts))]
    public void CutUnlock_ThenUnlock_IsClean(string step, LatchState expected)
    {
        var folder = _v2.Locked();
        CutUnlock(folder, step);
        Assert.Equal(expected, JunctionLatch.GetState(folder));

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }

    [Theory]
    [InlineData("A1", LatchState.NotAdopted)] // store made, folder not moved
    [InlineData("A3", LatchState.NotAdopted)] // origin written, folder not moved
    [InlineData("A4", LatchState.NeedsRepair)] // moved, no junction yet: the app finishes it with Adopt (entry Pending)
    public void CutAdopt_ThenAdoptAgain_Finishes(string step, LatchState expected)
    {
        Assert.Throws<CutOff>(() => JunctionLatch.Adopt(_v2.Folder, V2Folder.StopAt(step)));
        Assert.Equal(expected, JunctionLatch.GetState(_v2.Folder));

        JunctionLatch.Adopt(_v2.Folder);
        V2Folder.AssertUnlocked(_v2.Folder);
        Assert.Equal(_v2.Folder.Path + "\r\n", File.ReadAllText(_v2.Folder.OriginPath));
        JunctionLatch.Lock(_v2.Folder, _v2.Scanner);
        _v2.AssertLocked(_v2.Folder);
    }

    [Theory]
    [InlineData("A1")]
    [InlineData("A3")]
    public void CutAdopt_BeforeTheMove_ReleaseCleansUp(string step)
    {
        Assert.Throws<CutOff>(() => JunctionLatch.Adopt(_v2.Folder, V2Folder.StopAt(step)));

        JunctionLatch.Release(_v2.Folder);

        Assert.False(Directory.Exists(_v2.Folder.Store));
        Assert.Equal("a", File.ReadAllText(Path.Combine(_v2.Folder.Path, "a.txt")));
    }

    [Fact]
    public void CutAdopt_AfterTheMove_LockStillHidesIt()
    {
        Assert.Throws<CutOff>(() => JunctionLatch.Adopt(_v2.Folder, V2Folder.StopAt("A4")));

        Assert.Equal(LatchState.Locked, JunctionLatch.Repair(_v2.Folder, _v2.Scanner));
        _v2.AssertLocked(_v2.Folder);
    }

    [Theory]
    [InlineData("R1")] // junction removed, folder not moved back yet
    [InlineData("R2")] // moved back, origin and store not cleaned yet
    public void CutRelease_ThenReleaseAgain_Finishes(string step)
    {
        var folder = _v2.Locked();
        Assert.Throws<CutOff>(() => JunctionLatch.Release(folder, V2Folder.StopAt(step)));

        JunctionLatch.Release(folder);

        Assert.False(File.GetAttributes(folder.Path).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("a", File.ReadAllText(Path.Combine(folder.Path, "a.txt")));
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.Path));
        Assert.False(Directory.Exists(folder.Store));
    }

    [Fact]
    public void CutLockAll_AfterHidingEveryFolder_LeavesThemHidden()
    {
        var second = Path.Combine(_v2.Root, "Second");
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(second, "a.txt"), "2");
        var first = _v2.Adopted();
        var other = AdoptedFolder.CreateNew(second);
        JunctionLatch.Adopt(other);

        Assert.Throws<CutOff>(() => JunctionLatch.LockAll([first, other], _v2.Scanner, V2Folder.StopAt("L4")));

        Assert.False(Path.Exists(first.Path));
        Assert.False(Path.Exists(other.Path));
        Assert.All(JunctionLatch.LockAll([first, other], _v2.Scanner), r => Assert.True(r.Succeeded, r.Error));
        _v2.AssertLocked(first);
    }

    // L7 and U5 run after the last write, so cutting there is the same as finishing.
    private void CutLock(AdoptedFolder folder, string step) =>
        Assert.Throws<CutOff>(() => JunctionLatch.Lock(folder, _v2.Scanner, V2Folder.StopAt(step)));

    private static void CutUnlock(AdoptedFolder folder, string step) =>
        Assert.Throws<CutOff>(() => JunctionLatch.Unlock(folder, V2Folder.StopAt(step)));
}
