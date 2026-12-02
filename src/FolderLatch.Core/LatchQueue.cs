namespace FolderLatch.Core;

/// <summary>
/// The latch worker's queue and its rules (docs/LOCK-V2-DESIGN.md section 9). Not thread-safe: the worker guards it.
/// <list type="bullet">
/// <item><b>Locks first:</b> LockAll, Lock and Repair run before every other queued job, in the order they came.</item>
/// <item><b>Lock wins:</b> a lock drops the queued and deferred unlocks of the folders it covers (LockAll: all); they are
/// returned so the caller can tell whoever asked.</item>
/// <item><b>No double runs:</b> an equal job already queued absorbs a new one (its tokens are appended): LockAll absorbs
/// every Lock and Repair; one Lock, Unlock or Repair per folder; one Refresh (paths merged).</item>
/// <item><b>Repairs never fight the user:</b> a Repair is ignored while an unlock of that folder is queued or deferred,
/// or a lock of it is queued.</item>
/// <item><b>Deferred unlocks</b> wait for a folder's migration (M2) to finish; a lock drops them too.</item>
/// </list>
/// </summary>
public sealed class LatchQueue
{
    private readonly List<LatchJob> _jobs = [];
    private readonly List<LatchJob> _deferred = [];

    public int Count => _jobs.Count;

    /// <summary>Folders whose unlock waits for their migration to finish.</summary>
    public IReadOnlyList<string> DeferredUnlockPaths => _deferred.Select(j => j.Path!).ToList();

    /// <summary>The jobs in the order they will run (for tests and diagnostics).</summary>
    public IReadOnlyList<LatchJob> Snapshot => _jobs.ToList();

    /// <summary>Adds a job by the rules above. Returns the jobs this one made obsolete (lock wins) or itself if it was ignored.</summary>
    public IReadOnlyList<LatchJob> Enqueue(LatchJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        switch (job.Kind)
        {
            case LatchJobKind.LockAll:
                return EnqueueLockAll(job);
            case LatchJobKind.Lock:
                return EnqueueLock(job);
            case LatchJobKind.Repair:
                if (HasUnlock(job.Path!) || _jobs.Any(j => j.Kind == LatchJobKind.LockAll || (j.IsLock && j.IsFor(job.Path!))))
                {
                    return [job];
                }

                InsertLock(job);
                return [];
            case LatchJobKind.Unlock:
                if ((_jobs.Concat(_deferred)).FirstOrDefault(j => j.Kind == LatchJobKind.Unlock && j.IsFor(job.Path!)) is { } same)
                {
                    same.Tokens.AddRange(job.Tokens);
                    return [];
                }

                _jobs.Add(job);
                return [];
            case LatchJobKind.Refresh:
                if (_jobs.FirstOrDefault(j => j.Kind == LatchJobKind.Refresh) is { } refresh)
                {
                    refresh.MergeRefresh(job);
                    return [];
                }

                _jobs.Add(job);
                return [];
            default:
                _jobs.Add(job);
                return [];
        }
    }

    public bool TryDequeue(out LatchJob job)
    {
        if (_jobs.Count == 0)
        {
            job = null!;
            return false;
        }

        job = _jobs[0];
        _jobs.RemoveAt(0);
        return true;
    }

    /// <summary>True if an unlock of <paramref name="path"/> is queued or deferred.</summary>
    public bool HasUnlock(string path) =>
        _jobs.Concat(_deferred).Any(j => j.Kind == LatchJobKind.Unlock && j.IsFor(path));

    /// <summary>True if a lock covering <paramref name="path"/> is queued.</summary>
    public bool HasLock(string path) =>
        _jobs.Any(j => j.Kind == LatchJobKind.LockAll || (j.IsLock && j.IsFor(path)));

    /// <summary>Parks an unlock until <see cref="TakeDeferredUnlock"/> (the folder's migration finished). A lock drops it.</summary>
    public void DeferUnlock(LatchJob unlock)
    {
        ArgumentNullException.ThrowIfNull(unlock);
        if (unlock.Kind != LatchJobKind.Unlock)
        {
            throw new ArgumentException("Only unlocks can wait.", nameof(unlock));
        }

        if (_deferred.FirstOrDefault(j => j.IsFor(unlock.Path!)) is { } same)
        {
            same.Tokens.AddRange(unlock.Tokens);
            return;
        }

        _deferred.Add(unlock);
    }

    /// <summary>Removes and returns the deferred unlock of <paramref name="path"/>, or null.</summary>
    public LatchJob? TakeDeferredUnlock(string path)
    {
        var job = _deferred.FirstOrDefault(j => j.IsFor(path));
        if (job is not null)
        {
            _deferred.Remove(job);
        }

        return job;
    }

    /// <summary>Lock wins from outside the queue (sign-out): drops every queued and deferred unlock and returns them.</summary>
    public IReadOnlyList<LatchJob> CancelUnlocks()
    {
        var dropped = _jobs.Concat(_deferred).Where(j => j.Kind == LatchJobKind.Unlock).ToList();
        _jobs.RemoveAll(j => j.Kind == LatchJobKind.Unlock);
        _deferred.Clear();
        return dropped;
    }

    private IReadOnlyList<LatchJob> EnqueueLockAll(LatchJob job)
    {
        var dropped = CancelUnlocks().ToList();

        // Queued single locks and repairs are covered by this one: their tokens move into it, in order.
        var absorbed = _jobs.Where(j => j.Kind is LatchJobKind.Lock or LatchJobKind.Repair).ToList();
        var existing = _jobs.FirstOrDefault(j => j.Kind == LatchJobKind.LockAll);
        var tokens = absorbed.SelectMany(j => j.Tokens).Concat(job.Tokens).ToList();
        _jobs.RemoveAll(absorbed.Contains);
        if (existing is not null)
        {
            existing.Tokens.AddRange(tokens);
        }
        else
        {
            job.Tokens.Clear();
            job.Tokens.AddRange(tokens);
            InsertLock(job);
        }

        return dropped;
    }

    private IReadOnlyList<LatchJob> EnqueueLock(LatchJob job)
    {
        var path = job.Path!;
        var dropped = _jobs.Where(j => j.Kind == LatchJobKind.Unlock && j.IsFor(path)).ToList();
        _jobs.RemoveAll(j => j.Kind == LatchJobKind.Unlock && j.IsFor(path));
        if (TakeDeferredUnlock(path) is { } deferred)
        {
            dropped.Add(deferred);
        }

        _jobs.RemoveAll(j => j.Kind == LatchJobKind.Repair && j.IsFor(path));
        if (_jobs.FirstOrDefault(j => j.Kind == LatchJobKind.LockAll || (j.Kind == LatchJobKind.Lock && j.IsFor(path))) is { } same)
        {
            same.Tokens.AddRange(job.Tokens);
            return dropped;
        }

        InsertLock(job);
        return dropped;
    }

    /// <summary>After the last queued lock, before everything else.</summary>
    private void InsertLock(LatchJob job)
    {
        var index = _jobs.FindLastIndex(j => j.IsLock) + 1;
        _jobs.Insert(index, job);
    }
}
