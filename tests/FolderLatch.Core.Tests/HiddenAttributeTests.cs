namespace FolderLatch.Core.Tests;

/// <summary>
/// Independent review L18: the junction left at the old path did not carry the folder's own Hidden attribute, so a hidden
/// folder showed up once adopted. The id folder is the original folder and keeps its attributes; every junction FolderLatch
/// makes copies Hidden from it, and release moves the folder back with it.
/// </summary>
public sealed class HiddenAttributeTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    private static bool IsHidden(string path) => File.GetAttributes(path).HasFlag(FileAttributes.Hidden);

    private void HideTheFolder() =>
        File.SetAttributes(_v2.Folder.Path, File.GetAttributes(_v2.Folder.Path) | FileAttributes.Hidden);

    [Fact]
    public void AHiddenFolder_KeepsHidden_ThroughAdoptLockUnlockAndRelease()
    {
        HideTheFolder();

        var folder = _v2.Adopted();
        Assert.True(Junction.PointsTo(folder.Path, folder.IdFolder));
        Assert.True(IsHidden(folder.Path)); // the junction
        Assert.True(IsHidden(folder.IdFolder));

        JunctionLatch.Lock(folder, _v2.Scanner);
        _v2.AssertLocked(folder);
        JunctionLatch.Unlock(folder);
        V2Folder.AssertUnlocked(folder);
        Assert.True(IsHidden(folder.Path));

        JunctionLatch.Release(folder);
        Assert.False(File.GetAttributes(folder.Path).HasFlag(FileAttributes.ReparsePoint));
        Assert.True(IsHidden(folder.Path));
        Assert.Equal("a", File.ReadAllText(Path.Combine(folder.Path, "a.txt")));
    }

    [Fact]
    public void AVisibleFolder_GetsAVisibleJunction()
    {
        var folder = _v2.Adopted();
        Assert.False(IsHidden(folder.Path));
        JunctionLatch.Lock(folder, _v2.Scanner);
        JunctionLatch.Unlock(folder);
        Assert.False(IsHidden(folder.Path));
        JunctionLatch.Release(folder);
        Assert.False(IsHidden(folder.Path));
    }

    [Fact]
    public void AJunctionMadeBy201_GetsHiddenAtTheNextUnlock_AndReleaseRestoresIt()
    {
        HideTheFolder();
        var folder = _v2.Adopted();
        // 2.0.0/2.0.1 made a plain junction: clear Hidden on the link only.
        File.SetAttributes(folder.Path, File.GetAttributes(folder.Path) & ~FileAttributes.Hidden);
        Assert.True(IsHidden(folder.IdFolder)); // the link's attribute is its own, not the id folder's

        JunctionLatch.Lock(folder, _v2.Scanner);
        JunctionLatch.Unlock(folder);
        Assert.True(IsHidden(folder.Path));

        File.SetAttributes(folder.Path, File.GetAttributes(folder.Path) & ~FileAttributes.Hidden);
        JunctionLatch.Release(folder);
        Assert.True(IsHidden(folder.Path));
    }
}
