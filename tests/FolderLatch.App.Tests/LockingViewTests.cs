using FolderLatch.Core;
using FolderLatch.Core.Tests;

namespace FolderLatch.App.Tests;

/// <summary>
/// 2.0.3: while a lock runs, the folder list shows "Locking…" and nothing shows Locked (or the start screen) before the
/// lock's last step (L7). The real latch worker on real NTFS folders in %TEMP%; the shortcut scan (L4, the slow step on a
/// big Recent) waits until the test lets it go.
/// </summary>
public sealed class LockingViewTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly TempFolder _a = new();
    private readonly TempFolder _b = new();
    private readonly SettingsStoreV3 _store;
    private readonly GateScanner _scanner = new();
    private readonly List<WorkerView> _views = [];
    private LatchWorker? _worker;

    public LockingViewTests()
    {
        _store = new SettingsStoreV3(Path.Combine(_a.Root, "app", SettingsStoreV3.FileName));
        _a.WriteFile("a.txt", "a");
        _b.WriteFile("b.txt", "b");
    }

    public void Dispose()
    {
        _scanner.Release.Set();
        _worker?.Dispose();
        _a.Dispose();
        _b.Dispose();
    }

    [Fact]
    public async Task Lock_all_shows_locking_until_the_lock_is_done_then_the_start_screen()
    {
        var path = _a.Private;
        var worker = StartWorker(path);
        var before = WaitForView(v => v.StateOf(path) == LatchState.Unlocked && v.Locking.Count == 0);

        var done = new TaskCompletionSource<IReadOnlyList<LockResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.LockAll(r => done.TrySetResult(r));
        Assert.True(_scanner.Entered.Wait(Wait), "the scan (L4) did not start");

        // L1–L3 are done: the folder is gone from its path. The scan (L4) and the denies (L5–L7) are not.
        Assert.False(Path.Exists(path));
        var during = Latest();
        Assert.True(during.IsLocking(path));
        Assert.Equal(LatchState.Unlocked, during.StateOf(path));          // the row says "Locking…", never "Locked"
        Assert.Equal(LatchState.Unlocked, during.PublicStates[path]);     // before the code: still Unlocked
        Assert.Equal(LatchState.Unlocked, during.PublicOverall);
        Assert.True(during.PublicCanLockAll);
        Assert.False(during.CanLockAllNow);                               // the only folder is already locking
        Assert.False(WorkerView.BackToStartScreen(before, during));
        Assert.DoesNotContain(worker.QueuedJobs, j => j.Kind == LatchJobKind.Repair);

        // A re-read asked for meanwhile (window activated, watcher) waits behind the lock: still nothing shows Locked.
        worker.Refresh();
        Assert.NotSame(done.Task, await Task.WhenAny(done.Task, Task.Delay(200)));
        Assert.All(Views(), v => Assert.NotEqual(LatchState.Locked, v.PublicStates.GetValueOrDefault(path)));
        Assert.DoesNotContain(worker.QueuedJobs, j => j.Kind == LatchJobKind.Repair);

        _scanner.Release.Set();
        await done.Task.WaitAsync(Wait);
        Assert.True(Assert.Single((await done.Task)).Succeeded);

        var final = WaitForView(v => v.Locking.Count == 0 && v.StateOf(path) == LatchState.Locked);
        Assert.Equal(LatchState.Locked, final.PublicStates[path]);
        Assert.Empty(final.NeedsRepair);
        Assert.True(WorkerView.BackToStartScreen(during, final));

        // The first view that shows Locked is the one after the lock: no view before it had the folder Locked.
        var views = Views();
        var firstLocked = views.FindIndex(v => v.PublicStates.GetValueOrDefault(path) == LatchState.Locked);
        Assert.All(views.Take(firstLocked), v => Assert.Equal(LatchState.Unlocked, v.StateOf(path)));
        Assert.Empty(views[firstLocked].Locking);
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(_scanner.LastRoots.Single(), "a.txt")));
    }

    [Fact]
    public async Task Lock_of_one_folder_shows_locking_on_that_row_only_and_keeps_the_list_while_another_is_unlocked()
    {
        var worker = StartWorker(_a.Private, _b.Private);
        var before = WaitForView(v => v.StateOf(_a.Private) == LatchState.Unlocked && v.StateOf(_b.Private) == LatchState.Unlocked);

        var done = new TaskCompletionSource<IReadOnlyList<LockResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.Lock(_a.Private, r => done.TrySetResult(r));
        Assert.True(_scanner.Entered.Wait(Wait));

        var during = Latest();
        Assert.True(during.IsLocking(_a.Private));
        Assert.False(during.IsLocking(_b.Private));
        Assert.Equal(LatchState.Unlocked, during.PublicStates[_a.Private]);
        Assert.True(during.CanLockAllNow); // Lock all can still lock the other folder
        Assert.False(WorkerView.BackToStartScreen(before, during));

        _scanner.Release.Set();
        await done.Task.WaitAsync(Wait);
        var final = WaitForView(v => v.Locking.Count == 0 && v.StateOf(_a.Private) == LatchState.Locked);
        Assert.Equal(LatchState.Unlocked, final.StateOf(_b.Private));
        Assert.False(WorkerView.BackToStartScreen(during, final)); // the other folder is still unlocked: the list stays
    }

    [Fact]
    public async Task Lock_all_marks_only_the_folders_it_changes()
    {
        var worker = StartWorker(_a.Private, _b.Private);
        WaitForView(v => v.StateOf(_b.Private) == LatchState.Unlocked);

        // Lock b first (scan let through), then Lock all with a unlocked and b locked.
        _scanner.Release.Set();
        var first = new TaskCompletionSource<IReadOnlyList<LockResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.Lock(_b.Private, r => first.TrySetResult(r));
        await first.Task.WaitAsync(Wait);
        var before = WaitForView(v => v.Locking.Count == 0 && v.StateOf(_b.Private) == LatchState.Locked);
        _scanner.Release.Reset();
        _scanner.Entered.Reset();

        var done = new TaskCompletionSource<IReadOnlyList<LockResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.LockAll(r => done.TrySetResult(r));
        Assert.True(_scanner.Entered.Wait(Wait));
        var during = Latest();
        Assert.Equal(new[] { _a.Private }, during.Locking.ToList());
        Assert.Equal(LatchState.Unlocked, during.PublicOverall);

        _scanner.Release.Set();
        await done.Task.WaitAsync(Wait);
        var final = WaitForView(v => v.Locking.Count == 0 && v.StateOf(_a.Private) == LatchState.Locked);
        Assert.True(WorkerView.BackToStartScreen(during, final));
        Assert.False(WorkerView.BackToStartScreen(before, before)); // the list opened with everything locked: it stays
    }

    [Fact]
    public async Task A_lock_that_fails_partway_keeps_the_folder_list()
    {
        var path = _a.Private;
        var worker = StartWorker(path);
        WaitForView(v => v.StateOf(path) == LatchState.Unlocked);

        _scanner.Throw = new IOException("The scan failed (test).");
        var done = new TaskCompletionSource<IReadOnlyList<LockResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.LockAll(r => done.TrySetResult(r));
        Assert.True(_scanner.Entered.Wait(Wait));
        var during = Latest();
        Assert.True(during.IsLocking(path));
        Assert.Equal(LatchState.Unlocked, during.PublicStates[path]);

        _scanner.Release.Set();
        await done.Task.WaitAsync(Wait);
        Assert.NotNull(Assert.Single((await done.Task)).Error);

        var final = WaitForView(v => v.Locking.Count == 0 && v.StateOf(path) != LatchState.Unlocked);
        Assert.True(final.CanLockAll); // the lock is not complete: Lock all stays available after the code
        Assert.False(WorkerView.BackToStartScreen(during, final));

        // Pressed by the user (row, window Lock all, tray menu): the list stays and shows the problem.
        Assert.False(WorkerView.CloseListWhenLockEnds(final, attended: true, failed: true));
        // Unattended (shortcut, Win+L, auto-lock): the list closes when the job ends; the start screen shows the
        // public state as it honestly is, and nothing showed Locked before the job ended.
        Assert.True(WorkerView.CloseListWhenLockEnds(final, attended: false, failed: true));
        Assert.All(Views().Where(v => v.Locking.Count > 0), v => Assert.Equal(LatchState.Unlocked, v.PublicStates[path]));
        Assert.False(WorkerView.CloseListWhenLockEnds(during, attended: true, failed: false)); // still locking
    }

    [Fact]
    public void Back_to_start_screen_rules()
    {
        const string a = @"C:\x\A";
        const string b = @"C:\x\B";
        var unlocked = View(new() { [a] = LatchState.Unlocked, [b] = LatchState.Locked });
        var locking = unlocked with { Locking = Set(a) };
        var locked = View(new() { [a] = LatchState.Locked, [b] = LatchState.Locked });
        var conflict = View(new() { [a] = LatchState.Conflict, [b] = LatchState.Locked });
        var needsRepair = locked with { NeedsRepair = Set(a) };
        var missingAndLocked = View(new() { [a] = LatchState.Missing, [b] = LatchState.Locked });

        Assert.False(WorkerView.BackToStartScreen(unlocked, locking));        // the lock has only started
        Assert.True(WorkerView.BackToStartScreen(locking, locked));           // done: every folder locked
        Assert.True(WorkerView.BackToStartScreen(unlocked, locked));          // locked outside the app
        Assert.True(WorkerView.BackToStartScreen(locking, missingAndLocked)); // nothing left to lock
        Assert.False(WorkerView.BackToStartScreen(locking, conflict));        // failed partway: the list shows it
        Assert.False(WorkerView.BackToStartScreen(locking, needsRepair));
        Assert.False(WorkerView.BackToStartScreen(locked, locked));           // the list opened with everything locked
        Assert.False(WorkerView.BackToStartScreen(locking, locking with { Locking = Set(b) })); // another lock runs

        // When a lock job answers: success with every folder locked closes the list on every path; a failure closes it
        // only on an unattended path; a successful lock of one folder while another is unlocked keeps it.
        Assert.True(WorkerView.CloseListWhenLockEnds(locked, attended: true, failed: false));
        Assert.True(WorkerView.CloseListWhenLockEnds(locked, attended: false, failed: false));
        Assert.False(WorkerView.CloseListWhenLockEnds(conflict, attended: true, failed: true));
        Assert.True(WorkerView.CloseListWhenLockEnds(conflict, attended: false, failed: true));
        Assert.True(WorkerView.CloseListWhenLockEnds(unlocked, attended: false, failed: true)); // still Unlocked: honest
        Assert.False(WorkerView.CloseListWhenLockEnds(unlocked, attended: true, failed: false));
        Assert.False(WorkerView.CloseListWhenLockEnds(unlocked, attended: false, failed: false)); // auto-lock of one, another unlocked

        Assert.Equal(new[] { a }, unlocked.LockAllTargets.ToList());
        Assert.Equal(new[] { a }, needsRepair.LockAllTargets.ToList());
        Assert.Empty(missingAndLocked.LockAllTargets);
        Assert.True(unlocked.CanLockAllNow);
        Assert.False(locking.CanLockAllNow);
        Assert.Equal(LatchState.Unlocked, locking.PublicOverall); // the start screen and tray still say Unlocked
    }

    private static WorkerView View(Dictionary<string, LatchState> states)
    {
        var settings = new LatchSettings
        {
            Folders = states.Keys.Select(p => new FolderEntry(p) { Status = FolderStatus.Adopted }).ToList(),
        };
        var display = new Dictionary<string, LatchState>(states, StringComparer.OrdinalIgnoreCase);
        var visible = states.ToDictionary(s => s.Key, s => s.Value == LatchState.Conflict ? LatchState.Locked : s.Value,
            StringComparer.OrdinalIgnoreCase);
        return new WorkerView(settings, display, visible, Set(), Set(), new Dictionary<string, long>(), [],
            new Dictionary<string, string>(), Set());
    }

    private static HashSet<string> Set(params string[] paths) => new(paths, StringComparer.OrdinalIgnoreCase);

    private LatchWorker StartWorker(params string[] paths)
    {
        var settings = new LatchSettings { Folders = paths.Select(p => new FolderEntry(p)).ToList() };
        settings.SetCode(UnlockCode.Create("1234", 1_000));
        foreach (var entry in settings.Folders)
        {
            Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(settings, entry, _store));
        }

        _worker = new LatchWorker(_store, settings, _scanner, new InlineContext());
        _worker.Changed += v =>
        {
            lock (_views)
            {
                _views.Add(v);
                Monitor.PulseAll(_views);
            }
        };
        _worker.Start(lockOnStart: false);
        return _worker;
    }

    private List<WorkerView> Views()
    {
        lock (_views)
        {
            return _views.ToList();
        }
    }

    private WorkerView Latest()
    {
        lock (_views)
        {
            return _views[^1];
        }
    }

    private WorkerView WaitForView(Func<WorkerView, bool> match)
    {
        var deadline = Environment.TickCount64 + (long)Wait.TotalMilliseconds;
        lock (_views)
        {
            while (true)
            {
                if (_views.Count > 0 && match(_views[^1]))
                {
                    return _views[^1];
                }

                var left = deadline - Environment.TickCount64;
                Assert.True(left > 0, "the expected view did not come");
                Monitor.Wait(_views, TimeSpan.FromMilliseconds(left));
            }
        }
    }

    /// <summary>Runs every post at once on the posting thread (the worker's), in order.</summary>
    private sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    /// <summary>A shortcut scan that waits at L4 until <see cref="Release"/> is set; it "finds" a.txt / b.txt in each folder.</summary>
    private sealed class GateScanner : IShortcutScanner
    {
        public ManualResetEventSlim Entered { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public Exception? Throw { get; set; }

        public IReadOnlyList<string> LastRoots { get; private set; } = [];

        public IReadOnlyList<ShortcutTarget> FindTargets(IReadOnlyList<string> realFolderRoots, CancellationToken cancellationToken = default)
        {
            LastRoots = realFolderRoots;
            Entered.Set();
            Assert.True(Release.Wait(Wait, cancellationToken), "the test did not let the scan go");
            if (Throw is not null)
            {
                throw Throw;
            }

            var targets = new List<ShortcutTarget>();
            foreach (var root in realFolderRoots)
            {
                foreach (var name in new[] { "a.txt", "b.txt" })
                {
                    var file = Path.Combine(root, name);
                    if (File.Exists(file))
                    {
                        using var handle = FileIds.OpenForMetadata(file);
                        targets.Add(new ShortcutTarget(FileIds.GetVolumeGuidPath(file), FileIds.GetFileId(handle),
                            FileIds.GetFinalPath(handle), FileIds.IsDirectory(handle)));
                    }
                }
            }

            return targets;
        }
    }
}
