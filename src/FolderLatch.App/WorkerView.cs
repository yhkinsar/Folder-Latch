using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// What the latch worker last saw, posted to the UI thread after every operation. Immutable: the UI never decides a
/// state itself (docs/LOCK-V2-DESIGN.md section 9).
/// </summary>
/// <param name="Settings">A copy of the settings the worker owns.</param>
/// <param name="States">Display state per folder path (<see cref="EntryLatch.ToDisplay"/>): Unlocked, Locked, Missing, or a
/// "needs attention" state (Conflict, NotAdopted).</param>
/// <param name="NeedsRepair">Folders whose raw state is <see cref="LatchState.NeedsRepair"/> (shown as Locked or Unlocked):
/// Lock all stays available for them (independent review L11).</param>
/// <param name="Updating">Folders whose one-time conversion (migration M2) runs or waits → objects done so far.</param>
/// <param name="UnlockAfterUpdate">Folders that unlock as soon as their conversion has finished.</param>
/// <param name="Notes">Per-folder problems, shown only in the folder list (after the code).</param>
internal sealed record WorkerView(
    LatchSettings Settings,
    IReadOnlyDictionary<string, LatchState> States,
    IReadOnlySet<string> NeedsRepair,
    IReadOnlyDictionary<string, long> Updating,
    IReadOnlyCollection<string> UnlockAfterUpdate,
    IReadOnlyDictionary<string, string> Notes)
{
    public LatchState StateOf(string path) => States.TryGetValue(path, out var s) ? s : LatchState.Missing;

    public bool IsUpdating(string path) => Updating.ContainsKey(path);

    /// <summary>
    /// Lock all does something: a folder is unlocked or needs attention, or a folder that shows as Locked (or Unlocked)
    /// still needs a repair (e.g. hidden, but a cut-off lock left its targets without their deny).
    /// </summary>
    public static bool CanLockAll(LatchState overall, WorkerView view) => EntryLatch.CanLockAll(overall, view.NeedsRepair.Count > 0);
}
