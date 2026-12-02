namespace FolderLatch.Core;

/// <summary>Outcome of locking one folder in <see cref="FolderList.LockAll"/>.</summary>
/// <param name="Path">The folder.</param>
/// <param name="State">State afterwards: Locked on success, Missing if the folder wasn't found, else as before.</param>
/// <param name="Error">Why locking failed, or null.</param>
public sealed record LockResult(string Path, LatchState State, string? Error)
{
    public bool Succeeded => Error is null && State == LatchState.Locked;
}
