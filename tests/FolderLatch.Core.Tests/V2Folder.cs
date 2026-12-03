namespace FolderLatch.Core.Tests;

/// <summary>
/// A throw-away v2 test folder in %TEMP%: <c>Private</c> with three shortcut targets (a file, a nested file, a folder)
/// and one file nobody points to. Not adopted yet. Removes every v2 deny and the tree afterwards.
/// </summary>
internal sealed class V2Folder : IDisposable
{
    public static readonly string[] TargetNames = ["a.txt", Path.Combine("sub", "b.txt"), "dir"];

    private readonly TempFolder _temp = new();

    public V2Folder()
    {
        _temp.WriteFile("a.txt", "a");
        _temp.WriteFile(Path.Combine("sub", "b.txt"), "b");
        _temp.WriteFile(Path.Combine("dir", "c.txt"), "c");
        _temp.WriteFile("other.txt", "other");
        Folder = AdoptedFolder.CreateNew(_temp.Private);
        Scanner = new FakeScanner(TargetNames);
    }

    public string Root => _temp.Root;

    public AdoptedFolder Folder { get; }

    public FakeScanner Scanner { get; }

    /// <summary>Real paths of the three targets.</summary>
    public IEnumerable<string> RealTargets => TargetNames.Select(n => Path.Combine(Folder.IdFolder, n));

    public void Dispose() => _temp.Dispose();

    public AdoptedFolder Adopted()
    {
        JunctionLatch.Adopt(Folder);
        return Folder;
    }

    public AdoptedFolder Locked()
    {
        JunctionLatch.Adopt(Folder);
        JunctionLatch.Lock(Folder, Scanner);
        AssertLocked(Folder);
        return Folder;
    }

    /// <summary>Locked: old path gone, store and id folder unlistable, every target denied by its real path.</summary>
    public void AssertLocked(AdoptedFolder folder, bool targetsDenied = true)
    {
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        Assert.False(Path.Exists(folder.Path));
        Assert.False(File.Exists(Path.Combine(folder.Path, "a.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder.Store));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder.IdFolder));
        if (targetsDenied)
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "a.txt")));
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "sub", "b.txt")));
            Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(Path.Combine(folder.IdFolder, "dir")));
        }

        // Known gap (docs/LOCK-V2-DESIGN.md section 5): a file nobody points to opens by its exact real path.
        Assert.Equal("other", File.ReadAllText(Path.Combine(folder.IdFolder, "other.txt")));
    }

    /// <summary>Unlocked: everything opens through the old path, no v2 ACE anywhere in the folder, no record.</summary>
    public static void AssertUnlocked(AdoptedFolder folder)
    {
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        Assert.True(Junction.PointsTo(folder.Path, folder.IdFolder));
        Assert.Equal("a", File.ReadAllText(Path.Combine(folder.Path, "a.txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(folder.Path, "sub", "b.txt")));
        Assert.Equal("c", File.ReadAllText(Path.Combine(folder.Path, "dir", "c.txt")));
        Assert.False(File.Exists(folder.RecordPath));
        Assert.Empty(FilesWithV2Deny(folder.IdFolder));
    }

    /// <summary>Every object at or below <paramref name="folder"/> that carries a v2 deny.</summary>
    public static List<string> FilesWithV2Deny(string folder)
    {
        var found = new List<string>();
        if (DenyAce.Has(folder, DenyAce.FolderMask) || DenyAce.Has(folder, DenyAce.FileMask))
        {
            found.Add(folder);
        }

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", options))
        {
            if (DenyAce.Has(entry, DenyAce.FolderMask) || DenyAce.Has(entry, DenyAce.FileMask))
            {
                found.Add(entry);
            }
        }

        return found;
    }

    /// <summary>A step hook that throws <see cref="CutOff"/> at <paramref name="name"/> (as if the process died there).</summary>
    public static Action<string> StopAt(string name) => step =>
    {
        if (step == name)
        {
            throw new CutOff(name);
        }
    };
}

internal sealed class CutOff(string step) : Exception("Cut off after " + step);
