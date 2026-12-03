namespace FolderLatch.Core;

/// <summary>One line of a deny record: a shortcut target that gets (or got) a per-file deny.</summary>
/// <param name="FileId">The 128-bit NTFS file ID. The key: the path may be stale after a rename.</param>
/// <param name="IsDirectory">Folder (deny ReadData) or file (deny ReadData | Execute).</param>
/// <param name="Path">The real path when it was recorded. A hint for manual recovery only.</param>
public sealed record RecordedTarget(UInt128 FileId, bool IsDirectory, string Path);
