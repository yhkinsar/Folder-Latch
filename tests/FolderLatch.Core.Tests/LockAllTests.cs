namespace FolderLatch.Core.Tests;

/// <summary>Real NTFS checks: locking several folders, with one missing.</summary>
public sealed class LockAllTests : IDisposable
{
    private readonly TempFolder _a = new();
    private readonly TempFolder _b = new();

    public void Dispose()
    {
        _a.Dispose();
        _b.Dispose();
    }

    [Fact]
    public void LockAll_LocksEveryFolder_AndSkipsMissingOnes()
    {
        var fileA = _a.WriteFile("a.txt", "a");
        var fileB = _b.WriteFile("b.txt", "b");
        var missing = Path.Combine(_a.Root, "gone");

        var results = FolderList.LockAll([_a.Private, missing, _b.Private]);

        Assert.Equal(3, results.Count);
        Assert.True(results[0].Succeeded);
        Assert.Equal(LatchState.Missing, results[1].State);
        Assert.Null(results[1].Error);
        Assert.True(results[2].Succeeded);

        Assert.Equal(LatchState.Locked, Latch.GetState(_a.Private));
        Assert.Equal(LatchState.Locked, Latch.GetState(_b.Private));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(fileA));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(fileB));
    }

    [Fact]
    public void LockAll_IsIdempotent_AndUnlockingOneLeavesTheOtherLocked()
    {
        FolderList.LockAll([_a.Private, _b.Private]);
        var again = FolderList.LockAll([_a.Private, _b.Private]);
        Assert.All(again, r => Assert.True(r.Succeeded));

        Latch.Unlock(_a.Private);
        Assert.Equal(LatchState.Unlocked, Latch.GetState(_a.Private));
        Assert.Equal(LatchState.Locked, Latch.GetState(_b.Private));
    }

    [Fact]
    public void LockAll_EmptyList_ReturnsNothing()
    {
        Assert.Empty(FolderList.LockAll([]));
    }
}
