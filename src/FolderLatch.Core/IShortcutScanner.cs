namespace FolderLatch.Core;

/// <summary>Finds shortcut targets inside the given real (store) folder roots.</summary>
public interface IShortcutScanner
{
    IReadOnlyList<ShortcutTarget> FindTargets(IReadOnlyList<string> realFolderRoots, CancellationToken cancellationToken = default);
}
