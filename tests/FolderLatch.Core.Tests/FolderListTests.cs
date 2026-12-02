namespace FolderLatch.Core.Tests;

public sealed class FolderListTests
{
    [Theory]
    [InlineData(@"D:\Private")]
    [InlineData(@"d:\private")]
    [InlineData(@"D:\Private\")]
    public void CheckCanAdd_RejectsDuplicates(string candidate)
    {
        Assert.NotNull(FolderList.CheckCanAdd(candidate, [@"D:\Private"]));
    }

    [Fact]
    public void CheckCanAdd_RejectsNestedFolders_BothWays()
    {
        Assert.Contains("inside", FolderList.CheckCanAdd(@"D:\Private\Photos", [@"D:\Private"]), StringComparison.Ordinal);
        Assert.Contains("contains", FolderList.CheckCanAdd(@"D:\Private", [@"D:\Private\Photos"]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"D:\Priv")]
    [InlineData(@"D:\Private2")]
    [InlineData(@"E:\Private")]
    [InlineData(@"D:\Other\Private")]
    public void CheckCanAdd_AllowsSiblingsAndLookAlikes(string candidate)
    {
        Assert.Null(FolderList.CheckCanAdd(candidate, [@"D:\Private"]));
    }

    [Fact]
    public void CheckCanAdd_AllowsFirstFolder()
    {
        Assert.Null(FolderList.CheckCanAdd(@"D:\Private", []));
    }

    [Fact]
    public void CheckCanAdd_EnforcesMaximum()
    {
        var nine = Enumerable.Range(1, FolderList.MaxFolders - 1).Select(i => $@"D:\F{i}").ToList();
        Assert.Null(FolderList.CheckCanAdd(@"D:\Last", nine));

        var ten = nine.Append(@"D:\Last").ToList();
        Assert.Contains("at most", FolderList.CheckCanAdd(@"D:\One-more", ten), StringComparison.Ordinal);
    }

    [Fact]
    public void IsSamePath_And_IsInside()
    {
        Assert.True(FolderList.IsSamePath(@"C:\A\B\", @"c:\a\b"));
        Assert.False(FolderList.IsSamePath(@"C:\A\B", null));
        Assert.True(FolderList.IsInside(@"C:\A\B", @"C:\A"));
        Assert.False(FolderList.IsInside(@"C:\A", @"C:\A"));
        Assert.False(FolderList.IsInside(@"C:\AB", @"C:\A"));
    }
}
