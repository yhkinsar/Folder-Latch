namespace FolderLatch.Core.Tests;

/// <summary>The byte-level link parser: well-formed synthetic links, and malformed input never throws.</summary>
public sealed class ShellLinkFileTests : IDisposable
{
    private readonly ScannerTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void Parse_ReadsPathsAndTracker()
    {
        var file = _tree.WriteFile("a.txt");
        var bytes = TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible("a.txt"));

        var link = ShellLinkFile.Parse(bytes)!;

        Assert.Equal(_tree.InVisible("a.txt"), link.LinkInfoPath, ignoreCase: true);
        Assert.Equal(_tree.InVisible("a.txt"), link.IdListPath, ignoreCase: true);
        Assert.False(link.IsNetwork);
        Assert.Equal(bytes.Length, link.Length);
        Assert.NotNull(link.DroidObject);
        Assert.NotEqual(Guid.Empty, link.DroidObject!.Value);
        Assert.Contains(link.DroidObject.Value, link.ObjectIds());
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Parse_NoTracker_HasNoObjectIds()
    {
        _tree.WriteFile("a.txt");
        var bytes = TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible("a.txt"), noTracker: true);

        var link = ShellLinkFile.Parse(bytes)!;

        Assert.Empty(link.ObjectIds());
        Assert.Single(link.Paths());
    }

    [Fact]
    public void Parse_MalformedInput_ReturnsNull()
    {
        _tree.WriteFile("a.txt");
        var bytes = TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible("a.txt"));

        Assert.Null(ShellLinkFile.Parse([]));
        Assert.Null(ShellLinkFile.Parse([0x4C, 0, 0, 0]));
        Assert.Null(ShellLinkFile.Parse(new byte[200]));
        Assert.Null(ShellLinkFile.Parse(bytes, -1));
        for (var cut = 0; cut < bytes.Length; cut += 7)
        {
            _ = ShellLinkFile.Parse(bytes[..cut]); // must not throw
        }

        var corrupt = (byte[])bytes.Clone();
        for (var i = 0x4C; i < corrupt.Length; i += 3)
        {
            corrupt[i] = 0xFF;
        }

        _ = ShellLinkFile.Parse(corrupt);
    }

    [Fact]
    public void ScanBlob_FindsLinksBetweenJunk()
    {
        _tree.WriteFile("a.txt");
        _tree.WriteFile("b.txt");
        var a = TestShellLinks.Create(_tree.LinkPath("a.lnk"), _tree.InVisible("a.txt"));
        var b = TestShellLinks.Create(_tree.LinkPath("b.lnk"), _tree.InVisible("b.txt"));
        byte[] junk = [1, 2, 3, 0x4C, 0, 0, 0, 9];
        var blob = junk.Concat(a).Concat(junk).Concat(a[..10]).Concat(b).Concat(junk).ToArray();

        var links = ShellLinkFile.ScanBlob(blob);

        Assert.Equal(
            new[] { _tree.InVisible("a.txt"), _tree.InVisible("b.txt") },
            links.Select(l => l.LinkInfoPath!));
    }
}
