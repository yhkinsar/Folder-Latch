using Microsoft.Win32.SafeHandles;

namespace FolderLatch.Core;

/// <summary>
/// Finds the files and folders inside latched (real, store) folders that shortcuts point to: .lnk files, Recent items,
/// jump lists and Quick Access pins (docs/LOCK-V2-DESIGN.md section 5).
/// <para>
/// Every source file is read once and parsed as bytes; no link is resolved through the shell and no source file is ever
/// changed. Each link is resolved two ways: (a) its tracker object IDs, opened by ID on every volume that holds one of
/// the roots (one hint handle per volume); (b) its stored paths, opened for attributes only (an old path that is still a
/// junction leads to the real folder; a path already in the store opens directly; an optional old-path map covers a
/// removed junction). A hit counts only if its final path is strictly inside a root. Paths on volumes that hold no root
/// and network paths are never opened.
/// </para>
/// </summary>
public sealed class ShortcutScanner : IShortcutScanner
{
    private const long MaxSourceFileBytes = 64L * 1024 * 1024;

    // Dehydrated cloud files (OneDrive Desktop etc.): reading them would download them, so they are left alone.
    private const FileAttributes SkipFileAttributes =
        FileAttributes.Offline | (FileAttributes)0x00040000 /* RECALL_ON_OPEN */ | (FileAttributes)0x00400000 /* RECALL_ON_DATA_ACCESS */;

    private readonly IReadOnlyList<string> _topLevelSources;
    private readonly IReadOnlyList<string> _recursiveSources;

    /// <summary>Scans the given sources. Each entry is a directory (its shortcut files are read) or a single file.</summary>
    /// <param name="topLevelSources">Directories read without subfolders, or single files.</param>
    /// <param name="recursiveSources">Directories read with all subfolders (junctions inside are not followed).</param>
    public ShortcutScanner(IEnumerable<string> topLevelSources, IEnumerable<string>? recursiveSources = null)
    {
        ArgumentNullException.ThrowIfNull(topLevelSources);
        _topLevelSources = topLevelSources.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        _recursiveSources = (recursiveSources ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
    }

    /// <summary>Directories and files read without subfolders.</summary>
    internal IReadOnlyList<string> TopLevelSources => _topLevelSources;

    /// <summary>Directories read with subfolders.</summary>
    internal IReadOnlyList<string> RecursiveSources => _recursiveSources;

    /// <summary>
    /// The product's fixed source list: Recent (*.lnk), AutomaticDestinations (incl. Quick Access pins),
    /// CustomDestinations, the user's and the public Desktop, the user's and the all-users Start Menu (recursive).
    /// </summary>
    public static ShortcutScanner CreateDefault()
    {
        var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        var topLevel = new List<string>();
        if (recent.Length > 0)
        {
            topLevel.Add(recent);
            topLevel.Add(Path.Combine(recent, "AutomaticDestinations"));
            topLevel.Add(Path.Combine(recent, "CustomDestinations"));
        }

        topLevel.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        topLevel.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        var recursive = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        };
        return new ShortcutScanner(topLevel, recursive);
    }

    /// <inheritdoc />
    public IReadOnlyList<ShortcutTarget> FindTargets(IReadOnlyList<string> realFolderRoots, CancellationToken cancellationToken = default) =>
        Scan(realFolderRoots, null, cancellationToken).Targets;

    /// <summary>Scans all sources once for targets inside <paramref name="realFolderRoots"/>.</summary>
    /// <param name="realFolderRoots">Real (store) folders. Missing, network and unopenable roots are ignored.</param>
    /// <param name="oldPathsByRoot">
    /// Optional: root → old visible path. A stored path under an old path is mapped into its root before it is opened,
    /// so links by path still count after the junction was removed (lock order B).
    /// </param>
    /// <param name="cancellationToken">Checked before each source file and each link.</param>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public ShortcutScanResult Scan(IReadOnlyList<string> realFolderRoots, IReadOnlyDictionary<string, string>? oldPathsByRoot = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(realFolderRoots);
        cancellationToken.ThrowIfCancellationRequested();
        var roots = OpenRoots(realFolderRoots, oldPathsByRoot);
        try
        {
            return roots.Count == 0
                ? new ShortcutScanResult([], [], 0, 0)
                : new Run(roots).Execute(EnumerateSourceFiles(cancellationToken), cancellationToken);
        }
        finally
        {
            foreach (var root in roots)
            {
                root.Handle.Dispose();
            }
        }
    }

    private static List<Root> OpenRoots(IReadOnlyList<string> realFolderRoots, IReadOnlyDictionary<string, string>? oldPathsByRoot)
    {
        var roots = new List<Root>();
        foreach (var given in realFolderRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(given) || !Path.IsPathFullyQualified(given) || ScannerNative.IsNetworkOrUnknown(given))
            {
                continue;
            }

            var handle = ScannerNative.OpenForAttributes(given);
            if (handle is null)
            {
                continue;
            }

            var final = ScannerNative.FinalPath(handle)?.TrimEnd('\\');
            var mount = final is null ? null : ScannerNative.VolumeMountPoint(final);
            var volume = mount is null ? null : ScannerNative.VolumeGuidPath(mount);
            var id = ScannerNative.GetFileId(handle);
            if (final is null || mount is null || volume is null || id is null
                || roots.Any(r => string.Equals(r.FinalPath, final, StringComparison.OrdinalIgnoreCase)))
            {
                handle.Dispose();
                continue;
            }

            string? oldPath = null;
            if (oldPathsByRoot is not null && oldPathsByRoot.TryGetValue(given, out var old) && !string.IsNullOrWhiteSpace(old))
            {
                oldPath = Path.TrimEndingDirectorySeparator(old);
            }

            roots.Add(new Root(final, mount, volume, id.Value.VolumeSerial, handle, oldPath));
        }

        return roots;
    }

    private IEnumerable<string> EnumerateSourceFiles(CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, recursive) in _topLevelSources.Select(s => (s, false)).Concat(_recursiveSources.Select(s => (s, true))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(source) || ScannerNative.IsNetworkOrUnknown(source))
            {
                continue;
            }

            if (File.Exists(source))
            {
                if (seen.Add(source))
                {
                    yield return source;
                }

                continue;
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = SkipFileAttributes | FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            IEnumerable<string> files;
            try
            {
                files = Directory.Exists(source) ? Directory.EnumerateFiles(source, "*", options) : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            using var enumerator = files.GetEnumerator();
            while (true)
            {
                string file;
                try
                {
                    if (!enumerator.MoveNext())
                    {
                        break;
                    }

                    file = enumerator.Current;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    break;
                }

                if (KindOf(file) != SourceKind.None && seen.Add(file))
                {
                    yield return file;
                }
            }
        }
    }

    private static SourceKind KindOf(string file)
    {
        if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return SourceKind.Link;
        }

        if (file.EndsWith(".automaticDestinations-ms", StringComparison.OrdinalIgnoreCase))
        {
            return SourceKind.Automatic;
        }

        return file.EndsWith(".customDestinations-ms", StringComparison.OrdinalIgnoreCase) ? SourceKind.Custom : SourceKind.None;
    }

    private enum SourceKind
    {
        None,
        Link,
        Automatic,
        Custom,
    }

    private enum ReadOutcome
    {
        Read,
        Gone,
        Unreadable,
    }

    /// <summary>A root opened for this scan. The handle doubles as the volume hint for object-ID lookups.</summary>
    private sealed record Root(string FinalPath, string MountPoint, string VolumeGuidPath, ulong VolumeSerial, SafeFileHandle Handle,
        string? OldPath);

    /// <summary>State of one scan.</summary>
    private sealed class Run(List<Root> roots)
    {
        private readonly List<Root> _volumeHints = roots.GroupBy(r => r.VolumeGuidPath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).ToList();

        private readonly HashSet<(string Volume, UInt128 Id)> _seen = [];
        private readonly List<ShortcutTarget> _targets = [];
        private readonly List<string> _skipped = [];
        private int _sourceFiles;
        private int _links;

        public ShortcutScanResult Execute(IEnumerable<string> files, CancellationToken cancellationToken)
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var outcome = Read(file, out var links);
                if (outcome == ReadOutcome.Unreadable)
                {
                    _skipped.Add(file);
                }

                if (outcome != ReadOutcome.Read)
                {
                    continue;
                }

                _sourceFiles++;
                foreach (var link in links)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _links++;
                    Resolve(link);
                }
            }

            return new ShortcutScanResult(_targets, _skipped, _sourceFiles, _links);
        }

        private static ReadOutcome Read(string file, out List<ShellLinkData> links)
        {
            links = [];
            var kind = KindOf(file);
            if (kind == SourceKind.Automatic)
            {
                var streams = JumpListFile.ReadAutomatic(file, out var hr);
                if (streams is null)
                {
                    // STG_E_FILENOTFOUND / STG_E_PATHNOTFOUND and their Win32 forms: deleted since it was listed.
                    return hr is unchecked((int)0x80030002) or unchecked((int)0x80030003) or unchecked((int)0x80070002)
                        or unchecked((int)0x80070003)
                        ? ReadOutcome.Gone
                        : ReadOutcome.Unreadable;
                }

                links = streams.Select(s => ShellLinkFile.Parse(s)).OfType<ShellLinkData>().ToList();
                return ReadOutcome.Read;
            }

            byte[] bytes;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 1, FileOptions.None);
                if (stream.Length > MaxSourceFileBytes)
                {
                    return ReadOutcome.Gone; // not a real shortcut file; nothing to read
                }

                bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return ReadOutcome.Gone;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return ReadOutcome.Unreadable;
            }

            links = kind == SourceKind.Link
                ? ShellLinkFile.Parse(bytes) is { } one ? [one] : []
                : JumpListFile.ParseCustom(bytes);
            return ReadOutcome.Read;
        }

        private void Resolve(ShellLinkData link)
        {
            // (a) Distributed link tracking: the target's object ID, on every volume that holds a root.
            foreach (var objectId in link.ObjectIds())
            {
                foreach (var hint in _volumeHints)
                {
                    using var handle = ScannerNative.OpenByObjectId(hint.Handle, objectId);
                    if (handle is not null)
                    {
                        Accept(handle);
                        break; // an object ID is unique on a volume; a hit ends the search for this ID
                    }
                }
            }

            // (b) Stored paths. A network link is never opened by path.
            if (link.IsNetwork)
            {
                return;
            }

            foreach (var stored in link.Paths())
            {
                var path = MapToCandidate(stored);
                if (path is null)
                {
                    continue;
                }

                using var handle = ScannerNative.OpenForAttributes(path);
                if (handle is not null)
                {
                    Accept(handle);
                }
            }
        }

        /// <summary>The path to open for a stored path, or null when it is not on a volume that holds a root.</summary>
        private string? MapToCandidate(string stored)
        {
            var path = stored.StartsWith(@"\\?\", StringComparison.Ordinal) && stored.Length > 6 && stored[5] == ':'
                ? stored[4..]
                : stored;
            if (path.Length < 3 || path[1] != ':' || path[2] != '\\')
            {
                return null; // UNC, device or relative path: never opened
            }

            foreach (var root in roots)
            {
                if (root.OldPath is { } old && IsSameOrInside(path, old))
                {
                    return root.FinalPath + path[old.Length..];
                }
            }

            foreach (var root in roots)
            {
                if (path.StartsWith(root.MountPoint, StringComparison.OrdinalIgnoreCase))
                {
                    return path;
                }
            }

            return null;
        }

        private void Accept(SafeFileHandle handle)
        {
            var final = ScannerNative.FinalPath(handle);
            if (final is null)
            {
                return;
            }

            var owner = roots.FirstOrDefault(r => final.StartsWith(r.FinalPath + "\\", StringComparison.OrdinalIgnoreCase)
                && final.Length > r.FinalPath.Length + 1);
            if (owner is null)
            {
                return; // outside every root (the root itself is covered by its own deny)
            }

            var id = ScannerNative.GetFileId(handle);
            var isDirectory = ScannerNative.IsDirectory(handle);
            if (id is null || isDirectory is null || id.Value.VolumeSerial != owner.VolumeSerial)
            {
                return; // e.g. another volume mounted inside the root
            }

            if (_seen.Add((owner.VolumeGuidPath, id.Value.FileId)))
            {
                _targets.Add(new ShortcutTarget(owner.VolumeGuidPath, id.Value.FileId, Path.TrimEndingDirectorySeparator(final),
                    isDirectory.Value));
            }
        }

        private static bool IsSameOrInside(string path, string folder) =>
            path.Equals(folder, StringComparison.OrdinalIgnoreCase)
            || (path.Length > folder.Length && path[folder.Length] == '\\'
                && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
    }
}
