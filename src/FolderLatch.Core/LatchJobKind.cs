namespace FolderLatch.Core;

/// <summary>What a <see cref="LatchJob"/> asks the latch worker to do.</summary>
public enum LatchJobKind
{
    /// <summary>Lock every folder (Lock all, Win+L, shortcut, lock on start).</summary>
    LockAll,

    /// <summary>Lock one folder (its Lock button, auto-lock).</summary>
    Lock,

    /// <summary>Unlock one folder (after the code).</summary>
    Unlock,

    /// <summary>Automatic repair of a NeedsRepair folder: a lock (repairs go toward Locked only).</summary>
    Repair,

    /// <summary>Re-read folder states (watcher event, window or menu opened, resume).</summary>
    Refresh,

    /// <summary>Other work in order (settings changes, conversion).</summary>
    Task,
}
