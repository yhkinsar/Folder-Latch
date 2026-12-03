namespace FolderLatch.Core;

/// <summary>Outcome of <see cref="FolderRecovery.Apply"/>: counts only, never names (privacy rule).</summary>
/// <param name="Recovered">Entries whose id was protected again for this user.</param>
/// <param name="NotRecovered">Entries that still need recovery afterwards ("needs attention").</param>
public sealed record RecoveryResult(int Recovered, int NotRecovered);
