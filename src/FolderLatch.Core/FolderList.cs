namespace FolderLatch.Core;

/// <summary>Rules for the list of latched folders, and locking all of them.</summary>
public static class FolderList
{
    public const int MaxFolders = 10;

    /// <summary>
    /// Checks a folder before adding it to the list: not more than <see cref="MaxFolders"/>, not already in the
    /// list, and not inside (or containing) a folder in the list. Path safety is <see cref="PathGuard"/>'s job.
    /// Returns null if it may be added, else a reason for the UI.
    /// </summary>
    public static string? CheckCanAdd(string candidate, IEnumerable<string> existing)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidate);
        var list = existing.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();

        foreach (var path in list)
        {
            if (IsSamePath(candidate, path))
            {
                return "This folder is already in the list.";
            }

            if (IsInside(candidate, path))
            {
                return $"This folder is inside a folder that is already latched ({path}).";
            }

            if (IsInside(path, candidate))
            {
                return $"This folder contains a folder that is already latched ({path}). Remove that one first.";
            }
        }

        if (list.Count >= MaxFolders)
        {
            return $"FolderLatch can latch at most {MaxFolders} folders.";
        }

        return null;
    }

    /// <summary>Case-insensitive comparison of two full paths, ignoring a trailing separator.</summary>
    public static bool IsSamePath(string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>True if <paramref name="child"/> is strictly inside <paramref name="parent"/>.</summary>
    public static bool IsInside(string child, string parent) =>
        Normalize(child).StartsWith(Normalize(parent) + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Locks every folder. One failure (e.g. a disconnected drive) never stops the others.
    /// Missing folders are skipped and reported as <see cref="LatchState.Missing"/>.
    /// </summary>
    public static IReadOnlyList<LockResult> LockAll(IEnumerable<string> paths)
    {
        var results = new List<LockResult>();
        foreach (var path in paths)
        {
            try
            {
                if (Latch.GetState(path) == LatchState.Missing)
                {
                    results.Add(new LockResult(path, LatchState.Missing, null));
                    continue;
                }

                Latch.Lock(path);
                results.Add(new LockResult(path, LatchState.Locked, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                           or ArgumentException or System.Security.SecurityException)
            {
                results.Add(new LockResult(path, SafeState(path), ex.Message));
            }
        }

        return results;
    }

    private static LatchState SafeState(string path)
    {
        try
        {
            return Latch.GetState(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return LatchState.Missing;
        }
    }

    private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');
}
