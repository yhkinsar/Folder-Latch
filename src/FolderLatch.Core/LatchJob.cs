namespace FolderLatch.Core;

/// <summary>One request to the app's latch worker (see <see cref="LatchQueue"/>).</summary>
public sealed class LatchJob
{
    private LatchJob(LatchJobKind kind, string? path, IEnumerable<string>? paths, object? token)
    {
        Kind = kind;
        Path = path;
        if (paths is not null)
        {
            Paths = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        }

        if (token is not null)
        {
            Tokens.Add(token);
        }
    }

    public LatchJobKind Kind { get; }

    /// <summary>The folder for Lock, Unlock and Repair; null otherwise.</summary>
    public string? Path { get; }

    /// <summary>Refresh only: the folders to re-read, or null for all.</summary>
    public HashSet<string>? Paths { get; private set; }

    /// <summary>
    /// Caller data (e.g. callbacks), kept in order. When a job is merged into an equal one already queued, its tokens are
    /// appended there; when a job is dropped (lock wins), the caller gets it back with its tokens.
    /// </summary>
    public List<object> Tokens { get; } = [];

    /// <summary>True for the kinds that lock (they run before everything else).</summary>
    public bool IsLock => Kind is LatchJobKind.LockAll or LatchJobKind.Lock or LatchJobKind.Repair;

    public static LatchJob LockAll(object? token = null) => new(LatchJobKind.LockAll, null, null, token);

    public static LatchJob Lock(string path, object? token = null) => new(LatchJobKind.Lock, Required(path), null, token);

    public static LatchJob Unlock(string path, object? token = null) => new(LatchJobKind.Unlock, Required(path), null, token);

    public static LatchJob Repair(string path) => new(LatchJobKind.Repair, Required(path), null, null);

    /// <summary>Re-read the state of <paramref name="paths"/>, or of every folder when null.</summary>
    public static LatchJob Refresh(IEnumerable<string>? paths = null) => new(LatchJobKind.Refresh, null, paths, null);

    /// <summary>Any other work (settings changes, conversion): runs in order, after queued locks.</summary>
    public static LatchJob Task(object token) => new(LatchJobKind.Task, null, null, token ?? throw new ArgumentNullException(nameof(token)));

    public bool IsFor(string path) => Path is not null && FolderList.IsSamePath(Path, path);

    internal void MergeRefresh(LatchJob other)
    {
        if (Paths is null || other.Paths is null)
        {
            Paths = null; // all
        }
        else
        {
            Paths.UnionWith(other.Paths);
        }
    }

    private static string Required(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return path;
    }
}
