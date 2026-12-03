namespace FolderLatch.Core.Tests;

public sealed class JunctionTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Link => Path.Combine(_temp.Root, "link");

    [Fact]
    public void Create_PointsToTarget_AndShowsItsFiles()
    {
        _temp.WriteFile("a.txt", "hello");

        Junction.Create(Link, _temp.Private);

        Assert.True(Junction.PointsTo(Link, _temp.Private));
        Assert.Equal(_temp.Private, Junction.GetTarget(Link), ignoreCase: true);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(Link, "a.txt")));
    }

    [Fact]
    public void Remove_RemovesOnlyTheLink()
    {
        var file = _temp.WriteFile(Path.Combine("sub", "a.txt"), "hello");
        Junction.Create(Link, _temp.Private);

        Junction.Remove(Link);

        Assert.False(Path.Exists(Link));
        Assert.Equal("hello", File.ReadAllText(file));
    }

    [Fact]
    public void Create_RefusesAnExistingPath_AndLeavesItAlone()
    {
        var existing = Path.Combine(_temp.Root, "existing");
        Directory.CreateDirectory(existing);
        File.WriteAllText(Path.Combine(existing, "keep.txt"), "x");

        Assert.Throws<IOException>(() => Junction.Create(existing, _temp.Private));

        Assert.Null(Junction.GetTarget(existing));
        Assert.True(File.Exists(Path.Combine(existing, "keep.txt")));
    }

    [Fact]
    public void GetTarget_IsNullForRealFolderFileAndNothing()
    {
        var file = _temp.WriteFile("a.txt", "x");

        Assert.Null(Junction.GetTarget(_temp.Private));
        Assert.Null(Junction.GetTarget(file));
        Assert.Null(Junction.GetTarget(Path.Combine(_temp.Root, "nothing")));
    }

    [Fact]
    public void Remove_RefusesARealFolder()
    {
        _temp.WriteFile("a.txt", "x");

        Assert.Throws<IOException>(() => Junction.Remove(_temp.Private));

        Assert.True(File.Exists(Path.Combine(_temp.Private, "a.txt")));
    }

    [Fact]
    public void DanglingJunction_StillReportsItsTarget()
    {
        var target = Path.Combine(_temp.Root, "gone");
        Directory.CreateDirectory(target);
        Junction.Create(Link, target);
        Directory.Delete(target);

        Assert.True(Junction.PointsTo(Link, target));
        Junction.Remove(Link);
        Assert.False(Path.Exists(Link));
    }
}
