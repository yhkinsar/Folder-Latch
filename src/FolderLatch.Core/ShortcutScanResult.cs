namespace FolderLatch.Core;

/// <summary>Outcome of one <see cref="ShortcutScanner.Scan"/>.</summary>
/// <param name="Targets">Distinct targets inside the given roots (by volume + file ID), in the order found.</param>
/// <param name="SkippedSources">
/// Source files that exist but could not be read (e.g. a jump list held with FileShare.None). Not retried here; the
/// caller records "scan incomplete" and the next lock rescans everything. Paths are for logs only, never for the UI.
/// </param>
/// <param name="SourceFiles">Source files read.</param>
/// <param name="Links">Shell links parsed from them.</param>
public sealed record ShortcutScanResult(
    IReadOnlyList<ShortcutTarget> Targets,
    IReadOnlyList<string> SkippedSources,
    int SourceFiles,
    int Links)
{
    /// <summary>True when every source file was read.</summary>
    public bool IsComplete => SkippedSources.Count == 0;
}
