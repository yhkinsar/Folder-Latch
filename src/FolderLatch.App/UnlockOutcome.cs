namespace FolderLatch.App;

/// <summary>What happened to an unlock request.</summary>
internal enum UnlockOutcome
{
    /// <summary>The folder is unlocked.</summary>
    Unlocked,

    /// <summary>The folder is being converted; it unlocks when that has finished (the callback runs again then).</summary>
    Deferred,

    /// <summary>A lock came in first (lock wins): nothing was unlocked.</summary>
    Superseded,

    /// <summary>The unlock failed; the message says why.</summary>
    Failed,
}
