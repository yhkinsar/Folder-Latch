namespace FolderLatch.Core.Tests;

public sealed class PathGuardTests
{
    private static readonly string AppDir = @"D:\Tools\FolderLatch";
    private static readonly string SettingsDir = @"E:\Settings\FolderLatch";

    private readonly PathGuard _guard = PathGuard.CreateDefault(AppDir, SettingsDir);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative\\folder")]
    [InlineData("\\rooted-without-drive")]
    [InlineData("C:relative")]
    [InlineData(@"\\server\share\folder")]
    [InlineData(@"\\?\C:\Private")]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData("D:")]
    public void Rejects_InvalidOrRootPaths(string? path)
    {
        Assert.NotNull(_guard.Check(path));
    }

    [Fact]
    public void Rejects_SystemFolders()
    {
        Assert.False(_guard.IsAllowed(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.False(_guard.IsAllowed(Environment.GetFolderPath(Environment.SpecialFolder.System)));
        Assert.False(_guard.IsAllowed(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.False(_guard.IsAllowed(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)));
    }

    [Fact]
    public void Rejects_UserFolders_AndTheirParents()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.False(_guard.IsAllowed(profile));
        Assert.False(_guard.IsAllowed(Path.GetDirectoryName(profile))); // C:\Users
        Assert.False(_guard.IsAllowed(Environment.GetFolderPath(Environment.SpecialFolder.Desktop)));
        Assert.False(_guard.IsAllowed(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        Assert.False(_guard.IsAllowed(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        Assert.False(_guard.IsAllowed(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)));
    }

    [Theory]
    [InlineData(@"D:\Tools\FolderLatch")]
    [InlineData(@"D:\Tools\FolderLatch\")]
    [InlineData(@"d:\tools\folderlatch")]
    [InlineData(@"D:\Tools")]
    [InlineData(@"E:\Settings")]
    [InlineData(@"E:\Settings\FolderLatch")]
    public void Rejects_AppAndSettingsFolders_AndTheirParents(string path)
    {
        Assert.NotNull(_guard.Check(path));
    }

    [Theory]
    [InlineData(@"D:\Private")]
    [InlineData(@"D:\Tools\Other")]
    [InlineData(@"D:\Tools\FolderLatchOther")]
    [InlineData(@"E:\Data\Private\")]
    public void Allows_OrdinaryFolders(string path)
    {
        Assert.Null(_guard.Check(path));
    }

    [Fact]
    public void Allows_SubfolderOfDocuments()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Assert.True(_guard.IsAllowed(Path.Combine(docs, "Private")));
    }

    [Fact]
    public void Allows_TempTestFolder()
    {
        // The lock tests use %TEMP%; it is under LocalAppData, so only subfolders are allowed.
        var guard = new PathGuard([@"C:\Windows"]);
        Assert.True(guard.IsAllowed(Path.Combine(Path.GetTempPath(), "x")));
    }
}
