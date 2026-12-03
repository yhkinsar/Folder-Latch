namespace FolderLatch.Core;

/// <summary>One settings entry whose store id was found again by <see cref="FolderRecovery.Analyze"/>.</summary>
/// <param name="Path">The entry's path, as in the settings.</param>
/// <param name="Id">The store id from the one <c>&lt;id&gt;.origin</c> file that names exactly this path.</param>
public sealed record RecoveryMatch(string Path, string Id);
