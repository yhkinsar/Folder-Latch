namespace FolderLatch.Core.Tests;

/// <summary>
/// End to end: the real <see cref="ShortcutScanner"/> over SYNTHETIC sources in a throw-away tree (never
/// <see cref="ShortcutScanner.CreateDefault"/>) with <see cref="JunctionLatch"/> on a temp folder.
/// </summary>
public sealed class JunctionLatchScannerTests : IDisposable
{
    private readonly V2Folder _v2 = new();
    private readonly string _links;

    public JunctionLatchScannerTests()
    {
        _links = Path.Combine(_v2.Root, "links");
        Directory.CreateDirectory(_links);
    }

    public void Dispose() => _v2.Dispose();

    private ShortcutScanner Scanner() => new([_links]);

    /// <summary>Adopts, then makes links through the old path (the junction): tracker + path, path only, folder, tracker only.</summary>
    private AdoptedFolder AdoptWithLinks()
    {
        var folder = _v2.Adopted();
        TestShellLinks.Create(Path.Combine(_links, "a.lnk"), Path.Combine(folder.Path, "a.txt"));
        TestShellLinks.Create(Path.Combine(_links, "b.lnk"), Path.Combine(folder.Path, "sub", "b.txt"), noTracker: true);
        TestShellLinks.Create(Path.Combine(_links, "dir.lnk"), Path.Combine(folder.Path, "dir"));

        // Tracker-only: the stored path is stale after the rename, only the object ID still finds the file.
        File.WriteAllText(Path.Combine(folder.Path, "old-name.txt"), "renamed");
        TestShellLinks.Create(Path.Combine(_links, "stale.lnk"), Path.Combine(folder.Path, "old-name.txt"));
        File.Move(Path.Combine(folder.Path, "old-name.txt"), Path.Combine(folder.Path, "new-name.txt"));
        return folder;
    }

    [Fact]
    public void Lock_DeniesEveryShortcutTarget_UnlockRemovesThem()
    {
        var folder = AdoptWithLinks();

        var report = JunctionLatch.Lock(folder, Scanner());

        // a.txt, sub\b.txt (path only: found through the old-path map after the junction was removed), dir, new-name.txt.
        Assert.Equal(4, report.Targets);
        Assert.Equal(0, report.SkippedSources);
        _v2.AssertLocked(folder);
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "new-name.txt")));
        Assert.Equal(DenyRecord.Locked, DenyRecord.Read(folder.RecordPath)!.LastState);
        Assert.Equal(4, DenyRecord.Read(folder.RecordPath)!.Targets.Count);

        JunctionLatch.Unlock(folder);

        V2Folder.AssertUnlocked(folder);
        Assert.Equal("renamed", File.ReadAllText(Path.Combine(folder.Path, "new-name.txt")));
    }

    [Fact]
    public void LockAll_PassesOldPaths_FindsPathOnlyLink()
    {
        var folder = AdoptWithLinks();

        var result = Assert.Single(JunctionLatch.LockAll([folder], Scanner()));

        Assert.True(result.Succeeded, result.Error);
        _v2.AssertLocked(folder);
        Assert.Contains(DenyRecord.Read(folder.RecordPath)!.Targets,
            t => t.Path.EndsWith(Path.Combine("sub", "b.txt"), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnreadableSource_WritesScanIncomplete_NextLockRescans()
    {
        var folder = AdoptWithLinks();
        var held = Path.Combine(_links, "held.automaticDestinations-ms");
        TestShellLinks.WriteAutomatic(held, [File.ReadAllBytes(Path.Combine(_links, "a.lnk"))]);

        LockResult result;
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = Assert.Single(JunctionLatch.LockAll([folder], Scanner()));
        }

        // Hidden, every target found in the readable sources denied, but not finished: the next lock rescans.
        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
        Assert.DoesNotContain(folder.Path, result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(LatchState.NeedsRepair, result.State);
        Assert.False(Path.Exists(folder.Path));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "a.txt")));
        var record = DenyRecord.Read(folder.RecordPath)!;
        Assert.Equal(DenyRecord.Locking, record.LastState);
        Assert.Equal(1, record.ScanIncomplete);

        var again = JunctionLatch.Lock(folder, Scanner());

        Assert.Equal(0, again.SkippedSources);
        _v2.AssertLocked(folder);
        record = DenyRecord.Read(folder.RecordPath)!;
        Assert.Equal(DenyRecord.Locked, record.LastState);
        Assert.Null(record.ScanIncomplete);

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
    }
}
