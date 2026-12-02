using System.Security.AccessControl;
using System.Security.Principal;

namespace FolderLatch.Core.Tests;

/// <summary>Real NTFS checks on a temp folder: these change and verify actual permissions.</summary>
public sealed class LatchTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void NewFolder_IsUnlocked()
    {
        Assert.Equal(LatchState.Unlocked, Latch.GetState(_temp.Private));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyPath_IsMissing(string? path)
    {
        Assert.Equal(LatchState.Missing, Latch.GetState(path));
    }

    [Fact]
    public void NonExistingFolder_IsMissing_AndCannotBeLocked()
    {
        var path = Path.Combine(_temp.Root, "does-not-exist");
        Assert.Equal(LatchState.Missing, Latch.GetState(path));
        Assert.Throws<DirectoryNotFoundException>(() => Latch.Lock(path));
        Assert.Throws<DirectoryNotFoundException>(() => Latch.Unlock(path));
    }

    [Fact]
    public void Lock_MakesFilesUnreadable_AndUnlock_RestoresAccess()
    {
        var file = _temp.WriteFile("secret.txt", "hello");
        var nested = _temp.WriteFile(Path.Combine("sub", "nested.txt"), "nested");

        Latch.Lock(_temp.Private);

        Assert.Equal(LatchState.Locked, Latch.GetState(_temp.Private));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(file));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(nested));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(_temp.Private));

        Latch.Unlock(_temp.Private);

        Assert.Equal(LatchState.Unlocked, Latch.GetState(_temp.Private));
        Assert.Equal("hello", File.ReadAllText(file));
        Assert.Equal("nested", File.ReadAllText(nested));
        Assert.Contains(file, Directory.GetFiles(_temp.Private));
    }

    [Fact]
    public void Lock_SetsHiddenAndSystem_Unlock_ClearsThem()
    {
        Latch.Lock(_temp.Private);
        var locked = File.GetAttributes(_temp.Private);
        Assert.True(locked.HasFlag(FileAttributes.Hidden));
        Assert.True(locked.HasFlag(FileAttributes.System));

        Latch.Unlock(_temp.Private);
        var unlocked = File.GetAttributes(_temp.Private);
        Assert.False(unlocked.HasFlag(FileAttributes.Hidden));
        Assert.False(unlocked.HasFlag(FileAttributes.System));
        Assert.True(unlocked.HasFlag(FileAttributes.Directory));
    }

    [Fact]
    public void Lock_AddsExactlyOneInheritableDenyAceForEveryone()
    {
        Latch.Lock(_temp.Private);
        Latch.Lock(_temp.Private); // idempotent

        var rules = ExplicitDenyRules(_temp.Private);
        var rule = Assert.Single(rules);
        Assert.Equal(Latch.Everyone, rule.IdentityReference);
        Assert.Equal(Latch.DeniedRights, rule.FileSystemRights & ~FileSystemRights.Synchronize);
        Assert.Equal(InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, rule.InheritanceFlags);
        Assert.Equal(PropagationFlags.None, rule.PropagationFlags);
    }

    [Fact]
    public void FileCreatedBeforeLock_InheritsDenyAce()
    {
        var file = _temp.WriteFile("a.txt", "x");
        Latch.Lock(_temp.Private);

        // READ_CONTROL is not denied, so the owner can still inspect the file's ACL.
        var inherited = new FileInfo(file).GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(includeExplicit: false, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Equals(Latch.Everyone));
        Assert.Single(inherited);
    }

    [Fact]
    public void Unlock_IsIdempotent_AndLeavesOtherRulesAlone()
    {
        Latch.Unlock(_temp.Private);
        Assert.Equal(LatchState.Unlocked, Latch.GetState(_temp.Private));

        var before = AclSddl(_temp.Private);
        Latch.Lock(_temp.Private);
        Latch.Unlock(_temp.Private);
        Assert.Equal(before, AclSddl(_temp.Private));
    }

    [Fact]
    public void Unlock_RemovesDenyAddedLikeRecoveryDocs_Icacls()
    {
        // A lock made by any version is a Deny ACE for S-1-1-0 with (OI)(CI)(RD,X); unlock must remove it.
        var dir = new DirectoryInfo(_temp.Private);
        var security = dir.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new FileSystemAccessRule(
            Latch.Everyone,
            FileSystemRights.ReadData | FileSystemRights.ExecuteFile | FileSystemRights.Synchronize,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Deny));
        dir.SetAccessControl(security);

        Assert.Equal(LatchState.Locked, Latch.GetState(_temp.Private));
        Latch.Unlock(_temp.Private);
        Assert.Equal(LatchState.Unlocked, Latch.GetState(_temp.Private));
        Assert.Empty(ExplicitDenyRules(_temp.Private));
    }

    [Fact]
    public void LockedFolder_IsStillReportedAsExisting()
    {
        Latch.Lock(_temp.Private);
        Assert.True(Directory.Exists(_temp.Private));
        Assert.Equal(LatchState.Locked, Latch.GetState(_temp.Private + Path.DirectorySeparatorChar));
    }

    private static List<FileSystemAccessRule> ExplicitDenyRules(string path) =>
        new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Deny)
            .ToList();

    /// <summary>The ACE list only. DACL control flags (e.g. "AI") may change when Windows rewrites the ACL.</summary>
    private static string AclSddl(string path)
    {
        var sddl = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        var firstAce = sddl.IndexOf('(', StringComparison.Ordinal);
        return firstAce < 0 ? string.Empty : sddl[firstAce..];
    }
}
