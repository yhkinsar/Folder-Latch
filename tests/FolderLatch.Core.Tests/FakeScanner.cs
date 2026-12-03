namespace FolderLatch.Core.Tests;

/// <summary>A scanner that "finds" chosen files and folders (relative to each real folder root that exists there).</summary>
internal sealed class FakeScanner(params string[] relativePaths) : IShortcutScanner
{
    public int Calls { get; private set; }

    public List<IReadOnlyList<string>> RootsSeen { get; } = [];

    /// <summary>Thrown by the next scans instead of returning targets.</summary>
    public Exception? Throw { get; set; }

    /// <summary>Extra targets returned as they are (e.g. outside every root or on another volume).</summary>
    public List<ShortcutTarget> Extra { get; } = [];

    public IReadOnlyList<ShortcutTarget> FindTargets(IReadOnlyList<string> realFolderRoots, CancellationToken cancellationToken = default)
    {
        Calls++;
        RootsSeen.Add(realFolderRoots);
        if (Throw is not null)
        {
            throw Throw;
        }

        var result = new List<ShortcutTarget>(Extra);
        foreach (var root in realFolderRoots)
        {
            foreach (var relative in relativePaths)
            {
                var path = Path.Combine(root, relative);
                if (Path.Exists(path))
                {
                    result.Add(TargetFor(path));
                }
            }
        }

        return result;
    }

    public static ShortcutTarget TargetFor(string path)
    {
        using var handle = FileIds.OpenForMetadata(path);
        return new ShortcutTarget(FileIds.GetVolumeGuidPath(path), FileIds.GetFileId(handle), FileIds.GetFinalPath(handle),
            FileIds.IsDirectory(handle));
    }
}
