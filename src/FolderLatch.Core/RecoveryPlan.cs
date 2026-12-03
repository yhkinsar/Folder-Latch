namespace FolderLatch.Core;

/// <summary>
/// What "Recover folders" found for the entries that need it (<see cref="FolderRecovery.Analyze"/>). Every such entry is in
/// exactly one list.
/// </summary>
/// <param name="Matches">Found exactly, and this Windows user owns the store, the id folder and every recorded target.</param>
/// <param name="NeedOwnership">
/// Paths whose store can't be listed, or whose store, id folder or a recorded target belongs to another account (e.g. the
/// account before a Windows reinstall): the elevated helper (<see cref="OwnershipRepair"/>) must give them to this user.
/// </param>
/// <param name="Unmatched">Paths with no exact origin (or several), no store, no id folder, or a link to elsewhere.</param>
public sealed record RecoveryPlan(IReadOnlyList<RecoveryMatch> Matches, IReadOnlyList<string> NeedOwnership, IReadOnlyList<string> Unmatched)
{
    /// <summary>True if the elevated helper is needed before everything can be recovered.</summary>
    public bool NeedsElevation => NeedOwnership.Count > 0;

    /// <summary>Entries that needed recovery when the plan was made.</summary>
    public int Total => Matches.Count + NeedOwnership.Count + Unmatched.Count;
}
