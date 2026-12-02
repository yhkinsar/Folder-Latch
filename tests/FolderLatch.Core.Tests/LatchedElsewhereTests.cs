namespace FolderLatch.Core.Tests;

/// <summary>
/// The "refuse an already-latched folder when settings are missing" rule must cover v1 ACL locks and v2 junction locks.
/// </summary>
public sealed class LatchedElsewhereTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    private string Sibling
    {
        get
        {
            var path = Path.Combine(_v2.Root, "Sibling");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    [Fact]
    public void PlainFolder_IsAccepted()
    {
        Assert.Null(LatchedElsewhere.Check(_v2.Folder.Path, []));
        Assert.Null(LatchedElsewhere.Check(Sibling, []));
    }

    [Fact]
    public void V1LockedFolder_IsRefused()
    {
        Latch.Lock(_v2.Folder.Path);
        Assert.NotNull(LatchedElsewhere.Check(_v2.Folder.Path, []));
    }

    [Fact]
    public void UnlockedV2Folder_TheJunction_IsRefused()
    {
        var folder = _v2.Adopted();
        Assert.NotNull(LatchedElsewhere.Check(folder.Path, []));
        Assert.NotNull(LatchedElsewhere.Check(folder.Path, [folder.Path])); // a junction into a store is never taken over
    }

    [Fact]
    public void LockedV2Folder_FolderRecreatedAtTheOldPath_IsRefused()
    {
        var folder = _v2.Locked();
        Directory.CreateDirectory(folder.Path); // the old path is free while locked

        Assert.NotNull(LatchedElsewhere.Check(folder.Path, []));
        Assert.NotNull(LatchedElsewhere.Check(Sibling, [])); // a store of lost settings in the parent
        Assert.Null(LatchedElsewhere.Check(Sibling, [folder.Path])); // ... but our own store is fine
        Directory.Delete(folder.Path);
    }

    [Fact]
    public void Junction_NotIntoAStore_IsLeftToTheAdoptChecks()
    {
        var target = Sibling;
        var link = Path.Combine(_v2.Root, "Link");
        Junction.Create(link, target);
        try
        {
            Assert.Null(LatchedElsewhere.Check(link, []));
            Assert.NotNull(JunctionLatch.CheckAdoptable(link));
        }
        finally
        {
            Junction.Remove(link);
        }
    }
}
