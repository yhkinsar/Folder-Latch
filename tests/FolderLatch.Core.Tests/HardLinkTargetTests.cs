using System.Runtime.InteropServices;

namespace FolderLatch.Core.Tests;

/// <summary>
/// Independent review L7: a shortcut target file with a second name (hard link) outside the folder. Its deny would block
/// that outside name too, and unlock could skip it (final path outside the id folder) and leave it. Since 2.0.2 such
/// files are never recorded or denied; unlock still removes a deny an older version wrote.
/// </summary>
public sealed partial class HardLinkTargetTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    private string SecondName => Path.Combine(_v2.Root, "second-name.txt");

    [Fact]
    public void Lock_SkipsAFileWithASecondName_AndDeniesTheOthers()
    {
        var folder = _v2.Adopted();
        Assert.True(CreateHardLinkW(SecondName, Path.Combine(folder.IdFolder, "a.txt"), IntPtr.Zero));

        var report = JunctionLatch.Lock(folder, _v2.Scanner);

        Assert.Equal(1, report.SkippedHardLinks);
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        Assert.Equal("a", File.ReadAllText(SecondName)); // the outside name is not blocked
        Assert.DoesNotContain(DenyRecord.Read(folder.RecordPath)!.Targets, t => t.Path.EndsWith("a.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "sub", "b.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(Path.Combine(folder.IdFolder, "dir")));

        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.IdFolder));
    }

    [Fact]
    public void Unlock_RemovesTheDenyAnOlderVersionWroteToAHardLinkedTarget()
    {
        var folder = _v2.Locked(); // a.txt recorded and denied, as 2.0.1 also did for a hard-linked file
        Assert.True(CreateHardLinkW(SecondName, Path.Combine(folder.IdFolder, "a.txt"), IntPtr.Zero));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(SecondName));

        var relock = JunctionLatch.Lock(folder, _v2.Scanner); // Locked: nothing to do
        Assert.True(relock.NothingToDo);
        var report = JunctionLatch.Unlock(folder);

        Assert.Equal(0, report.SkippedOutside);
        Assert.Equal("a", File.ReadAllText(SecondName));
        V2Folder.AssertUnlocked(folder);
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.IdFolder));
    }

    [Fact]
    public void LockAgainWithAnOldRecord_DoesNotDenyTheHardLinkedTarget()
    {
        var folder = _v2.Locked();
        JunctionLatch.Unlock(folder);
        JunctionLatch.Lock(folder, _v2.Scanner);
        Assert.True(CreateHardLinkW(SecondName, Path.Combine(folder.IdFolder, "a.txt"), IntPtr.Zero));
        // A repair (record "locking") re-applies every recorded deny: the old a.txt entry is skipped, its deny stays
        // until unlock (never added again).
        DenyRecord.AppendState(folder.RecordPath, FileIds.GetVolumeGuidPath(folder.IdFolder), DenyRecord.Locking);

        var report = JunctionLatch.Lock(folder, _v2.Scanner);

        Assert.True(report.SkippedHardLinks >= 1);
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        JunctionLatch.Unlock(folder);
        Assert.Equal("a", File.ReadAllText(SecondName));
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.IdFolder));
    }

    [Fact]
    public void Unlock_RemovesTheOldDeny_WhenTheFileOpensByIdUnderItsOutsideName()
    {
        // 2.0.0/2.0.1 recorded and denied a file whose FIRST name is outside the folder: opened by file ID, its final path
        // is the outside name, so only the check of every name (HasNameInside) lets unlock remove that deny.
        var folder = _v2.Locked();
        var inside = Path.Combine(folder.IdFolder, "linked.txt");
        var outside = Path.Combine(_v2.Root, "outside-name.txt");
        File.WriteAllText(inside, "x");
        Assert.True(CreateHardLinkW(outside, inside, IntPtr.Zero));
        File.Delete(inside); // the inside name made again AFTER the outside one: an ID now opens under the outside name
        Assert.True(CreateHardLinkW(inside, outside, IntPtr.Zero));
        var target = FakeScanner.TargetFor(outside);
        DenyRecord.AppendTargets(folder.RecordPath, target.VolumeGuidPath, [new RecordedTarget(target.FileId, false, inside)]);
        DenyAce.Set(outside, DenyAce.FileMask, add: true);
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(outside));
        using (var hint = FileIds.OpenForMetadata(folder.IdFolder))
        using (var handle = FileIds.OpenById(hint, target.FileId))
        {
            // The branch under test: the ID opens under the outside name.
            Assert.False(JunctionLatch.IsInside(FileIds.GetFinalPath(handle), FileIds.GetFinalPath(hint)));
        }

        var report = JunctionLatch.Unlock(folder);

        Assert.Equal(0, report.SkippedOutside);
        Assert.Equal("x", File.ReadAllText(outside));
        V2Folder.AssertUnlocked(folder);
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.IdFolder));
    }

    [Fact]
    public void GetHardLinkNames_FailsLoudly_WhenTheNamesCantBeRead()
    {
        // Independent review (2.0.2) B9: a silent "no name" kept an old deny forever; now unlock counts it as an error.
        Assert.Throws<System.ComponentModel.Win32Exception>(() => FileIds.GetHardLinkNames(Path.Combine(_v2.Root, "nothing-here.txt")));
    }

    [Fact]
    public void GetHardLinkNames_ListsEveryName()
    {
        var a = Path.Combine(_v2.Folder.Path, "a.txt");
        Assert.True(CreateHardLinkW(SecondName, a, IntPtr.Zero));

        var names = FileIds.GetHardLinkNames(a);

        Assert.Equal(2, names.Count);
        Assert.Contains(names, n => string.Equals(n, a, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(names, n => string.Equals(n, SecondName, StringComparison.OrdinalIgnoreCase));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
#pragma warning disable SYSLIB1054 // test aid; the test project does not allow unsafe code for LibraryImport
    private static extern bool CreateHardLinkW(string newLink, string existing, IntPtr security);
#pragma warning restore SYSLIB1054
}
