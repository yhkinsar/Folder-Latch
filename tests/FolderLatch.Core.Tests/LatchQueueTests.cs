namespace FolderLatch.Core.Tests;

/// <summary>The latch worker's queue rules: locks first, lock wins, no double runs, repairs never fight the user.</summary>
public sealed class LatchQueueTests
{
    private const string A = @"D:\A";
    private const string B = @"D:\B";

    private static List<LatchJob> Drain(LatchQueue queue)
    {
        var jobs = new List<LatchJob>();
        while (queue.TryDequeue(out var job))
        {
            jobs.Add(job);
        }

        return jobs;
    }

    [Fact]
    public void Locks_run_before_unlocks_refreshes_and_tasks_in_arrival_order()
    {
        var queue = new LatchQueue();
        queue.Enqueue(LatchJob.Refresh());
        queue.Enqueue(LatchJob.Unlock(A));
        queue.Enqueue(LatchJob.Task("settings"));
        queue.Enqueue(LatchJob.Lock(B));
        queue.Enqueue(LatchJob.Repair(@"D:\C"));

        var kinds = Drain(queue).Select(j => j.Kind).ToList();
        Assert.Equal([LatchJobKind.Lock, LatchJobKind.Repair, LatchJobKind.Refresh, LatchJobKind.Unlock, LatchJobKind.Task], kinds);
    }

    [Fact]
    public void LockAll_drops_queued_and_deferred_unlocks_and_returns_them()
    {
        var queue = new LatchQueue();
        queue.Enqueue(LatchJob.Unlock(A, "ua"));
        queue.DeferUnlock(LatchJob.Unlock(B, "ub"));

        var dropped = queue.Enqueue(LatchJob.LockAll("all"));

        Assert.Equal(["ua", "ub"], dropped.SelectMany(j => j.Tokens).Cast<string>().Order());
        Assert.False(queue.HasUnlock(A));
        Assert.Empty(queue.DeferredUnlockPaths);
        Assert.Equal([LatchJobKind.LockAll], Drain(queue).Select(j => j.Kind));
    }

    [Fact]
    public void Lock_of_one_folder_drops_only_that_folders_unlock()
    {
        var queue = new LatchQueue();
        queue.Enqueue(LatchJob.Unlock(A, "ua"));
        queue.Enqueue(LatchJob.Unlock(B, "ub"));
        queue.DeferUnlock(LatchJob.Unlock(@"d:\a\", "deferred"));

        var dropped = queue.Enqueue(LatchJob.Lock(A));

        Assert.Equal(["deferred", "ua"], dropped.SelectMany(j => j.Tokens).Cast<string>().Order());
        Assert.True(queue.HasUnlock(B));
        Assert.Equal([LatchJobKind.Lock, LatchJobKind.Unlock], Drain(queue).Select(j => j.Kind));
    }

    [Fact]
    public void LockAll_absorbs_single_locks_repairs_and_a_second_LockAll()
    {
        var queue = new LatchQueue();
        queue.Enqueue(LatchJob.Lock(A, "la"));
        queue.Enqueue(LatchJob.Repair(B));
        queue.Enqueue(LatchJob.LockAll("first"));
        queue.Enqueue(LatchJob.LockAll("second"));
        queue.Enqueue(LatchJob.Lock(B, "lb"));
        queue.Enqueue(LatchJob.Repair(A));

        var jobs = Drain(queue);
        var only = Assert.Single(jobs);
        Assert.Equal(LatchJobKind.LockAll, only.Kind);
        Assert.Equal(["la", "first", "second", "lb"], only.Tokens.Cast<string>());
    }

    [Fact]
    public void Equal_unlocks_and_locks_merge()
    {
        var queue = new LatchQueue();
        queue.Enqueue(LatchJob.Unlock(A, 1));
        queue.Enqueue(LatchJob.Unlock(@"d:\a", 2));
        queue.Enqueue(LatchJob.Lock(B, 3));
        queue.Enqueue(LatchJob.Lock(B, 4));

        var jobs = Drain(queue);
        Assert.Equal(2, jobs.Count);
        Assert.Equal([3, 4], jobs[0].Tokens.Cast<int>());
        Assert.Equal([1, 2], jobs[1].Tokens.Cast<int>());
    }

    [Fact]
    public void Unlock_merges_into_a_deferred_unlock_of_the_same_folder()
    {
        var queue = new LatchQueue();
        queue.DeferUnlock(LatchJob.Unlock(A, 1));
        queue.Enqueue(LatchJob.Unlock(A, 2));

        Assert.Equal(0, queue.Count);
        var deferred = queue.TakeDeferredUnlock(A);
        Assert.NotNull(deferred);
        Assert.Equal([1, 2], deferred.Tokens.Cast<int>());
        Assert.Null(queue.TakeDeferredUnlock(A));
    }

    [Fact]
    public void Repair_is_ignored_while_the_user_unlocks_or_a_lock_is_queued()
    {
        var queue = new LatchQueue();
        queue.Enqueue(LatchJob.Unlock(A));
        Assert.NotEmpty(queue.Enqueue(LatchJob.Repair(A)));

        queue.DeferUnlock(LatchJob.Unlock(B));
        Assert.NotEmpty(queue.Enqueue(LatchJob.Repair(B)));

        queue.Enqueue(LatchJob.Lock(@"D:\C"));
        Assert.NotEmpty(queue.Enqueue(LatchJob.Repair(@"D:\C")));
        Assert.Empty(queue.Enqueue(LatchJob.Repair(@"D:\E")));
        Assert.NotEmpty(queue.Enqueue(LatchJob.Repair(@"D:\E")));

        Assert.Equal([LatchJobKind.Lock, LatchJobKind.Repair, LatchJobKind.Unlock], Drain(queue).Select(j => j.Kind));
    }

    [Fact]
    public void Refreshes_merge_their_paths_and_all_wins()
    {
        var queue = new LatchQueue();
        queue.Enqueue(LatchJob.Refresh([A]));
        queue.Enqueue(LatchJob.Refresh([B]));
        var merged = Assert.Single(queue.Snapshot);
        Assert.Equal(2, merged.Paths!.Count);

        queue.Enqueue(LatchJob.Refresh());
        Assert.Null(Assert.Single(queue.Snapshot).Paths);
    }

    [Fact]
    public void CancelUnlocks_clears_queued_and_deferred_unlocks_only()
    {
        var queue = new LatchQueue();
        queue.Enqueue(LatchJob.Unlock(A));
        queue.Enqueue(LatchJob.Task("x"));
        queue.DeferUnlock(LatchJob.Unlock(B));

        Assert.Equal(2, queue.CancelUnlocks().Count);
        Assert.Equal([LatchJobKind.Task], Drain(queue).Select(j => j.Kind));
    }
}
