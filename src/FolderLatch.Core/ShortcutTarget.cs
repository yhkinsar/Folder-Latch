namespace FolderLatch.Core;

/// <summary>A file or folder inside a latched folder that a shortcut points to.</summary>
public sealed record ShortcutTarget(string VolumeGuidPath, UInt128 FileId, string Path, bool IsDirectory);
