namespace FolderLatch.Core;

/// <summary>State of the latched folder as reported by <see cref="Latch.GetState"/>.</summary>
public enum LatchState
{
    /// <summary>The folder exists and has no FolderLatch Deny rule.</summary>
    Unlocked,

    /// <summary>The folder exists and has the FolderLatch Deny rule.</summary>
    Locked,

    /// <summary>The folder does not exist (or the path is empty).</summary>
    Missing,
}
