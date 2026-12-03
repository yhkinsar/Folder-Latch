using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace FolderLatch.Core.Tests;

/// <summary>
/// "Recover folders" without elevation (same Windows account, ids lost): an unreadable id is simulated by protecting it
/// with another DPAPI entropy, by damaging the blob, or by deleting it. Matching must be exact; a wrong match is impossible.
/// </summary>
public sealed class FolderRecoveryTests : IDisposable
{
    private readonly V2Folder _v2 = new();
    private readonly string _secondPath;

    public FolderRecoveryTests()
    {
        _secondPath = Path.Combine(_v2.Root, "Second");
        Directory.CreateDirectory(Path.Combine(_secondPath, "inner"));
        File.WriteAllText(Path.Combine(_secondPath, "inner", "s.txt"), "s");
    }

    public void Dispose() => _v2.Dispose();

    private SettingsStoreV3 Store => new(Path.Combine(_v2.Root, "app", SettingsStoreV3.FileName));

    private static FolderEntry Entry(AdoptedFolder folder)
    {
        var entry = new FolderEntry(folder.Path) { Status = FolderStatus.Adopted };
        entry.SetStoreId(folder.Id);
        return entry;
    }

    /// <summary>The id protected with another entropy: valid DPAPI data this app can't read (like another account's).</summary>
    private static string OtherEntropy(string id) =>
        Convert.ToBase64String(Dpapi.Protect(Encoding.UTF8.GetBytes(id), Encoding.UTF8.GetBytes("not FolderLatch")));

    private static string Damaged(string protectedId)
    {
        var bytes = Convert.FromBase64String(protectedId);
        bytes[bytes.Length / 2] ^= 0xFF;
        return Convert.ToBase64String(bytes);
    }

    private (AdoptedFolder Locked, AdoptedFolder Unlocked, LatchSettings Settings) TwoFoldersOneStore()
    {
        var locked = _v2.Locked();
        var unlocked = AdoptedFolder.CreateNew(_secondPath);
        JunctionLatch.Adopt(unlocked);
        var settings = new LatchSettings { SchemaVersion = LatchSettings.V3SchemaVersion, Folders = [Entry(locked), Entry(unlocked)] };
        settings.SetCode(UnlockCode.Create("1234", 1_000));
        return (locked, unlocked, settings);
    }

    private static string Sddl(string path) =>
        new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner);

    [Fact]
    public void LostIds_NeedRecovery_AndRecoverBringsBackEveryState()
    {
        var (locked, unlocked, settings) = TwoFoldersOneStore();
        settings.Folders[0].Id = OtherEntropy(locked.Id);
        settings.Folders[1].Id = Damaged(settings.Folders[1].Id!);
        var codeHash = settings.CodeHash;

        Assert.All(settings.Folders, e => Assert.Equal(LatchState.NeedsRecovery, FolderMigration.GetState(e)));
        Assert.All(settings.Folders, e => Assert.True(FolderRecovery.NeedsRecovery(e)));
        Assert.True(EntryLatch.NeedsAttention(EntryLatch.ToDisplay(LatchState.NeedsRecovery, locked.Path)));
        var storeBefore = Sddl(locked.Store);

        var plan = FolderRecovery.Analyze(settings);

        Assert.False(plan.NeedsElevation); // same account: the user owns everything
        Assert.Empty(plan.Unmatched);
        Assert.Equal(2, plan.Matches.Count);
        Assert.Contains(plan.Matches, m => m.Path == locked.Path && m.Id == locked.Id);
        Assert.Contains(plan.Matches, m => m.Path == unlocked.Path && m.Id == unlocked.Id);
        Assert.Equal(storeBefore, Sddl(locked.Store)); // the store's deny was put back exactly
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(locked.Store));

        var store = Store;
        var result = FolderRecovery.Apply(settings, plan, store);

        Assert.Equal(new RecoveryResult(2, 0), result);
        Assert.Equal(locked.Id, settings.Folders[0].GetStoreId());
        Assert.Equal(unlocked.Id, settings.Folders[1].GetStoreId());
        Assert.Equal(LatchState.Locked, FolderMigration.GetState(settings.Folders[0]));
        Assert.Equal(LatchState.Unlocked, FolderMigration.GetState(settings.Folders[1]));
        Assert.All(settings.Folders, e => Assert.Equal(FolderStatus.Adopted, e.Status));
        Assert.Equal(codeHash, settings.CodeHash);
        _v2.AssertLocked(locked);

        var loaded = store.Load()!;
        Assert.Equal(locked.Id, loaded.Folders[0].GetStoreId());
        Assert.Equal(unlocked.Id, loaded.Folders[1].GetStoreId());
        Assert.DoesNotContain(locked.Id, File.ReadAllText(store.SettingsPath), StringComparison.OrdinalIgnoreCase);

        // The recovered folders work as before: unlock the locked one, lock the unlocked one.
        JunctionLatch.Unlock(locked);
        V2Folder.AssertUnlocked(locked);
        JunctionLatch.Lock(unlocked, _v2.Scanner);
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(unlocked));
    }

    [Fact]
    public void MissingId_IsRecovered_AndNothingNeeded_WritesNothing()
    {
        var (locked, _, settings) = TwoFoldersOneStore();
        settings.Folders[0].Id = null;
        settings.Folders.RemoveAt(1);

        var store = Store;
        var result = FolderRecovery.Apply(settings, FolderRecovery.Analyze(settings), store);
        Assert.Equal(new RecoveryResult(1, 0), result);
        Assert.Equal(locked.Id, settings.Folders[0].GetStoreId());

        File.Delete(store.SettingsPath);
        var again = FolderRecovery.Analyze(settings);
        Assert.Equal(0, again.Total);
        Assert.Equal(new RecoveryResult(0, 0), FolderRecovery.Apply(settings, again, store));
        Assert.False(File.Exists(store.SettingsPath)); // nothing changed: nothing written
    }

    [Theory]
    [InlineData("x")]            // one character more
    [InlineData("\\Sub")]        // a folder inside
    [InlineData("-other")]
    public void OriginThatDiffers_IsNeverUsed(string suffix)
    {
        var locked = _v2.Locked();
        File.WriteAllText(locked.OriginPath, locked.Path + suffix + "\r\n", new UTF8Encoding(false));
        var entry = Entry(locked);
        entry.Id = OtherEntropy(locked.Id);
        var settings = new LatchSettings { Folders = [entry] };

        var plan = FolderRecovery.Analyze(settings);

        Assert.Empty(plan.Matches);
        Assert.Equal([locked.Path], plan.Unmatched);
        var store = Store;
        Assert.Equal(new RecoveryResult(0, 1), FolderRecovery.Apply(settings, plan, store));
        Assert.False(File.Exists(store.SettingsPath));
        Assert.Equal(LatchState.NeedsRecovery, FolderMigration.GetState(entry));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OriginInOtherCaseOrWithTrailingSeparator_Matches(bool upper, bool trailing)
    {
        var locked = _v2.Locked();
        var text = (upper ? locked.Path.ToUpperInvariant() : locked.Path) + (trailing ? "\\" : string.Empty);
        File.WriteAllText(locked.OriginPath, text + "\r\n", new UTF8Encoding(false));
        var entry = Entry(locked);
        entry.Id = null;

        var plan = FolderRecovery.Analyze(new LatchSettings { Folders = [entry] });

        Assert.Equal([new RecoveryMatch(locked.Path, locked.Id)], plan.Matches);
    }

    [Fact]
    public void TwoOriginsForOnePath_AreAmbiguous_NeitherIsUsed()
    {
        var locked = _v2.Locked();
        var twin = new AdoptedFolder(locked.Path, "ffffffffffffffffffffffffffffffff");
        Directory.CreateDirectory(twin.IdFolder);
        File.WriteAllText(twin.OriginPath, locked.Path + "\r\n", new UTF8Encoding(false));
        var entry = Entry(locked);
        entry.Id = null;

        var plan = FolderRecovery.Analyze(new LatchSettings { Folders = [entry] });

        Assert.Empty(plan.Matches);
        Assert.Equal([locked.Path], plan.Unmatched);
    }

    [Fact]
    public void JunctionToAnotherFolder_IsNotMatched()
    {
        var (_, unlocked, settings) = TwoFoldersOneStore();
        var elsewhere = Path.Combine(_v2.Root, "Elsewhere");
        Directory.CreateDirectory(elsewhere);
        Junction.Remove(unlocked.Path);
        Junction.Create(unlocked.Path, elsewhere);
        settings.Folders.RemoveAt(0);
        settings.Folders[0].Id = null;

        var plan = FolderRecovery.Analyze(settings);

        Assert.Empty(plan.Matches);
        Assert.Equal([unlocked.Path], plan.Unmatched);
    }

    [Fact]
    public void IdFolderGone_OrNoStore_IsNotMatched()
    {
        var locked = _v2.Locked();
        var entry = Entry(locked);
        entry.Id = null;
        var nowhere = new FolderEntry(Path.Combine(_v2.Root, "NoStoreHere", "Folder")) { Status = FolderStatus.Adopted };
        // The only origin that names the path belongs to an id folder that does not exist.
        var origin = File.ReadAllBytes(locked.OriginPath);
        File.Delete(locked.OriginPath);
        var ghost = new AdoptedFolder(locked.Path, "dddddddddddddddddddddddddddddddd");
        File.WriteAllBytes(ghost.OriginPath, origin);
        try
        {
            var plan = FolderRecovery.Analyze(new LatchSettings { Folders = [entry, nowhere] });

            Assert.Empty(plan.Matches);
            Assert.Equal(2, plan.Unmatched.Count);
        }
        finally
        {
            File.Delete(ghost.OriginPath);
            File.WriteAllBytes(locked.OriginPath, origin);
        }
    }

    [Fact]
    public void ItemsOwnedByAGroupTheTokenCanUse_AreMatched_ElseTheyNeedTheHelper()
    {
        // Regression (CI on an elevated runner): an administrator whose token has BUILTIN\Administrators enabled creates
        // files owned by that group, not by the user's SID. Windows gives the owner's rights to every enabled SID of the
        // token, so such a store is the user's to recover without the elevated helper. Here the test user's own SID
        // stands in for that group, next to a "user" SID that owns nothing.
        var locked = _v2.Locked();
        var entry = Entry(locked);
        entry.Id = null;
        var settings = new LatchSettings { Folders = [entry] };
        var owner = Ownership.GetOwner(locked.Store);
        var someoneElse = new SecurityIdentifier("S-1-5-21-1-2-3-1001");

        var plan = FolderRecovery.Analyze(settings, new HashSet<SecurityIdentifier> { someoneElse, owner });
        Assert.Equal([new RecoveryMatch(locked.Path, locked.Id)], plan.Matches);
        Assert.Empty(plan.NeedOwnership);

        plan = FolderRecovery.Analyze(settings, new HashSet<SecurityIdentifier> { someoneElse });
        Assert.Empty(plan.Matches);
        Assert.Equal([locked.Path], plan.NeedOwnership);
        _v2.AssertLocked(locked);
    }

    [Fact]
    public void CurrentOwners_AreTheUserAndTheEnabledGroups_NotADenyOnlyAdministrators()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owners = Ownership.CurrentOwners;

        Assert.Contains(identity.User!, owners);
        // Elevated (or the built-in Administrator, UAC off): Administrators is enabled and its files are the user's. A
        // filtered token (UAC on, not elevated) has it deny-only: a store owned by Administrators needs the helper.
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        Assert.Equal(new WindowsPrincipal(identity).IsInRole(administrators), owners.Contains(administrators));
    }

    [Fact]
    public void NeedsRecovery_OnlyForAdoptedEntriesWithoutReadableId()
    {
        Assert.False(FolderRecovery.NeedsRecovery(new FolderEntry(_secondPath))); // v1 entry (NotAdopted)
        Assert.False(FolderRecovery.NeedsRecovery(new FolderEntry(_secondPath) { Status = FolderStatus.Pending })); // still at its path: starts over
        Assert.True(FolderRecovery.NeedsRecovery(new FolderEntry(_secondPath + "-gone") { Status = FolderStatus.Pending }));
        Assert.True(FolderRecovery.NeedsRecovery(new FolderEntry(_secondPath) { Status = FolderStatus.Adopted }));
        Assert.True(FolderRecovery.NeedsRecovery(new FolderEntry(_secondPath) { Status = FolderStatus.Migrating, Id = "AQIDBA==" }));
        Assert.False(FolderRecovery.NeedsRecovery(new FolderEntry("relative") { Status = FolderStatus.Adopted }));

        var good = new FolderEntry(_secondPath) { Status = FolderStatus.Adopted };
        good.SetStoreId("0123456789abcdef0123456789abcdef");
        Assert.False(FolderRecovery.NeedsRecovery(good));
        Assert.NotEqual(LatchState.NeedsRecovery, FolderMigration.GetState(good));
        Assert.Equal(LatchState.NeedsRecovery, FolderMigration.GetState(new FolderEntry(_secondPath) { Status = FolderStatus.Adopted }));
        // A drive letter that is not there (from the drive list only; no drive is touched).
        var present = Environment.GetLogicalDrives();
        var missingDrive = Enumerable.Range('K', 16).Select(c => $"{(char)c}:\\")
            .First(d => !present.Contains(d, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(LatchState.Missing,
            FolderMigration.GetState(new FolderEntry(missingDrive + @"Nowhere\Private") { Status = FolderStatus.Adopted }));
    }

    [Fact]
    public void LockEntries_LeavesAHiddenFolderNeedingRecoveryAlone()
    {
        var locked = _v2.Locked();
        var entry = Entry(locked);
        entry.Id = null;

        var result = Assert.Single(EntryLatch.LockEntries([entry], _v2.Scanner));

        Assert.Equal(LatchState.NeedsRecovery, result.State);
        Assert.Null(result.Error);
        _v2.AssertLocked(locked);
    }
}
