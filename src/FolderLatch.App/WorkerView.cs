using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// What the latch worker last saw, posted to the UI thread after every operation. Immutable: the UI never decides a
/// state itself (docs/LOCK-V2-DESIGN.md section 9).
/// </summary>
/// <param name="Settings">A copy of the settings the worker owns.</param>
/// <param name="States">Display state per folder path AFTER the code (<see cref="EntryLatch.ToDisplay"/>): Unlocked, Locked,
/// Missing, or a "needs attention" state (Conflict, NotAdopted, NeedsRecovery). Only the folder list and Settings use it.</param>
/// <param name="PublicStates">State per folder path BEFORE the code (<see cref="EntryLatch.ToPublic"/>): only Unlocked,
/// Locked or Missing. The tray, balloons and the status window's start screen use only these.</param>
/// <param name="NeedsRepair">Folders whose raw state is <see cref="LatchState.NeedsRepair"/> (shown as Locked or Unlocked):
/// Lock all stays available for them after the code (independent review L11).</param>
/// <param name="EmptyAtPath">Conflict folders with an EMPTY folder at their path (the list says it can be deleted).</param>
/// <param name="Updating">Folders whose one-time conversion (migration M2) runs or waits → objects done so far.</param>
/// <param name="UnlockAfterUpdate">Folders that unlock as soon as their conversion has finished.</param>
/// <param name="Notes">Per-folder problems, shown only in the folder list (after the code).</param>
/// <param name="Locking">Folders whose lock (Lock, Lock all, auto-lock, the shortcut, Win+L) has started and not finished
/// (lock step L7 not done yet). Their states above are still the ones read before the lock: nothing shows Locked, before
/// or after the code, until the lock is done. Only the folder list (after the code) uses it ("Locking…").</param>
internal sealed record WorkerView(
    LatchSettings Settings,
    IReadOnlyDictionary<string, LatchState> States,
    IReadOnlyDictionary<string, LatchState> PublicStates,
    IReadOnlySet<string> NeedsRepair,
    IReadOnlySet<string> EmptyAtPath,
    IReadOnlyDictionary<string, long> Updating,
    IReadOnlyCollection<string> UnlockAfterUpdate,
    IReadOnlyDictionary<string, string> Notes,
    IReadOnlySet<string> Locking)
{
    public LatchState StateOf(string path) => States.TryGetValue(path, out var s) ? s : LatchState.Missing;

    public bool IsUpdating(string path) => Updating.ContainsKey(path);

    /// <summary>The folder's lock has started and is not finished yet (its row shows "Locking…").</summary>
    public bool IsLocking(string path) => Locking.Contains(path);

    /// <summary>All folders in one, AFTER the code (<see cref="EntryLatch.Combine"/> of <see cref="States"/>).</summary>
    public LatchState Overall => EntryLatch.Combine(States.Values);

    /// <summary>All folders in one, BEFORE the code: only Unlocked, Locked or Missing.</summary>
    public LatchState PublicOverall => EntryLatch.Combine(PublicStates.Values);

    /// <summary>
    /// Lock all does something, after the code: a folder is unlocked or needs attention, or a folder that shows as Locked
    /// (or Unlocked) still needs a repair (e.g. hidden, but a cut-off lock left its targets without their deny).
    /// </summary>
    public bool CanLockAll => EntryLatch.CanLockAll(Overall, NeedsRepair.Count > 0);

    /// <summary>
    /// Lock all enabled BEFORE the code: exactly as if every folder were plainly Locked or Unlocked (some folder shows
    /// Unlocked). Repairs still run in the background.
    /// </summary>
    public bool PublicCanLockAll => EntryLatch.CanLockAll(PublicOverall, anyNeedsRepair: false);

    /// <summary>
    /// The folders Lock all changes (after the code, by <see cref="States"/>): every listed folder that is not Locked or
    /// Missing, or that needs a repair, except one being converted (the lock skips it; its row shows "Updating…").
    /// </summary>
    public IEnumerable<string> LockAllTargets => Settings.Folders
        .Where(f => !string.IsNullOrWhiteSpace(f.Path) && f.EffectiveStatus != FolderStatus.Migrating
                    && (NeedsRepair.Contains(f.Path) || StateOf(f.Path) is not (LatchState.Locked or LatchState.Missing)))
        .Select(f => f.Path);

    /// <summary>
    /// The folder list's Lock all button (after the code): <see cref="CanLockAll"/>, except while every folder it would
    /// change is already locking.
    /// </summary>
    public bool CanLockAllNow => CanLockAll && (Locking.Count == 0 || LockAllTargets.Any(p => !Locking.Contains(p)));

    /// <summary>
    /// The folder list closes and the start screen shows (it always means every folder is fully locked): a lock has just
    /// finished, or the last unlocked folder was locked (also outside the app), and nothing is left to lock or locking.
    /// Not when the list opens with everything locked, and not after a lock that failed partway (a folder still shows
    /// Unlocked, needs attention or needs a repair): the list stays and shows the problem.
    /// </summary>
    public static bool BackToStartScreen(WorkerView previous, WorkerView now)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(now);
        return (previous.Overall == LatchState.Unlocked || previous.Locking.Count > 0) && now.Locking.Count == 0 && !now.CanLockAll;
    }

    /// <summary>
    /// When a lock job's answer arrives (<paramref name="now"/> is the view after it): close an open folder list?
    /// Yes once every folder is fully locked (also when the lock had nothing to do). After a lock that failed partway
    /// (<paramref name="failed"/>) only an unattended lock (shortcut, Win+L, auto-lock) closes it, so nobody finds the list
    /// left open; the start screen then shows the honest state before the code (never Locked early) and the problem
    /// shows after the code. A lock the user pressed (<paramref name="attended"/>: a row, Lock all in the window or the
    /// tray menu) keeps the list, which shows the problem.
    /// </summary>
    public static bool CloseListWhenLockEnds(WorkerView now, bool attended, bool failed)
    {
        ArgumentNullException.ThrowIfNull(now);
        return (failed && !attended) || (now.Locking.Count == 0 && !now.CanLockAll);
    }
}
