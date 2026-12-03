namespace FolderLatch.Core;

/// <summary>
/// State of a latched folder as reported by <see cref="Latch.GetState"/> (v0.1–v1.0 lock: Unlocked, Locked, Missing only)
/// or <see cref="JunctionLatch.GetState"/> (lock v2: every value; docs/LOCK-V2-DESIGN.md section 3).
/// </summary>
public enum LatchState
{
    /// <summary>The folder exists and is not latched (v2: our junction at the old path, no id-folder deny, no record).</summary>
    Unlocked,

    /// <summary>The folder is latched (v2: old path gone, id folder denied, record finished or absent).</summary>
    Locked,

    /// <summary>The folder does not exist (or the path is empty, or its drive is not there).</summary>
    Missing,

    /// <summary>
    /// v2: a lock or unlock was cut off, or something outside changed the folder (junction deleted to the Recycle Bin,
    /// id-folder deny removed, an extra junction to the folder). Repairs go toward Locked only.
    /// </summary>
    NeedsRepair,

    /// <summary>v2: something that is not our junction (a real folder, a file, a junction elsewhere) is at the old path.</summary>
    Conflict,

    /// <summary>
    /// v2: the old path is a real folder and the id folder is absent or empty (a v1 entry, an adoption that never ran, or
    /// an adopted folder put back by hand, docs/RECOVERY.md 2.3 A). <see cref="FolderMigration.GetState"/> reports it only
    /// for an Adopted entry put back by hand ("needs attention"); other entries read with the old rules.
    /// </summary>
    NotAdopted,

    /// <summary>
    /// v2: the entry's store id can't be read on this Windows account (DPAPI lost after a Windows reinstall or from another
    /// account, or the saved id is missing or damaged). Shown as "needs attention"; <see cref="FolderRecovery"/> ("Recover
    /// folders") finds the id again from the store's <c>&lt;id&gt;.origin</c> files. Reported by
    /// <see cref="FolderMigration.GetState"/> only.
    /// </summary>
    NeedsRecovery,
}
