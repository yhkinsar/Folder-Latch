using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>One line of the folder list in the status window (only shown after the code was entered).</summary>
/// <param name="State">Display state (icon colour).</param>
/// <param name="Status">The line under the name.</param>
/// <param name="Warning">Show the status in the warning colour.</param>
/// <param name="CanOpen">Show Open. <paramref name="CanLock"/> / <paramref name="CanUnlock"/>: show Lock / Unlock.</param>
/// <param name="Enabled">False while an operation on this folder runs (buttons disabled).</param>
internal sealed record FolderRow(
    string Path,
    string Name,
    LatchState State,
    string Status,
    bool Warning,
    bool CanOpen,
    bool CanLock,
    bool CanUnlock,
    bool Enabled);
