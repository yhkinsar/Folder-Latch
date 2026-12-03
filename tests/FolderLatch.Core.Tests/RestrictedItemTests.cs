namespace FolderLatch.Core.Tests;

/// <summary>
/// Items the user can read or change but whose permissions the user can't change (no WRITE_DAC), e.g. created by an
/// administrator on a data drive whose root gives Authenticated Users "Modify" (independent review after 2.0: H1, L3).
/// </summary>
public sealed class RestrictedItemTests : IDisposable
{
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    [Fact]
    public void Unlock_ATargetWhosePermissionsCantBeChanged_DoesNotBlockTheUnlock()
    {
        RestrictedAcl.Apply(Path.Combine(_v2.Folder.Path, "a.txt"), RestrictedAcl.Read);
        var folder = _v2.Adopted();

        var locked = JunctionLatch.Lock(folder, _v2.Scanner);
        Assert.Equal(1, locked.Errors); // a.txt can't get its deny: reported, the folder is hidden anyway
        Assert.False(Path.Exists(folder.Path));

        var unlocked = JunctionLatch.Unlock(folder); // H1: threw "could not be unblocked" although a.txt had no deny

        Assert.Equal(0, unlocked.Errors);
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        Assert.Equal("a", File.ReadAllText(Path.Combine(folder.Path, "a.txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(folder.Path, "sub", "b.txt")));
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.IdFolder));
    }

    [Fact]
    public void Unlock_ATargetThatStillCarriesItsDenyButCantBeChanged_StillFails()
    {
        var folder = _v2.Locked();
        // a.txt has its deny now; then its permissions become unchangeable (e.g. its owner changed). The deny can't be
        // lifted, so the folder must stay hidden: the unlock refuses as before.
        RestrictedAcl.Apply(Path.Combine(folder.IdFolder, "a.txt"), RestrictedAcl.Read, v2Deny: DenyAce.FileMask);

        Assert.Throws<IOException>(() => JunctionLatch.Unlock(folder));
        Assert.False(Path.Exists(folder.Path));
        File.Delete(Path.Combine(folder.IdFolder, "a.txt")); // its DACL can't be changed any more: delete it for the clean-up
    }

    [Fact]
    public void CheckAdoptable_RefusesAFolderWhosePermissionsCantBeChanged()
    {
        RestrictedAcl.Apply(_v2.Folder.Path, RestrictedAcl.Modify);

        var reason = JunctionLatch.CheckAdoptable(_v2.Folder.Path);

        Assert.NotNull(reason);
        Assert.Contains("permissions", reason, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => JunctionLatch.Adopt(_v2.Folder));
        Assert.True(Directory.Exists(_v2.Folder.Path)); // nothing moved
        Assert.False(Directory.Exists(_v2.Folder.IdFolder));
    }
}
