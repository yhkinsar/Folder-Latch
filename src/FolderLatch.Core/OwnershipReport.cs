namespace FolderLatch.Core;

/// <summary>What the elevated helper (<see cref="OwnershipRepair.Run"/>) did. Counts of objects, no names.</summary>
/// <param name="Changed">Objects whose owner was set to the invoking user.</param>
/// <param name="Unchanged">Objects the invoking user already owned (nothing written).</param>
/// <param name="Skipped">Paths or objects refused by a check (not a store, a link, outside the id folder, no exact origin, ...) or gone.</param>
/// <param name="Errors">Objects that could not be changed.</param>
public sealed record OwnershipReport(int Changed, int Unchanged, int Skipped, int Errors);
