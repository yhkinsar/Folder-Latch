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
internal sealed record WorkerView(
    LatchSettings Settings,
    IReadOnlyDictionary<string, LatchState> States,
    IReadOnlyDictionary<string, LatchState> PublicStates,
    IReadOnlySet<string> NeedsRepair,
    IReadOnlySet<string> EmptyAtPath,
    IReadOnlyDictionary<string, long> Updating,
    IReadOnlyCollection<string> UnlockAfterUpdate,
    IReadOnlyDictionary<string, string> Notes)
{
    public LatchState StateOf(string path) => States.TryGetValue(path, out var s) ? s : LatchState.Missing;

    public bool IsUpdating(string path) => Updating.ContainsKey(path);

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
}
