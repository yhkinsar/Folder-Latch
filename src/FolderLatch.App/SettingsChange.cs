using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>A Save in Settings, applied by the latch worker: new options and code, folders to adopt and folders to release.</summary>
/// <param name="Options">The form's result: options and code hash are copied; its folder list is not used.</param>
/// <param name="Added">New folders (already checked by the form), adopted in this order.</param>
/// <param name="Removed">Folders to release (moved back and forgotten).</param>
internal sealed record SettingsChange(LatchSettings Options, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

