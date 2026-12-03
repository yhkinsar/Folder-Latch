using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace FolderLatch.Core.Tests;

/// <summary>
/// The elevated helper of "Recover folders" (<see cref="OwnershipRepair"/>), run NON-elevated on test stores the current
/// user already owns: every check runs, the owner change is a no-op, and nothing else may change. Input that is not a
/// FolderLatch settings file, a real user SID or a store object is refused.
/// </summary>
public sealed class OwnershipRepairTests : IDisposable
{
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;
    private readonly V2Folder _v2 = new();

    public void Dispose() => _v2.Dispose();

    private string AppDir => Path.Combine(_v2.Root, "app");

    private string SaveSettings(params string[] paths)
    {
        var store = new SettingsStoreV3(Path.Combine(AppDir, SettingsStoreV3.FileName));
        var settings = new LatchSettings { Folders = paths.Select(p => new FolderEntry(p) { Status = FolderStatus.Adopted, Id = "AQIDBA==" }).ToList() };
        settings.SetCode(UnlockCode.Create("1234", 1_000));
        store.Save(settings);
        return store.SettingsPath;
    }

    /// <summary>What the elevated helper would list with backup semantics (the test can't: the store is denied to it).</summary>
    private static Func<string, IEnumerable<string>> Listing(params AdoptedFolder[] folders) => store =>
        folders.Where(f => string.Equals(f.Store, store, StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => new[] { f.Id + ".origin", f.Id + ".denies", f.Id });

    private static string Sddl(string path)
    {
        const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group;
        return File.GetAttributes(path).HasFlag(FileAttributes.Directory)
            ? new DirectoryInfo(path).GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections)
            : new FileInfo(path).GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections);
    }

    private Dictionary<string, string> Snapshot(AdoptedFolder folder)
    {
        var paths = new[] { folder.Store, folder.IdFolder, folder.OriginPath, folder.RecordPath }.Concat(_v2.RealTargets);
        return paths.ToDictionary(p => p, p => Sddl(p) + "|" + File.GetLastWriteTimeUtc(p).Ticks);
    }

    [Fact]
    public void Run_OnStoresTheUserOwns_ChecksEverything_AndChangesNothing()
    {
        var folder = _v2.Locked();
        var settings = SaveSettings(folder.Path);
        var before = Snapshot(folder);
        var record = File.ReadAllBytes(folder.RecordPath);

        var report = OwnershipRepair.Run(settings, Me, [AppDir], Listing(folder));

        // store + id folder + 3 recorded targets, all already the user's: nothing written.
        Assert.Equal(new OwnershipReport(Changed: 0, Unchanged: 5, Skipped: 0, Errors: 0), report);
        Assert.Equal(before, Snapshot(folder));
        Assert.Equal(record, File.ReadAllBytes(folder.RecordPath));
        _v2.AssertLocked(folder);
    }

    [Fact]
    public void Run_WithoutBackupRights_CantListTheStore_AndChangesNothing()
    {
        var folder = _v2.Locked();
        var settings = SaveSettings(folder.Path);
        var before = Snapshot(folder);

        var report = OwnershipRepair.Run(settings, Me, [AppDir]); // the real listing: denied to a non-elevated user

        Assert.Equal(new OwnershipReport(Changed: 0, Unchanged: 1, Skipped: 0, Errors: 1), report);
        Assert.Equal(before, Snapshot(folder));
    }

    [Fact]
    public void TheTestProcess_NeverHoldsBackupRights_SoDeniesHoldForEveryTest()
    {
        // Regression (CI on an elevated runner): Run turns the backup and restore privileges on for the whole process, and
        // every test running at the same time or later then listed straight through the denies it checks.
        // NonElevatedToken removes both from the test process's token, so this holds even when the runner is elevated.
        Assert.False(Ownership.EnableBackupAndRestore());
        var folder = _v2.Locked();
        OwnershipRepair.Run(SaveSettings(folder.Path), Me, [AppDir], Listing(folder));
        _v2.AssertLocked(folder);
        using var file = File.Create(Path.Combine(_v2.Root, "new.txt"));
        Assert.Equal(Me, Ownership.GetOwner(file.SafeFileHandle)); // the user's own SID, also when the runner is an administrator
    }

    [Fact]
    public void Run_SkipsAnIdFolderWhoseOriginDoesNotMatchExactly()
    {
        var folder = _v2.Locked();
        File.WriteAllText(folder.OriginPath, folder.Path + "2\r\n", new UTF8Encoding(false));
        var settings = SaveSettings(folder.Path);

        var report = OwnershipRepair.Run(settings, Me, [AppDir], Listing(folder));

        Assert.Equal(new OwnershipReport(Changed: 0, Unchanged: 1, Skipped: 1, Errors: 0), report); // the store only
    }

    [Fact]
    public void Run_SkipsTargetsOutsideTheIdFolder_AndFilesWithASecondHardLink()
    {
        var folder = _v2.Locked();
        var outside = Path.Combine(_v2.Root, "outside.txt");
        File.WriteAllText(outside, "outside");
        RecordedTarget Outside()
        {
            using var h = FileIds.OpenForMetadata(outside);
            return new RecordedTarget(FileIds.GetFileId(h), false, outside);
        }

        DenyRecord.AppendTargets(folder.RecordPath, FileIds.GetVolumeGuidPath(folder.IdFolder), [Outside()]);
        Assert.True(CreateHardLinkW(Path.Combine(_v2.Root, "second-name.txt"), Path.Combine(folder.IdFolder, "a.txt"), IntPtr.Zero));
        var settings = SaveSettings(folder.Path);

        var report = OwnershipRepair.Run(settings, Me, [AppDir], Listing(folder));

        // store, id folder, sub\b.txt and dir: unchanged; a.txt (two names) and the file outside: skipped.
        Assert.Equal(new OwnershipReport(Changed: 0, Unchanged: 4, Skipped: 2, Errors: 0), report);
    }

    [Fact]
    public void Run_SkipsAStoreOrIdFolderThatIsALink()
    {
        var folder = _v2.Locked();
        var elsewhere = Path.Combine(_v2.Root, "Elsewhere");
        Directory.CreateDirectory(elsewhere);
        Junction.Create(Path.Combine(elsewhere, JunctionLatch.StoreName), folder.Store); // a store that is a junction
        var linked = Path.Combine(elsewhere, "Private");
        var settings = SaveSettings(linked);
        try
        {
            var report = OwnershipRepair.Run(settings, Me, [AppDir], _ => [folder.Id + ".origin"]);

            Assert.Equal(new OwnershipReport(Changed: 0, Unchanged: 0, Skipped: 1, Errors: 0), report);
        }
        finally
        {
            Junction.Remove(Path.Combine(elsewhere, JunctionLatch.StoreName));
        }
    }

    [Fact]
    public void SetOwner_SameOwner_IsANoOp_AndAForcedSameOwnerSetChangesNothing()
    {
        var file = Path.Combine(_v2.Root, "owned.txt");
        File.WriteAllText(file, "x");
        var before = Sddl(file);

        using (var handle = Ownership.OpenNoFollow(file, writeOwner: true))
        {
            Assert.Equal(Me, Ownership.GetOwner(handle));
            Assert.False(Ownership.SetOwner(handle, Me));
            Ownership.WriteOwnerOf(handle, Me); // the write the elevated helper does, here with the same owner
            Assert.Equal(1u, Ownership.LinkCount(handle));
        }

        Assert.Equal(before, Sddl(file));
        Assert.Equal("x", File.ReadAllText(file));
    }

    [Fact]
    public void ValidateUser_OnlyARealUserAccount()
    {
        Assert.Equal(Me, OwnershipRepair.ValidateUser(Me.Value));
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.ValidateUser("S-1-1-0")); // Everyone
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.ValidateUser("S-1-5-32-544")); // Administrators
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.ValidateUser("S-1-5-18")); // SYSTEM
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.ValidateUser(Me.AccountDomainSid!.Value + "-513")); // a group
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.ValidateUser(Me.AccountDomainSid!.Value + "-987654")); // nobody
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.ValidateUser("not a sid"));
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.Run(SaveSettings(), new SecurityIdentifier("S-1-5-32-544"), [AppDir]));
    }

    [Fact]
    public void ValidateSettingsPath_OnlyTheSettingsFileInAnAllowedFolder()
    {
        var good = Path.Combine(AppDir, SettingsStoreV3.FileName);
        Assert.Equal(good, OwnershipRepair.ValidateSettingsPath(good, [AppDir]));
        Assert.Equal(good.ToUpperInvariant(), OwnershipRepair.ValidateSettingsPath(good.ToUpperInvariant(), [AppDir + "\\"]));

        string[] refused =
        [
            Path.Combine(AppDir, "settings.json"),
            Path.Combine(AppDir, "folderlatch.settings.json"),
            Path.Combine(_v2.Root, SettingsStoreV3.FileName),
            Path.Combine(AppDir, "sub", SettingsStoreV3.FileName),
            Path.Combine(AppDir, "..", SettingsStoreV3.FileName),
            SettingsStoreV3.FileName,
            @"\\server\share\" + SettingsStoreV3.FileName,
            "",
        ];
        foreach (var path in refused)
        {
            Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.ValidateSettingsPath(path, [AppDir]));
        }
    }

    [Fact]
    public void Run_RefusesAFileThatIsNotV3Settings_OrHasTooManyFolders()
    {
        Directory.CreateDirectory(AppDir);
        var path = Path.Combine(AppDir, SettingsStoreV3.FileName);
        File.WriteAllText(path, "{ \"SchemaVersion\": 2, \"Folders\": [] }");
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.Run(path, Me, [AppDir]));
        File.WriteAllText(path, "not json");
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.Run(path, Me, [AppDir]));

        SaveSettings(Enumerable.Range(0, 11).Select(i => Path.Combine(_v2.Root, "F" + i)).ToArray());
        Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.Run(path, Me, [AppDir]));
    }

    [Fact]
    public void Arguments_RoundTrip_AndAnythingElseIsRefused()
    {
        var settings = Path.Combine(AppDir, SettingsStoreV3.FileName);
        Assert.Equal($"--recover-ownership --sid {Me.Value} --settings \"{settings}\"", OwnershipRepair.Arguments(Me, settings));
        Assert.Equal((Me.Value, settings),
            OwnershipRepair.ParseArguments(["--recover-ownership", "--sid", Me.Value, "--settings", settings]));

        string[][] refused =
        [
            ["--recover-ownership"],
            ["--recover-ownership", "--sid", Me.Value],
            ["--recover-ownership", "--settings", settings, "--sid", Me.Value],
            ["--recover-ownership", "--sid", Me.Value, "--settings", settings, "--path", @"C:\Windows"],
            ["--recover-ownership", "--sid", "", "--settings", settings],
        ];
        foreach (var args in refused)
        {
            Assert.Throws<RecoveryRefusedException>(() => OwnershipRepair.ParseArguments(args));
        }

        Assert.Throws<ArgumentException>(() => OwnershipRepair.Arguments(Me, "C:\\a\"b"));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
#pragma warning disable SYSLIB1054 // test aid; the test project does not allow unsafe code for LibraryImport
    private static extern bool CreateHardLinkW(string newLink, string existing, IntPtr security);
#pragma warning restore SYSLIB1054
}
