using System.Diagnostics;
using Xunit.Abstractions;

namespace FolderLatch.Core.Tests;

/// <summary>
/// Real NTFS checks of <see cref="ShortcutScanner"/> with SYNTHETIC shortcuts and jump lists in throw-away trees.
/// Never uses <see cref="ShortcutScanner.CreateDefault"/> to scan (that reads the user's real Recent, jump lists,
/// Desktop and Start Menu).
/// </summary>
public sealed class ShortcutScannerTests(ITestOutputHelper output) : IDisposable
{
    private readonly ScannerTree _tree = new();

    public void Dispose() => _tree.Dispose();

    private ShortcutScanner ScannerOverLinks() => new([_tree.Links]);

    private static (UInt128 Id, string Volume) Identity(string path)
    {
        using var handle = ScannerNative.OpenForAttributes(path)!;
        var volume = ScannerNative.VolumeGuidPath(ScannerNative.VolumeMountPoint(path)!)!;
        return (ScannerNative.GetFileId(handle)!.Value.FileId, volume);
    }

    private static void AssertTarget(IReadOnlyList<ShortcutTarget> targets, string realPath, bool isDirectory)
    {
        var (id, volume) = Identity(realPath);
        var target = Assert.Single(targets, t => t.FileId == id);
        Assert.Equal(realPath, target.Path, ignoreCase: true);
        Assert.Equal(volume, target.VolumeGuidPath, ignoreCase: true);
        Assert.Equal(isDirectory, target.IsDirectory);
        Assert.StartsWith(@"\\?\Volume{", target.VolumeGuidPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FileLinkThroughJunction_FindsRealFile()
    {
        var file = _tree.WriteFile(@"photos\a.jpg");
        TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible(@"photos\a.jpg"));

        var targets = ScannerOverLinks().FindTargets([_tree.Real]);

        AssertTarget(targets, file, isDirectory: false);
        Assert.Single(targets);
    }

    [Fact]
    public void FolderLink_IsDirectory()
    {
        _tree.WriteFile(@"videos\v.mp4");
        TestShellLinks.Create(_tree.LinkPath("videos.lnk"), _tree.InVisible("videos"));

        var targets = ScannerOverLinks().FindTargets([_tree.Real]);

        AssertTarget(targets, Path.Combine(_tree.Real, "videos"), isDirectory: true);
    }

    [Fact]
    public void StalePathAfterRename_FoundByTrackerOnly()
    {
        _tree.WriteFile("old-name.txt");
        var bytes = TestShellLinks.Create(_tree.LinkPath("stale.lnk"), _tree.InVisible("old-name.txt"));
        Assert.NotNull(ShellLinkFile.Parse(bytes)!.DroidObject);
        var renamed = Path.Combine(_tree.Real, "new-name.txt");
        File.Move(Path.Combine(_tree.Real, "old-name.txt"), renamed);

        var targets = ScannerOverLinks().FindTargets([_tree.Real]);

        AssertTarget(targets, renamed, isDirectory: false);
    }

    [Fact]
    public void LinkWithoutTracker_FoundByPathThroughJunction()
    {
        var file = _tree.WriteFile("plain.txt");
        var bytes = TestShellLinks.Create(_tree.LinkPath("plain.lnk"), _tree.InVisible("plain.txt"), noTracker: true);
        Assert.Null(ShellLinkFile.Parse(bytes)!.DroidObject);

        var targets = ScannerOverLinks().FindTargets([_tree.Real]);

        AssertTarget(targets, file, isDirectory: false);
    }

    [Fact]
    public void LinkWithIdListOnly_FoundByIdListPath()
    {
        var file = _tree.WriteFile(@"x\idlist.txt");
        var bytes = TestShellLinks.Create(_tree.LinkPath("idlist.lnk"), _tree.InVisible(@"x\idlist.txt"), noTracker: true,
            noLinkInfo: true);
        var link = ShellLinkFile.Parse(bytes)!;
        Assert.Null(link.LinkInfoPath);
        Assert.Equal(_tree.InVisible(@"x\idlist.txt"), Assert.Single(link.Paths()), ignoreCase: true);

        var targets = ScannerOverLinks().FindTargets([_tree.Real]);

        AssertTarget(targets, file, isDirectory: false);
    }

    [Fact]
    public void LinkWithoutTracker_AfterJunctionRemoved_NeedsOldPathMap()
    {
        var file = _tree.WriteFile(@"docs\plain.txt");
        TestShellLinks.Create(_tree.LinkPath("plain.lnk"), _tree.InVisible(@"docs\plain.txt"), noTracker: true);
        Directory.Delete(_tree.Visible); // lock step L3: the junction is gone

        var scanner = ScannerOverLinks();
        Assert.Empty(scanner.FindTargets([_tree.Real]));

        var result = scanner.Scan([_tree.Real], new Dictionary<string, string> { [_tree.Real] = _tree.Visible + "\\" });
        AssertTarget(result.Targets, file, isDirectory: false);
    }

    [Fact]
    public void LinkToRealStorePath_Found()
    {
        var file = _tree.WriteFile("real.txt");
        TestShellLinks.Create(_tree.LinkPath("real.lnk"), file, noTracker: true);

        var targets = ScannerOverLinks().FindTargets([_tree.Real]);

        AssertTarget(targets, file, isDirectory: false);
    }

    [Fact]
    public void RootDeniedReadData_StillFindsTargets()
    {
        var file = _tree.WriteFile(@"sub\deep.txt");
        TestShellLinks.Create(_tree.LinkPath("deep.lnk"), _tree.InVisible(@"sub\deep.txt"));
        var stale = _tree.WriteFile("stale.txt");
        TestShellLinks.Create(_tree.LinkPath("stale.lnk"), _tree.InVisible("stale.txt"));
        var moved = Path.Combine(_tree.Real, "sub", "moved.txt");
        File.Move(stale, moved);
        Directory.Delete(_tree.Visible);
        _tree.SetRealDeny(true); // as after lock steps L2 + L3

        var targets = ScannerOverLinks().FindTargets([_tree.Real]);

        AssertTarget(targets, file, isDirectory: false);
        AssertTarget(targets, moved, isDirectory: false);
    }

    [Fact]
    public void LinksInsideCustomAndAutomaticJumpLists_Found()
    {
        var a = _tree.WriteFile("a.txt");
        var b = _tree.WriteFile("b.txt");
        var c = _tree.WriteFile(@"folder\c.txt");
        var scratch = Path.Combine(_tree.Root, "scratch");
        Directory.CreateDirectory(scratch);
        var linkA = TestShellLinks.Create(Path.Combine(scratch, "a.lnk"), _tree.InVisible("a.txt"));
        var linkB = TestShellLinks.Create(Path.Combine(scratch, "b.lnk"), b, noTracker: true);
        var linkC = TestShellLinks.Create(Path.Combine(scratch, "c.lnk"), _tree.InVisible(@"folder\c.txt"));
        var linkOutside = TestShellLinks.Create(Path.Combine(scratch, "o.lnk"), CreateOutsideFile("o.txt"));
        TestShellLinks.WriteCustom(_tree.LinkPath("1234.customDestinations-ms"), [linkA, linkOutside, linkB]);
        TestShellLinks.WriteAutomatic(_tree.LinkPath("5678.automaticDestinations-ms"), [linkC, linkOutside]);

        var result = ScannerOverLinks().Scan([_tree.Real]);

        Assert.Equal(3, result.Targets.Count);
        AssertTarget(result.Targets, a, isDirectory: false);
        AssertTarget(result.Targets, b, isDirectory: false);
        AssertTarget(result.Targets, c, isDirectory: false);
        Assert.Equal(2, result.SourceFiles);
        Assert.Equal(5, result.Links);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public void JumpListsOpenForWritingElsewhere_AreStillRead()
    {
        var a = _tree.WriteFile("a.txt");
        var link = TestShellLinks.Create(Path.Combine(_tree.Outside, "a.lnk"), _tree.InVisible("a.txt"));
        var automatic = _tree.LinkPath("busy.automaticDestinations-ms");
        var custom = _tree.LinkPath("busy.customDestinations-ms");
        TestShellLinks.WriteAutomatic(automatic, [link]);
        TestShellLinks.WriteCustom(custom, [link]);

        ShortcutScanResult result;
        using (new FileStream(automatic, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        using (new FileStream(custom, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            result = ScannerOverLinks().Scan([_tree.Real]);
        }

        Assert.True(result.IsComplete);
        Assert.Equal(2, result.Links);
        AssertTarget(result.Targets, a, isDirectory: false);
    }

    [Fact]
    public void LockedSourceFiles_AreSkippedAndReported_OthersStillScanned()
    {
        var a = _tree.WriteFile("a.txt");
        var b = _tree.WriteFile("b.txt");
        var linkA = TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible("a.txt"));
        TestShellLinks.Create(_tree.LinkPath("b.lnk"), _tree.InVisible("b.txt"));
        var automatic = _tree.LinkPath("locked.automaticDestinations-ms");
        var custom = _tree.LinkPath("locked.customDestinations-ms");
        TestShellLinks.WriteAutomatic(automatic, [linkA]);
        TestShellLinks.WriteCustom(custom, [linkA]);

        ShortcutScanResult result;
        using (new FileStream(automatic, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(custom, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(_tree.LinkPath("b.lnk"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = ScannerOverLinks().Scan([_tree.Real]);
        }

        Assert.False(result.IsComplete);
        Assert.Equal(
            new[] { automatic, custom, _tree.LinkPath("b.lnk") }.Order(StringComparer.OrdinalIgnoreCase),
            result.SkippedSources.Order(StringComparer.OrdinalIgnoreCase));
        AssertTarget(result.Targets, a, isDirectory: false);
        Assert.DoesNotContain(result.Targets, t => t.FileId == Identity(b).Id);
    }

    [Fact]
    public void TargetsOutsideTheRoots_AreIgnored()
    {
        var outsideFile = CreateOutsideFile("x.txt");
        TestShellLinks.Create(_tree.LinkPath("outside.lnk"), outsideFile);
        TestShellLinks.Create(_tree.LinkPath("outside-dir.lnk"), _tree.Outside);
        TestShellLinks.Create(_tree.LinkPath("root.lnk"), _tree.Visible); // the root itself: covered by its own deny
        TestShellLinks.Create(_tree.LinkPath("realroot.lnk"), _tree.Real);
        File.WriteAllBytes(_tree.LinkPath("garbage.lnk"), [1, 2, 3, 4, 5]);

        var result = ScannerOverLinks().Scan([_tree.Real]);

        Assert.Empty(result.Targets);
        Assert.Equal(5, result.SourceFiles);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public void NoUsableRoots_ReadsNothing()
    {
        TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible(_tree.WriteFile("a.txt")));

        var result = ScannerOverLinks().Scan([Path.Combine(_tree.Root, "missing"), @"\\server\share\x", "relative\\path"]);

        Assert.Empty(result.Targets);
        Assert.Equal(0, result.SourceFiles);
    }

    [Fact]
    public void TwoRootsOnOneVolume_DuplicateLinks_EachTargetOnce()
    {
        var file = _tree.WriteFile("a.txt");
        TestShellLinks.Create(_tree.LinkPath("a1.lnk"), _tree.InVisible("a.txt"));
        TestShellLinks.Create(_tree.LinkPath("a2.lnk"), file);
        var second = Path.Combine(Path.GetDirectoryName(_tree.Real)!, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(second);
        var other = Path.Combine(second, "other.txt");
        File.WriteAllText(other, "y");
        TestShellLinks.Create(_tree.LinkPath("other.lnk"), other);

        var targets = ScannerOverLinks().FindTargets([_tree.Real, second, _tree.Real]);

        Assert.Equal(2, targets.Count);
        AssertTarget(targets, file, isDirectory: false);
        AssertTarget(targets, other, isDirectory: false);
    }

    [Fact]
    public void RecursiveSources_ReadSubfolders_TopLevelSourcesDoNot()
    {
        var file = _tree.WriteFile("a.txt");
        var nested = Path.Combine(_tree.Links, "Programs", "Sub");
        Directory.CreateDirectory(nested);
        TestShellLinks.Create(Path.Combine(nested, "a.lnk"), _tree.InVisible("a.txt"));

        Assert.Empty(new ShortcutScanner([_tree.Links]).FindTargets([_tree.Real]));
        AssertTarget(new ShortcutScanner([], [_tree.Links]).FindTargets([_tree.Real]), file, isDirectory: false);
        AssertTarget(new ShortcutScanner([Path.Combine(nested, "a.lnk")]).FindTargets([_tree.Real]), file, isDirectory: false);
    }

    [Fact]
    public void Scan_ChangesNoSourceFile()
    {
        _tree.WriteFile("a.txt");
        _tree.WriteFile("b.txt");
        var linkA = TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible("a.txt"));
        var linkB = TestShellLinks.Create(_tree.LinkPath("b.lnk"), _tree.InVisible("b.txt"), noTracker: true);
        TestShellLinks.WriteCustom(_tree.LinkPath("c.customDestinations-ms"), [linkA, linkB]);
        TestShellLinks.WriteAutomatic(_tree.LinkPath("d.automaticDestinations-ms"), [linkA, linkB]);
        File.Move(Path.Combine(_tree.Real, "a.txt"), Path.Combine(_tree.Real, "a2.txt")); // a stale path too
        var before = Snapshot();

        var result = ScannerOverLinks().Scan([_tree.Real]);

        Assert.Equal(2, result.Targets.Count);
        var after = Snapshot();
        Assert.Equal(before.Keys.Order(), after.Keys.Order());
        foreach (var (path, (bytes, written)) in before)
        {
            Assert.Equal(bytes, after[path].Bytes);
            Assert.Equal(written, after[path].Written);
        }
    }

    [Fact]
    public void CancelledToken_Throws()
    {
        TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible(_tree.WriteFile("a.txt")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => ScannerOverLinks().FindTargets([_tree.Real], cts.Token));
    }

    [Fact]
    public void ManyLinks_ScanTime()
    {
        const int distinct = 25, copies = 20;
        for (var i = 0; i < distinct; i++)
        {
            var name = $"f{i:D2}.txt";
            _tree.WriteFile(name);
            var link = _tree.LinkPath($"l{i:D2}.lnk");
            TestShellLinks.Create(link, _tree.InVisible(name));
            for (var c = 1; c < copies; c++)
            {
                File.Copy(link, _tree.LinkPath($"l{i:D2}-{c:D2}.lnk"));
            }
        }

        var scanner = ScannerOverLinks();
        scanner.Scan([_tree.Real]); // warm-up (JIT, file cache)
        var watch = Stopwatch.StartNew();
        var result = scanner.Scan([_tree.Real]);
        watch.Stop();

        Assert.Equal(distinct, result.Targets.Count);
        Assert.Equal(distinct * copies, result.Links);
        output.WriteLine($"{result.Links} links, {result.Targets.Count} targets: {watch.Elapsed.TotalMilliseconds:F1} ms " +
            $"({watch.Elapsed.TotalMilliseconds / result.Links:F3} ms per link)");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [SecondVolumeFact]
    public void TwoRootsOnTwoVolumes_ObjectIdsLookedUpOnEach()
    {
        using var second = new ScannerTree(SecondVolumeFactAttribute.ScratchFolder);
        var here = _tree.WriteFile("here.txt");
        var there = second.WriteFile("there.txt");
        TestShellLinks.Create(_tree.LinkPath("here.lnk"), _tree.InVisible("here.txt"));
        TestShellLinks.Create(_tree.LinkPath("there.lnk"), second.InVisible("there.txt"));
        var thereMoved = Path.Combine(second.Real, "sub", "there-moved.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(thereMoved)!);
        File.Move(there, thereMoved); // only the tracker finds it now, and only on the second volume

        var targets = ScannerOverLinks().FindTargets([_tree.Real, second.Real]);

        Assert.Equal(2, targets.Count);
        AssertTarget(targets, here, isDirectory: false);
        AssertTarget(targets, thereMoved, isDirectory: false);
        Assert.NotEqual(targets[0].VolumeGuidPath, targets[1].VolumeGuidPath, StringComparer.OrdinalIgnoreCase);
    }

    [SecondVolumeFact]
    public void PathsOnVolumesWithoutRoots_AreNotOpened()
    {
        using var second = new ScannerTree(SecondVolumeFactAttribute.ScratchFolder);
        second.WriteFile("there.txt");
        TestShellLinks.Create(_tree.LinkPath("there.lnk"), second.InVisible("there.txt"), noTracker: true);

        // Root only on the %TEMP% volume: the E: path is never a candidate.
        Assert.Empty(ScannerOverLinks().FindTargets([_tree.Real]));
    }

    private string CreateOutsideFile(string name)
    {
        var path = Path.Combine(_tree.Outside, name);
        File.WriteAllText(path, "outside");
        return path;
    }

    private Dictionary<string, (byte[] Bytes, DateTime Written)> Snapshot() =>
        Directory.EnumerateFiles(_tree.Links).ToDictionary(f => f, f => (File.ReadAllBytes(f), File.GetLastWriteTimeUtc(f)));
}
