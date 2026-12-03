namespace FolderLatch.Core;

/// <summary>
/// Adoption status of one folder in the v3 settings file (<see cref="FolderEntry.Status"/>; docs/LOCK-V2-DESIGN.md
/// sections 1, 4 and 7). Saved as text. Written BEFORE the disk step it announces, so a crash is repaired on the next start.
/// </summary>
public enum FolderStatus
{
    /// <summary>A v0.1–v1.0 entry (or an adoption that never reached the rename): the folder is a real folder at its path.</summary>
    NotAdopted,

    /// <summary>Adoption of an unlocked folder has started (A2): the id is saved, the rename may or may not have happened.</summary>
    Pending,

    /// <summary>Lock v2: the folder lives in the store and the id is saved.</summary>
    Adopted,

    /// <summary>
    /// A folder locked by v1.0 or earlier is being converted (M1 rename while locked, then M2 removing the old inherited
    /// deny in the background). Resumed after a restart; the folder stays hidden throughout.
    /// </summary>
    Migrating,
}
