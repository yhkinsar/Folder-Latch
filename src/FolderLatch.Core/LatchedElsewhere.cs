namespace FolderLatch.Core;

/// <summary>
/// The "refuse to take over an already-latched folder" rule (AGENTS.md safety rules) for both lock kinds, so deleting
/// the settings file can't be used to set a new code. Run it in Setup and for every folder added in Settings that was
/// not in the saved list.
/// </summary>
public static class LatchedElsewhere
{
    /// <summary>
    /// Null if <paramref name="path"/> is not latched by another FolderLatch setup, else a reason for the UI. Latched means:
    /// a v0.1–v1.0 lock on the folder (an unreadable ACL counts); a junction into a <c>.folderlatch-store</c> (an unlocked
    /// v2 folder); or a <c>.folderlatch-store</c> in the folder's parent that none of <paramref name="knownFolders"/>
    /// shares (a v2 store left by settings that are gone; a locked v2 folder there has no old path to choose, so the
    /// store itself is the sign).
    /// </summary>
    /// <param name="path">The candidate (full path).</param>
    /// <param name="knownFolders">Folders in the current settings (empty in Setup).</param>
    public static string? Check(string path, IEnumerable<string> knownFolders)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(knownFolders);
        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(full);

        FileAttributes? attributes;
        try
        {
            attributes = File.GetAttributes(full);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            attributes = null;
        }

        if (attributes is { } a && a.HasFlag(FileAttributes.ReparsePoint))
        {
            if (TargetIsInStore(full))
            {
                return Message;
            }
        }
        else if (attributes is not null && JunctionLatch.IsOldStyleLocked(full))
        {
            return Message;
        }

        if (parent is not null && Path.Exists(Path.Combine(parent, JunctionLatch.StoreName))
            && !knownFolders.Any(k => !string.IsNullOrWhiteSpace(k)
                                      && FolderList.IsSamePath(Path.GetDirectoryName(Path.GetFullPath(k).TrimEnd('\\', '/')), parent)))
        {
            return Message;
        }

        return null;
    }

    private const string Message =
        "This folder is already latched, and FolderLatch can't take over a latched folder without its settings. " +
        "Unlock it manually first (see docs/RECOVERY.md).";

    private static bool TargetIsInStore(string link)
    {
        try
        {
            return Junction.GetTarget(link) is { } target
                   && target.Split('\\').Any(s => s.Equals(JunctionLatch.StoreName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return true; // can't tell: fail safe
        }
    }
}
