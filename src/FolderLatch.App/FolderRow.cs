using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>One line of the folder list in the status window (only shown after the code was entered).</summary>
internal sealed record FolderRow(string Path, string Name, LatchState State, string AutoLock);
