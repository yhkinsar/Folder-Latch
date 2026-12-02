using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// Notices changes made outside the app without polling (REVIEW-PLAN B, docs/LOCK-V2-DESIGN.md section 9): one
/// non-recursive <see cref="FileSystemWatcher"/> per latched folder's PARENT, NotifyFilter DirectoryName | Attributes |
/// Security, filtered to the folders' names and <c>.folderlatch-store</c>. Catches the junction vanishing (Recycle Bin) or
/// appearing, a new folder at the old path, renames, and ACL/attribute changes on the folder or the store. Events are
/// collected on the UI thread for ~250 ms, then only the folders concerned are re-read.
/// <para>
/// Not watched: parents that don't exist (drive missing) and removable drives (an open watcher would block "Safely
/// remove"); a watcher that fails (buffer overflow, drive gone) is dropped and its folders re-read. <see cref="Sync"/>
/// re-creates what is missing; the app calls it when the window or tray menu opens, after resume and session unlock, and
/// when the folder list changes. A watcher waits in the kernel: nothing runs while nothing changes.
/// </para>
/// </summary>
internal sealed class ParentWatchers : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(250);

    private readonly SynchronizationContext _ui;
    private readonly Action<IReadOnlyCollection<string>> _changed;
    private readonly Dictionary<string, (FileSystemWatcher Watcher, string[] Folders)> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer _debounce;
    private bool _disposed;

    /// <param name="ui">The UI thread's context (events arrive on thread-pool threads).</param>
    /// <param name="changed">Called on the UI thread with the folders to re-read.</param>
    public ParentWatchers(SynchronizationContext ui, Action<IReadOnlyCollection<string>> changed)
    {
        _ui = ui;
        _changed = changed;
        _debounce = new System.Windows.Forms.Timer { Interval = (int)Debounce.TotalMilliseconds };
        _debounce.Tick += (_, _) => Flush();
    }

    /// <summary>Watches the parents of <paramref name="folders"/> (UI thread): creates missing watchers, drops unneeded ones.</summary>
    public void Sync(IEnumerable<string> folders)
    {
        if (_disposed)
        {
            return;
        }

        var list = folders.Where(f => !string.IsNullOrWhiteSpace(f) && Path.IsPathFullyQualified(f))
            .Select(f => Path.GetFullPath(f).TrimEnd('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var byParent = list
            .Where(f => Path.GetDirectoryName(f) is not null)
            .GroupBy(f => Path.GetDirectoryName(f)!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        foreach (var parent in _watchers.Keys.ToList())
        {
            if (!byParent.TryGetValue(parent, out var wanted) || !SameNames(wanted, _watchers[parent].Folders))
            {
                Drop(parent);
            }
        }

        foreach (var (parent, names) in byParent)
        {
            if (!_watchers.ContainsKey(parent) && Create(parent, names) is { } watcher)
            {
                _watchers[parent] = (watcher, names);
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _debounce.Dispose();
        foreach (var parent in _watchers.Keys.ToList())
        {
            Drop(parent);
        }
    }

    private FileSystemWatcher? Create(string parent, string[] folders)
    {
        try
        {
            if (!Directory.Exists(parent) || IsRemovable(parent))
            {
                return null;
            }

            var watcher = new FileSystemWatcher(parent)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.Attributes | NotifyFilters.Security,
            };
            foreach (var folder in folders)
            {
                watcher.Filters.Add(Path.GetFileName(folder));
            }

            watcher.Filters.Add(JunctionLatch.StoreName);
            watcher.Created += (_, e) => OnEvent(parent, e.Name, null);
            watcher.Deleted += (_, e) => OnEvent(parent, e.Name, null);
            watcher.Changed += (_, e) => OnEvent(parent, e.Name, null);
            watcher.Renamed += (_, e) => OnEvent(parent, e.Name, e.OldName);
            watcher.Error += (_, _) => _ui.Post(_ => OnError(parent), null);
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or PlatformNotSupportedException)
        {
            return null; // tried again at the next Sync
        }
    }

    /// <summary>Thread-pool thread: map the name to folders, hand over to the UI thread.</summary>
    private void OnEvent(string parent, string? name, string? oldName) =>
        _ui.Post(_ =>
        {
            if (_disposed || !_watchers.TryGetValue(parent, out var w))
            {
                return;
            }

            foreach (var folder in w.Folders)
            {
                var folderName = Path.GetFileName(folder);
                if (Matches(name, folderName) || Matches(oldName, folderName)
                    || Matches(name, JunctionLatch.StoreName) || Matches(oldName, JunctionLatch.StoreName))
                {
                    _pending.Add(folder);
                }
            }

            if (_pending.Count > 0)
            {
                _debounce.Stop();
                _debounce.Start();
            }
        }, null);

    /// <summary>Buffer overflow or the directory went away: drop the watcher and re-read its folders.</summary>
    private void OnError(string parent)
    {
        if (_disposed || !_watchers.TryGetValue(parent, out var w))
        {
            return;
        }

        Drop(parent);
        _pending.UnionWith(w.Folders);
        _debounce.Stop();
        _debounce.Start();
    }

    private void Flush()
    {
        _debounce.Stop();
        if (_pending.Count == 0 || _disposed)
        {
            return;
        }

        var paths = _pending.ToList();
        _pending.Clear();
        _changed(paths);
    }

    private void Drop(string parent)
    {
        if (_watchers.Remove(parent, out var w))
        {
            w.Watcher.EnableRaisingEvents = false;
            w.Watcher.Dispose();
        }
    }

    private static bool Matches(string? name, string expected) =>
        name is not null && string.Equals(name.TrimEnd('\\'), expected, StringComparison.OrdinalIgnoreCase);

    private static bool SameNames(string[] a, string[] b) =>
        a.Length == b.Length && a.All(x => b.Contains(x, StringComparer.OrdinalIgnoreCase));

    private static bool IsRemovable(string path)
    {
        var root = Path.GetPathRoot(path);
        return root is null || new DriveInfo(root).DriveType is not DriveType.Fixed;
    }
}
