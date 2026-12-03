using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;

namespace FolderLatch.Core.Tests;

public sealed class FileIdsTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void GetAttributesOrNull_AndIsMissing_MatchFileGetAttributes()
    {
        var file = _temp.WriteFile("f.txt", "f");
        var link = Path.Combine(_temp.Root, "link");
        Junction.Create(link, _temp.Private);

        Assert.Equal(File.GetAttributes(file), FileIds.GetAttributesOrNull(file));
        Assert.Equal(File.GetAttributes(link), FileIds.GetAttributesOrNull(link)); // the link itself
        Assert.Null(FileIds.GetAttributesOrNull(Path.Combine(_temp.Root, "nope")));
        Assert.Null(FileIds.GetAttributesOrNull(Path.Combine(_temp.Root, "nope", "deeper")));
        Assert.True(FileIds.IsMissing(Path.Combine(_temp.Root, "nope", "deeper")));
        Assert.False(FileIds.IsMissing(file));
        Directory.Delete(link);
    }

    [Fact]
    public void OpenForAttributes_OpensALongPath()
    {
        // Independent review L13: the shortcut scanner opened link targets without the long-path prefix, so a target deeper
        // than MAX_PATH (or reached through the longer store path) was not found and got no deny.
        var deep = _temp.Private;
        while (deep.Length < 300)
        {
            deep = Path.Combine(deep, new string('d', 40));
        }

        Directory.CreateDirectory(deep);
        var file = Path.Combine(deep, "long.txt");
        File.WriteAllText(file, "x");

        using var handle = FileIds.TryOpenForAttributes(file);
        Assert.NotNull(handle);
        Assert.Null(FileIds.TryOpenForAttributes("bad|path:*?"));
    }

    [Fact]
    public void FileId_SurvivesRename_AndDiffersBetweenFiles()
    {
        var a = _temp.WriteFile("a.txt", "a");
        var b = _temp.WriteFile("b.txt", "b");
        var idA = IdOf(a);

        var moved = Path.Combine(_temp.Private, "moved.txt");
        File.Move(a, moved);

        Assert.Equal(idA, IdOf(moved));
        Assert.NotEqual(idA, IdOf(b));
        Assert.NotEqual(UInt128.Zero, idA);
    }

    [Fact]
    public void OpenById_FindsTheFileAfterARename()
    {
        var file = _temp.WriteFile(Path.Combine("sub", "a.txt"), "a");
        var id = IdOf(file);
        var moved = Path.Combine(_temp.Private, "a2.txt");
        File.Move(file, moved);

        using var hint = FileIds.OpenForMetadata(_temp.Private);
        using var handle = FileIds.OpenById(hint, id);

        Assert.Equal(moved, FileIds.GetFinalPath(handle), ignoreCase: true);
        Assert.False(FileIds.IsDirectory(handle));
    }

    [Fact]
    public void OpenById_DeletedFile_IsNotFound()
    {
        var file = _temp.WriteFile("a.txt", "a");
        var id = IdOf(file);
        File.Delete(file);

        using var hint = FileIds.OpenForMetadata(_temp.Private);
        var ex = Assert.Throws<Win32Exception>(() => FileIds.OpenById(hint, id).Dispose());
        Assert.True(FileIds.IsNotFound(ex), ex.Message);
    }

    [Fact]
    public void VolumeGuidPath_IsTheSameForTwoTempPaths()
    {
        var volume = FileIds.GetVolumeGuidPath(_temp.Private);

        Assert.StartsWith(@"\\?\Volume{", volume, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(@"}\", volume, StringComparison.Ordinal);
        Assert.Equal(volume, FileIds.GetVolumeGuidPath(Path.GetTempPath()));
    }

    [Fact]
    public void Deny_ByHandle_BlocksOneFile_AndIsRemovable()
    {
        var file = _temp.WriteFile("a.txt", "a");

        using (var handle = FileIds.OpenForMetadata(file, writeDac: true))
        {
            Assert.True(DenyAce.Set(handle, DenyAce.FileMask, add: true));
            Assert.False(DenyAce.Set(handle, DenyAce.FileMask, add: true)); // already there: nothing written
        }

        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(file));

        using (var handle = FileIds.OpenForMetadata(file, writeDac: true))
        {
            Assert.True(DenyAce.Set(handle, DenyAce.FileMask, add: false));
        }

        Assert.Equal("a", File.ReadAllText(file));
    }

    [Fact]
    public void FolderDeny_IsNotInherited_AndNotSeenAsAnOldLock()
    {
        var file = _temp.WriteFile(Path.Combine("sub", "a.txt"), "a");

        Assert.True(DenyAce.Set(_temp.Private, DenyAce.FolderMask, add: true));

        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(_temp.Private));
        Assert.Equal("a", File.ReadAllText(file)); // nothing propagated to children
        Assert.DoesNotContain(new FileInfo(file).GetAccessControl().GetAccessRules(false, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>(), r => r.AccessControlType == AccessControlType.Deny);
        Assert.True(DenyAce.Has(_temp.Private, DenyAce.FolderMask));
        Assert.False(DenyAce.HasOldStyle(FileIds.GetSecurity(_temp.Private)));
        Assert.Equal(LatchState.Unlocked, Latch.GetState(_temp.Private));

        Assert.True(DenyAce.Set(_temp.Private, DenyAce.FolderMask, add: false));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_temp.Private, "sub")));
    }

    [Fact]
    public void OldStyleLock_IsRecognised()
    {
        Latch.Lock(_temp.Private);

        var descriptor = FileIds.GetSecurity(_temp.Private);
        Assert.True(DenyAce.HasOldStyle(descriptor));
        Assert.False(DenyAce.Has(descriptor, DenyAce.FolderMask));
    }

    internal static UInt128 IdOf(string path)
    {
        using var handle = FileIds.OpenForMetadata(path);
        return FileIds.GetFileId(handle);
    }
}
