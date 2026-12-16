using System.ComponentModel;
using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// The latch worker (docs/LOCK-V2-DESIGN.md section 9): ONE background thread runs every lock, unlock, repair, conversion,
/// settings change and state read, in the order of <see cref="LatchQueue"/> (locks first, lock wins, no double runs). It
/// owns the settings object and the settings file; the UI gets copies (<see cref="WorkerView"/>) on its own thread. The
/// one-time conversion of a folder locked by v1.0 (migration M2, minutes for a big folder) runs on a second, low-priority
/// thread so that locks never wait for it; the worker skips that folder until it is done, and its unlock waits.
/// <para>
/// Sign-out, shutdown and exit lock synchronously on the calling thread (<see cref="LockNow"/>) without touching the
/// settings; <see cref="StoreGate"/> keeps them, the worker and <c>--lock</c> in another process off the same folder.
/// </para>
/// Problems of a folder (e.g. its conversion could not finish) are kept as notes and shown only on its row after the
/// code (<see cref="WorkerView.Notes"/>), never as a tray message.
/// Callbacks and <see cref="Changed"/> run on the UI thread through the
/// <see cref="SynchronizationContext"/> captured at start (never through a form that may be disposed).
/// </summary>
internal sealed class LatchWorker : IDisposable
{
    private const string NoLongerListed = "This folder is no longer in FolderLatch.";

    private readonly object _sync = new();
    private readonly LatchQueue _queue = new();
    private readonly SettingsStoreV3 _store;
    private readonly IShortcutScanner _scanner;
    private readonly SynchronizationContext _ui;
    private readonly Thread _thread;
    private readonly CancellationTokenSource _stop = new();

    // Worker thread only.
    private readonly LatchSettings _settings;
    private readonly HashSet<string> _repairTried = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _notes = new(StringComparer.OrdinalIgnoreCase);

    // Guarded by _sync. The view objects are replaced, never changed, so a reference taken under the lock stays valid.
    private LatchSettings _viewSettings;
    private IReadOnlyDictionary<string, LatchState> _display;
    private IReadOnlyDictionary<string, LatchState> _public;
    private IReadOnlySet<string> _needsRepair;
    private IReadOnlySet<string> _emptyAtPath;
    private IReadOnlyDictionary<string, string> _viewNotes = new Dictionary<string, string>();
    private static readonly IReadOnlySet<string> NotLocking = new HashSet<string>();
    private IReadOnlySet<string> _locking = NotLocking; // cleared by the Publish at the end of the lock job
    private readonly Dictionary<string, long> _updating = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<FolderEntry> _migrations = new();
    private bool _migrationRunning;
    private long _lastProgressPost;
    private bool _stopping;

    // Counts LockNow calls (sign-out, shutdown, exit). An unlock taken from the queue before one of them is dropped
    // (lock wins), also when it was already waiting for its store gate.
    private long _lockEpoch;
    private long _dequeuedEpoch; // worker thread: _lockEpoch when the current job was taken

    /// <param name="settings">Loaded settings; owned by the worker from now on (the caller keeps no reference).</param>
    public LatchWorker(SettingsStoreV3 store, LatchSettings settings, IShortcutScanner scanner, SynchronizationContext ui)
    {
        _store = store;
        _settings = settings;
        _scanner = scanner;
        _ui = ui;
        _viewSettings = settings.Clone();

        // First states on the calling thread (a few metadata reads per folder), so the tray has an icon at once.
        var raw = _settings.Folders.Where(f => !string.IsNullOrWhiteSpace(f.Path))
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => EntryLatch.GetState(g.First()), StringComparer.OrdinalIgnoreCase);
        _display = raw.ToDictionary(r => r.Key, r => EntryLatch.ToDisplay(r.Value, r.Key), StringComparer.OrdinalIgnoreCase);
        _public = raw.ToDictionary(r => r.Key, r => EntryLatch.ToPublic(r.Value, r.Key), StringComparer.OrdinalIgnoreCase);
        _needsRepair = raw.Where(r => r.Value == LatchState.NeedsRepair).Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _emptyAtPath = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // filled by the first Publish

        _thread = new Thread(Run) { IsBackground = true, Name = "FolderLatch worker" };
    }

    /// <summary>Raised on the UI thread after every change of state, settings or conversion progress.</summary>
    public event Action<WorkerView>? Changed;

    /// <summary>The latest view (UI thread).</summary>
    public WorkerView View
    {
        get
        {
            lock (_sync)
            {
                return BuildView();
            }
        }
    }

    /// <summary>The jobs waiting in the queue, in order (tests).</summary>
    internal IReadOnlyList<LatchJob> QueuedJobs
    {
        get
        {
            lock (_sync)
            {
                return _queue.Snapshot;
            }
        }
    }

    /// <summary>Starts the thread: converts entries that are not adopted yet, locks all if asked, resumes conversions.</summary>
    public void Start(bool lockOnStart)
    {
        Enqueue(LatchJob.Task(new Action(() => Startup(lockOnStart))));
        _thread.Start();
    }

    public void LockAll(Action<IReadOnlyList<LockResult>>? done = null) => Enqueue(LatchJob.LockAll(done));

    public void Lock(string path, Action<IReadOnlyList<LockResult>>? done = null) => Enqueue(LatchJob.Lock(path, done));

    /// <param name="done">Called with the outcome and an error text (Failed only); called again after a deferred unlock.</param>
    public void Unlock(string path, Action<UnlockOutcome, string?> done) => Enqueue(LatchJob.Unlock(path, done));

    /// <summary>Re-reads the state of <paramref name="paths"/> (all when null) and publishes it.</summary>
    public void Refresh(IEnumerable<string>? paths = null) => Enqueue(LatchJob.Refresh(paths));

    public void Apply(SettingsChange change, Action<ApplyOutcome> done) =>
        Enqueue(LatchJob.Task(new Action(() => ApplySettings(change, done))));

    /// <summary>
    /// "Recover folders", first look (<see cref="FolderRecovery.Analyze"/>): which folders can be found again, and whether
    /// the elevated helper is needed first. Writes no settings. <paramref name="done"/> gets the plan or an error text.
    /// </summary>
    public void AnalyzeRecovery(Action<RecoveryPlan?, string?> done) =>
        Enqueue(LatchJob.Task(new Action(() =>
        {
            try
            {
                var plan = FolderRecovery.Analyze(_settings);
                Post(() => done(plan, null));
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                Post(() => done(null, ex.Message));
            }
        })));

    /// <summary>
    /// "Recover folders", after the elevated helper if it was needed: finds the ids again, protects them for this user and
    /// saves the settings once (<see cref="FolderRecovery.Apply"/>), then re-reads every state.
    /// </summary>
    public void Recover(Action<RecoveryResult?, string?> done) =>
        Enqueue(LatchJob.Task(new Action(() => DoRecover(done))));

    /// <summary>
    /// Sign-out, shutdown and exit: locks every folder NOW on the calling thread (hide first, one scan) and drops queued
    /// unlocks (lock wins). Never writes settings; folders being converted stay hidden and are skipped. Any thread.
    /// </summary>
    public IReadOnlyList<LockResult> LockNow()
    {
        List<LatchJob> dropped;
        LatchSettings snapshot;
        lock (_sync)
        {
            _lockEpoch++;
            dropped = _queue.CancelUnlocks().ToList();
            snapshot = _viewSettings;
        }

        Superseded(dropped);
        var results = LockEntries(snapshot.Folders, _scanner, CancellationToken.None);
        if (!_stop.IsCancellationRequested)
        {
            Refresh();
        }

        return results;
    }

    /// <summary>Locks entries with <see cref="EntryLatch.LockEntries"/> and tells Explorer about the folders that vanished.</summary>
    public static IReadOnlyList<LockResult> LockEntries(IEnumerable<FolderEntry> entries, IShortcutScanner scanner,
        CancellationToken cancellationToken)
    {
        var list = entries.Where(e => !string.IsNullOrWhiteSpace(e.Path) && Path.IsPathFullyQualified(e.Path)).ToList();
        var before = list.Select(ShellNotify.WasVisibleUnlocked).ToList();
        var results = EntryLatch.LockEntries(list, scanner, cancellationToken);
        for (var i = 0; i < results.Count && i < list.Count; i++)
        {
            ShellNotify.AfterLock(list[i].Path, before[i], results[i].Succeeded);
        }

        return results;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _stopping = true;
            Monitor.PulseAll(_sync);
        }

        _stop.Cancel();
        if (_thread.IsAlive && Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(3));
        }
    }

    // ---- Queue -----------------------------------------------------------------------------------------

    private void Enqueue(LatchJob job)
    {
        IReadOnlyList<LatchJob> dropped;
        lock (_sync)
        {
            if (_stopping)
            {
                return;
            }

            dropped = _queue.Enqueue(job);
            Monitor.PulseAll(_sync);
        }

        Superseded(dropped.Where(j => j.Kind == LatchJobKind.Unlock));
    }

    private void Superseded(IEnumerable<LatchJob> unlocks)
    {
        foreach (var job in unlocks)
        {
            Reply(job, UnlockOutcome.Superseded, null);
        }
    }

    private void Run()
    {
        while (true)
        {
            LatchJob? next = null;
            lock (_sync)
            {
                while (!_stopping && !_queue.TryDequeue(out next))
                {
                    Monitor.Wait(_sync);
                }

                if (_stopping || next is null)
                {
                    return;
                }

                _dequeuedEpoch = _lockEpoch;
            }

            var job = next;

            try
            {
                Execute(job);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Never let the worker die: the next event (menu, window, lock) tries again.
                if (job.Kind == LatchJobKind.Unlock)
                {
                    Reply(job, UnlockOutcome.Failed, ex.Message);
                }

                try
                {
                    Publish(null);
                }
                catch (Exception again) when (again is not OutOfMemoryException)
                {
                    // Nothing more to do; no row stays "Locking…" (the next view shows the last states read).
                    lock (_sync)
                    {
                        _locking = NotLocking;
                    }
                }
            }
        }
    }

    private void Execute(LatchJob job)
    {
        switch (job.Kind)
        {
            case LatchJobKind.LockAll:
            {
                _repairTried.Clear();
                BeginLocking(null);
                var results = LockConverting(_settings.Folders.ToList());
                Publish(null);
                ReplyLock(job, results);
                break;
            }

            case LatchJobKind.Lock:
            case LatchJobKind.Repair:
            {
                var entry = Find(job.Path!);
                IReadOnlyList<LockResult> results = [];
                if (entry is not null)
                {
                    if (job.Kind == LatchJobKind.Lock)
                    {
                        _repairTried.Remove(entry.Path);
                        BeginLocking([entry.Path]);
                        results = LockConverting([entry]);
                    }
                    else if (entry.EffectiveStatus != FolderStatus.Migrating)
                    {
                        results = LockEntries([entry], _scanner, _stop.Token);
                    }
                }

                Publish([job.Path!]);
                ReplyLock(job, results);
                break;
            }

            case LatchJobKind.Unlock:
                DoUnlock(job);
                break;
            case LatchJobKind.Refresh:
                Publish(job.Paths);
                break;
            default:
                foreach (var action in job.Tokens.OfType<Action>())
                {
                    action();
                }

                break;
        }
    }

    // ---- Operations (worker thread) --------------------------------------------------------------------

    /// <summary>
    /// A Lock or Lock all job starts: posts the last view again with the folders it changes marked as locking (Lock all:
    /// <see cref="WorkerView.LockAllTargets"/>; folders being converted are skipped, as the lock skips them). No state is
    /// read here, so nothing changes before the code (a folder that showed Unlocked still does) and no repair is queued;
    /// the <see cref="Publish"/> at the end of the job reads the states once the lock is done (L7) and clears the mark.
    /// </summary>
    private void BeginLocking(IReadOnlyCollection<string>? paths)
    {
        HashSet<string> locking;
        lock (_sync)
        {
            var targets = paths ?? BuildView().LockAllTargets.ToList();
            locking = targets.Where(p => Find(p) is { } entry && entry.EffectiveStatus != FolderStatus.Migrating)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (locking.Count == 0)
            {
                return;
            }

            _locking = locking;
        }

        PostView();
    }

    private void Startup(bool lockOnStart)
    {
        foreach (var entry in _settings.Folders.ToList())
        {
            if (lockOnStart)
            {
                ResetIfPutBack(entry); // "lock on start" is the owner's request to lock: set up again, like Lock all
            }

            if (entry.EffectiveStatus == FolderStatus.Adopted
                || (entry.EffectiveStatus == FolderStatus.Migrating && IdFolderExists(entry)))
            {
                continue;
            }

            // A failure is noted on the folder's row only (after the code); nothing is shown before the code.
            TryConvert(entry);
        }

        if (lockOnStart)
        {
            LockEntries(_settings.Folders, _scanner, _stop.Token);
        }

        EnsureMigration();
        Publish(null);
    }

    /// <summary>
    /// Locks entries. A folder that is still at its path and unlocked (conversion failed earlier, or an adopted folder put
    /// back by hand, reset first) is converted first, so it gets the fast v2 lock; if that fails it gets the old lock
    /// (fails closed).
    /// </summary>
    private IReadOnlyList<LockResult> LockConverting(IReadOnlyList<FolderEntry> entries)
    {
        foreach (var entry in entries)
        {
            ResetIfPutBack(entry);
        }

        var convert = entries.Where(e => EntryLatch.NeedsAdoption(e) && OldStateIsUnlocked(e.Path)).ToList();
        var results = LockEntries(entries.Except(convert), _scanner, _stop.Token).ToList();
        foreach (var entry in convert)
        {
            TryConvert(entry);
            results.AddRange(LockEntries([entry], _scanner, _stop.Token));
        }

        return results;
    }

    /// <summary>
    /// An adopted folder put back by hand (docs/RECOVERY.md 2.3 A; state NotAdopted): cleans up FolderLatch's leftovers and
    /// marks the entry NotAdopted, so the caller adopts it again (<see cref="TryConvert"/>). Only when the owner locks (auto-lock included) or
    /// unlocks; a failure is noted and the folder keeps showing "needs attention".
    /// </summary>
    private void ResetIfPutBack(FolderEntry entry)
    {
        if (entry.EffectiveStatus != FolderStatus.Adopted || EntryLatch.GetState(entry) != LatchState.NotAdopted)
        {
            return;
        }

        using var gate = StoreGate.TryEnter([entry.Path], EntryLatch.UnlockWait);
        if (gate is null)
        {
            _notes[entry.Path] = EntryLatch.BusyMessage;
            return;
        }

        try
        {
            FolderMigration.ResetPutBack(_settings, entry, _store);
            _notes.Remove(entry.Path);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            _notes[entry.Path] = ex.Message;
        }
    }

    /// <summary>Adopts an entry that is not adopted yet (saves its status and id first). False if that failed (noted).</summary>
    private bool TryConvert(FolderEntry entry)
    {
        using var gate = StoreGate.TryEnter([entry.Path], EntryLatch.UnlockWait);
        if (gate is null)
        {
            _notes[entry.Path] = EntryLatch.BusyMessage;
            return false;
        }

        try
        {
            FolderMigration.Convert(_settings, entry, _store);
            _notes.Remove(entry.Path);
            return true;
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            _notes[entry.Path] = EntryLatch.NotUpdatedNote(ex.Message); // shown on its row after the code
            return false;
        }
        finally
        {
            EnsureMigration();
        }
    }

    private void DoUnlock(LatchJob job)
    {
        var entry = Find(job.Path!);
        if (entry is null)
        {
            Reply(job, UnlockOutcome.Failed, NoLongerListed);
            return;
        }

        var path = entry.Path;
        if (EntryLatch.GetState(entry) == LatchState.Missing)
        {
            Publish([path]);
            Reply(job, UnlockOutcome.Failed, "Folder not found. Is the drive connected?");
            return;
        }

        ResetIfPutBack(entry);
        if (EntryLatch.NeedsAdoption(entry) && !TryConvert(entry))
        {
            // Not converted (e.g. something inside is open): unlock it the old way, as v1.0 did, rather than not at all.
            var (outcome, error) = UnlockOld(entry);
            Publish([path]);
            Reply(job, outcome, error);
            return;
        }

        if (entry.EffectiveStatus == FolderStatus.Migrating)
        {
            lock (_sync)
            {
                _queue.DeferUnlock(job);
            }

            EnsureMigration();
            Publish([path]);
            Reply(job, UnlockOutcome.Deferred, null);
            return;
        }

        var wasVisible = Path.Exists(path);
        try
        {
            if (!EntryLatch.Unlock(entry, StillWanted))
            {
                Publish([path]);
                Reply(job, UnlockOutcome.Superseded, null);
                return;
            }

            ShellNotify.AfterUnlock(path, wasVisible);
            _repairTried.Remove(path);
            Publish([path]);
            Reply(job, UnlockOutcome.Unlocked, null);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            Publish([path]);
            Reply(job, UnlockOutcome.Failed, ex.Message);
        }
    }

    /// <summary>False once a sign-out/exit lock (<see cref="LockNow"/>) ran after the current unlock was taken from the queue, or on exit.</summary>
    private bool StillWanted()
    {
        lock (_sync)
        {
            return !_stopping && _lockEpoch == _dequeuedEpoch;
        }
    }

    /// <summary>Removes a v0.1–v1.0 lock from a folder that could not be converted (minutes for a big folder, as in v1.0).</summary>
    private (UnlockOutcome, string?) UnlockOld(FolderEntry entry)
    {
        try
        {
            if (Latch.GetState(entry.Path) != LatchState.Locked)
            {
                return (UnlockOutcome.Failed, _notes.GetValueOrDefault(entry.Path));
            }

            using var gate = StoreGate.TryEnter([entry.Path], EntryLatch.UnlockWait) ?? throw new IOException(EntryLatch.BusyMessage);
            if (!StillWanted())
            {
                return (UnlockOutcome.Superseded, null);
            }

            Latch.Unlock(entry.Path);
            ShellNotify.ParentChanged(entry.Path);
            return (UnlockOutcome.Unlocked, null);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return (UnlockOutcome.Failed, ex.Message);
        }
    }

    private void ApplySettings(SettingsChange change, Action<ApplyOutcome> done)
    {
        var errors = new List<string>();
        string? saveError = null;
        var o = change.Options;
        _settings.TrayName = o.TrayName;
        _settings.AutoLockMinutes = o.AutoLockMinutes;
        _settings.LockOnWindowsLock = o.LockOnWindowsLock;
        _settings.LockOnStart = o.LockOnStart;
        _settings.HotkeyEnabled = o.HotkeyEnabled;
        _settings.LockHotkey = o.LockHotkey;
        _settings.CodeSalt = o.CodeSalt;
        _settings.CodeHash = o.CodeHash;
        _settings.CodeIterations = o.CodeIterations;

        foreach (var path in change.Removed)
        {
            if (Find(path) is not { } entry)
            {
                continue;
            }

            try
            {
                EntryLatch.Release(entry);
                _settings.Folders.Remove(entry);
                _notes.Remove(entry.Path);
                _repairTried.Remove(entry.Path);
                ShellNotify.ParentChanged(entry.Path);
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                errors.Add($"{entry.Name} ({entry.Path}): {ex.Message}");
            }
        }

        if (_settings.Folders.Count == 0 && change.Added.Count == 0)
        {
            try
            {
                _store.Delete();
                _store.DeleteDamagedCopies(); // plain-text paths and an old code hash (review 2.0.2 B3)
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                saveError = $"Could not delete the settings file:\n{_store.SettingsPath}\n\n{ex.Message}";
            }

            Publish(null);
            Post(() => done(new ApplyOutcome(errors, Unconfigured: true, saveError)));
            return;
        }

        saveError = TrySave();
        foreach (var path in change.Added)
        {
            if (Find(path) is not null)
            {
                continue;
            }

            var entry = new FolderEntry(path);
            _settings.Folders.Add(entry);
            using var gate = StoreGate.TryEnter([path], EntryLatch.UnlockWait);
            try
            {
                if (gate is null)
                {
                    throw new IOException(EntryLatch.BusyMessage);
                }

                // Saves the entry (Pending + protected id) BEFORE the rename, then Adopted.
                if (FolderMigration.Convert(_settings, entry, _store) == FolderStatus.NotAdopted)
                {
                    throw new IOException("Folder not found.");
                }

                ShellNotify.ParentChanged(path);
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                if (entry.EffectiveStatus == FolderStatus.NotAdopted)
                {
                    _settings.Folders.Remove(entry); // nothing was moved: forget it
                }

                // Otherwise the folder is already in the store (e.g. the link failed after the move): keep the entry
                // (Pending), so the folder stays tracked and the adoption finishes at the next start.
                errors.Add($"{entry.Name} ({path}): {ex.Message}");
                saveError ??= TrySave();
            }
        }

        EnsureMigration();
        Publish(null);
        Post(() => done(new ApplyOutcome(errors, Unconfigured: false, saveError)));
    }

    private void DoRecover(Action<RecoveryResult?, string?> done)
    {
        RecoveryResult? result = null;
        string? error = null;
        try
        {
            result = FolderRecovery.Apply(_settings, FolderRecovery.Analyze(_settings), _store);
            _repairTried.Clear();
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            error = ex.Message;
        }

        EnsureMigration(); // a recovered folder that was being converted continues
        Publish(null);
        Post(() => done(result, error));
    }

    private string? TrySave()
    {
        try
        {
            _store.Save(_settings);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Could not save settings.\n\n{ex.Message}";
        }
    }

    // ---- Conversion of v1-locked folders (migration M2) ------------------------------------------------

    /// <summary>Queues every Migrating entry whose rename (M1) is done for the low-priority conversion thread.</summary>
    private void EnsureMigration()
    {
        var pending = _settings.Folders
            .Where(f => f.EffectiveStatus == FolderStatus.Migrating && IdFolderExists(f))
            .Select(f => f.Clone())
            .ToList();
        lock (_sync)
        {
            foreach (var entry in pending.Where(e => !_updating.ContainsKey(e.Path)))
            {
                _updating[entry.Path] = 0;
                _migrations.Enqueue(entry);
            }

            if (_migrationRunning || _migrations.Count == 0 || _stopping)
            {
                return;
            }

            _migrationRunning = true;
        }

        new Thread(MigrationLoop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "FolderLatch update" }.Start();
    }

    private void MigrationLoop()
    {
        while (true)
        {
            FolderEntry? entry;
            lock (_sync)
            {
                if (_stopping || !_migrations.TryDequeue(out entry))
                {
                    _migrationRunning = false;
                    return;
                }
            }

            var path = entry.Path;
            try
            {
                FolderMigration.RunMigrationWalk(entry, _scanner, n => Progress(path, n), _stop.Token);
                Enqueue(LatchJob.Task(new Action(() => MigrationDone(path, error: null))));
            }
            catch (OperationCanceledException)
            {
                lock (_sync)
                {
                    _migrationRunning = false;
                }

                return; // exit or sign-out: resumes at the next start
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                var message = ex.Message;
                Enqueue(LatchJob.Task(new Action(() => MigrationDone(path, message))));
            }
        }
    }

    private void Progress(string path, long objects)
    {
        bool post;
        lock (_sync)
        {
            _updating[path] = objects;
            var now = Environment.TickCount64;
            post = now - _lastProgressPost >= 1000;
            if (post)
            {
                _lastProgressPost = now;
            }
        }

        if (post)
        {
            PostView();
        }
    }

    /// <summary>M3 (worker): saves Adopted, then runs an unlock that waited for it.</summary>
    private void MigrationDone(string path, string? error)
    {
        LatchJob? waiting;
        lock (_sync)
        {
            _updating.Remove(path);
            waiting = _queue.TakeDeferredUnlock(path);
            if (waiting is not null && error is null)
            {
                // Back into the queue at once, not after the save below: a lock (or LockNow) in between must drop it
                // (lock wins). It runs after this job, on this thread, so the entry reads Adopted by then.
                _queue.Enqueue(waiting);
                waiting = null;
            }
        }

        var entry = Find(path);
        if (error is null && entry is { EffectiveStatus: FolderStatus.Migrating })
        {
            entry.Status = FolderStatus.Adopted;
            if (TrySave() is { } saveError)
            {
                _notes[path] = saveError;
            }
            else
            {
                _notes.Remove(path);
            }
        }
        else if (error is not null)
        {
            _notes[path] = EntryLatch.UpdateNotFinishedNote(error); // shown on its row after the code; nothing before it
        }

        Publish([path]);
        if (waiting is not null)
        {
            Reply(waiting, UnlockOutcome.Failed,
                "This folder could not be updated yet, so it stays locked. Close programs using it and try again.");
        }
    }

    // ---- State -----------------------------------------------------------------------------------------

    /// <summary>
    /// Re-reads the state of <paramref name="paths"/> (all when null), queues automatic repairs (toward Locked only, once per
    /// folder until it changes, never for a folder whose last scan was incomplete or whose unlock is waiting) and posts
    /// the view.
    /// </summary>
    private void Publish(IEnumerable<string>? paths)
    {
        var wanted = paths?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, LatchState> display;
        Dictionary<string, LatchState> visible;
        HashSet<string> needsRepair;
        HashSet<string> emptyAtPath;
        lock (_sync)
        {
            display = new Dictionary<string, LatchState>(_display, StringComparer.OrdinalIgnoreCase);
            visible = new Dictionary<string, LatchState>(_public, StringComparer.OrdinalIgnoreCase);
            needsRepair = new HashSet<string>(_needsRepair, StringComparer.OrdinalIgnoreCase);
            emptyAtPath = new HashSet<string>(_emptyAtPath, StringComparer.OrdinalIgnoreCase);
        }

        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _settings.Folders.Where(f => !string.IsNullOrWhiteSpace(f.Path)))
        {
            listed.Add(entry.Path);
            if (wanted is not null && !wanted.Contains(entry.Path) && display.ContainsKey(entry.Path))
            {
                continue;
            }

            var raw = EntryLatch.GetState(entry);
            display[entry.Path] = EntryLatch.ToDisplay(raw, entry.Path);
            visible[entry.Path] = EntryLatch.ToPublic(raw, entry.Path);
            if (raw == LatchState.NeedsRepair)
            {
                needsRepair.Add(entry.Path);
            }
            else
            {
                needsRepair.Remove(entry.Path);
            }

            if (raw == LatchState.Conflict && EntryLatch.IsEmptyFolderAtPath(entry))
            {
                emptyAtPath.Add(entry.Path);
            }
            else
            {
                emptyAtPath.Remove(entry.Path);
            }

            if (raw is LatchState.Locked or LatchState.Unlocked)
            {
                _repairTried.Remove(entry.Path);
            }
            else if (raw is LatchState.NeedsRepair or LatchState.Conflict && !_repairTried.Contains(entry.Path)
                     && EntryLatch.NeedsSilentRepair(entry, raw))
            {
                // Silent, toward Locked only. A Conflict: its data is locked where it is; the path is never touched.
                lock (_sync)
                {
                    if (!_queue.HasUnlock(entry.Path) && _queue.Enqueue(LatchJob.Repair(entry.Path)).Count == 0)
                    {
                        _repairTried.Add(entry.Path);
                        Monitor.PulseAll(_sync);
                    }
                }
            }
        }

        foreach (var stale in display.Keys.Where(k => !listed.Contains(k)).ToList())
        {
            display.Remove(stale);
            visible.Remove(stale);
        }

        needsRepair.RemoveWhere(p => !listed.Contains(p));
        emptyAtPath.RemoveWhere(p => !listed.Contains(p));

        lock (_sync)
        {
            _display = display;
            _public = visible;
            _needsRepair = needsRepair;
            _emptyAtPath = emptyAtPath;
            _viewSettings = _settings.Clone();
            _viewNotes = new Dictionary<string, string>(_notes, StringComparer.OrdinalIgnoreCase);
            _locking = NotLocking; // the lock job (if any) is done: the states above were read after its last step
        }

        PostView();
    }

    private void PostView()
    {
        WorkerView view;
        lock (_sync)
        {
            view = BuildView();
        }

        Post(() => Changed?.Invoke(view));
    }

    /// <summary>Under _sync.</summary>
    private WorkerView BuildView() => new(
        _viewSettings,
        _display,
        _public,
        _needsRepair,
        _emptyAtPath,
        new Dictionary<string, long>(_updating, StringComparer.OrdinalIgnoreCase),
        _queue.DeferredUnlockPaths,
        _viewNotes,
        _locking);

    // ---- Helpers ---------------------------------------------------------------------------------------

    private FolderEntry? Find(string path) => _settings.Folders.FirstOrDefault(f => FolderList.IsSamePath(f.Path, path));

    private static bool IdFolderExists(FolderEntry entry)
    {
        try
        {
            return FolderMigration.ResolveFolder(entry) is { } folder && Directory.Exists(folder.IdFolder);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    private static bool OldStateIsUnlocked(string path)
    {
        try
        {
            return !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) && Latch.GetState(path) == LatchState.Unlocked;
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    private void ReplyLock(LatchJob job, IReadOnlyList<LockResult> results)
    {
        foreach (var done in job.Tokens.OfType<Action<IReadOnlyList<LockResult>>>())
        {
            Post(() => done(results));
        }
    }

    private void Reply(LatchJob job, UnlockOutcome outcome, string? error)
    {
        foreach (var done in job.Tokens.OfType<Action<UnlockOutcome, string?>>())
        {
            Post(() => done(outcome, error));
        }
    }

    private void Post(Action action) => _ui.Post(_ => action(), null);

    private static bool IsFileSystemError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException
            or System.Security.SecurityException;
}
