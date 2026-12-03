namespace FolderLatch.Core.Tests;

/// <summary>
/// v1 → v2 conversion on real NTFS temp trees: adopting unlocked folders, migrating a folder locked with the old
/// <see cref="Latch.Lock"/> while it stays hidden (M1), removing the old deny with forced propagation (M2), and resuming
/// after a cut at every step.
/// </summary>
public sealed class FolderMigrationTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _links;
    private readonly SettingsStoreV3 _store;

    public FolderMigrationTests()
    {
        _temp.WriteFile("a.txt", "a");
        _temp.WriteFile(Path.Combine("sub", "b.txt"), "b");
        _temp.WriteFile(Path.Combine("sub", "deep", "d.txt"), "d");
        _temp.WriteFile(Path.Combine("dir", "c.txt"), "c");
        _links = Path.Combine(_temp.Root, "links");
        Directory.CreateDirectory(_links);
        _store = new SettingsStoreV3(Path.Combine(_temp.Root, "app", SettingsStoreV3.FileName));
    }

    public void Dispose()
    {
        // A cut-off M1/M2 leaves the old inherited deny inside the id folder: remove it before the tree is deleted.
        var store = Path.Combine(_temp.Root, JunctionLatch.StoreName);
        if (Directory.Exists(store))
        {
            try
            {
                DenyAce.Set(store, DenyAce.FolderMask, add: false);
                foreach (var dir in Directory.EnumerateDirectories(store))
                {
                    TreeSecurity.ResetRemovingOldLock(dir, null, CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // TempFolder's cleanup reports nothing either.
            }
        }

        _temp.Dispose();
    }

    private string Private => _temp.Private;

    /// <summary>A v1.0 settings file listing the folder, migrated to v3 (entry NotAdopted).</summary>
    private (LatchSettings Settings, FolderEntry Entry) V1Settings()
    {
        var legacy = new SettingsStore(_store.LegacySettingsPath);
        var v1 = new LatchSettings { Folders = [new FolderEntry(Private)] };
        v1.SetCode(UnlockCode.Create("1234", 1_000));
        legacy.Save(v1);
        var settings = _store.Load()!;
        Assert.False(File.Exists(_store.LegacySettingsPath));
        return (settings, settings.Folders[0]);
    }

    /// <summary>The entry as saved on disk (a fresh process after a crash).</summary>
    private (LatchSettings Settings, FolderEntry Entry) Reload()
    {
        var settings = _store.Load()!;
        return (settings, settings.Folders.Single());
    }

    private ShortcutScanner Scanner() => new([_links]);

    private static void AssertV1Hidden(string path)
    {
        Assert.True(Directory.Exists(path));
        Assert.Equal(LatchState.Locked, Latch.GetState(path));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(path));
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Hidden));
    }

    /// <summary>Unlocks through v2 and checks every file reads through the old path and no deny is left anywhere.</summary>
    private void AssertUnlocksCleanly(AdoptedFolder folder)
    {
        JunctionLatch.Unlock(folder);
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        Assert.Equal("a", File.ReadAllText(Path.Combine(Private, "a.txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(Private, "sub", "b.txt")));
        Assert.Equal("d", File.ReadAllText(Path.Combine(Private, "sub", "deep", "d.txt")));
        Assert.Equal("c", File.ReadAllText(Path.Combine(Private, "dir", "c.txt")));
        Assert.False(JunctionLatch.IsOldStyleLocked(folder.IdFolder));
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.IdFolder));
        Assert.False(File.GetAttributes(folder.IdFolder).HasFlag(FileAttributes.Hidden));
        foreach (var dir in Directory.EnumerateDirectories(folder.IdFolder, "*", SearchOption.AllDirectories).Prepend(folder.IdFolder))
        {
            Assert.False(DenyAce.HasOldStyle(FileIds.GetSecurity(dir)), dir);
            Assert.DoesNotContain(new System.Security.AccessControl.RawSecurityDescriptor(FileIds.GetSecurity(dir), 0).DiscretionaryAcl!
                    .OfType<System.Security.AccessControl.CommonAce>(),
                ace => ace.AceQualifier == System.Security.AccessControl.AceQualifier.AccessDenied
                       && ace.SecurityIdentifier.Equals(Latch.Everyone));
        }
    }

    // ------------------------------------------------------------------ unlocked folders

    [Fact]
    public void UnlockedV1Folder_IsAdopted()
    {
        var (settings, entry) = V1Settings();

        Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(settings, entry, _store));

        var (_, saved) = Reload();
        Assert.Equal(FolderStatus.Adopted, saved.Status);
        var folder = saved.ToAdoptedFolder()!;
        Assert.Equal(LatchState.Unlocked, FolderMigration.GetState(saved));
        Assert.True(Junction.PointsTo(Private, folder.IdFolder));
        Assert.Equal("a", File.ReadAllText(Path.Combine(Private, "a.txt")));
        Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(settings, entry, _store)); // nothing more to do
        Assert.False(FolderMigration.HasPendingWork(settings));
    }

    [Theory]
    [InlineData("C:saved")]
    [InlineData("A1")]
    [InlineData("A3")]
    [InlineData("A4")]
    [InlineData("A5")]
    public void UnlockedAdoption_CutAtEachStep_Resumes(string cut)
    {
        var (settings, entry) = V1Settings();
        Assert.Throws<CutOff>(() => FolderMigration.Convert(settings, entry, _store, V2Folder.StopAt(cut)));

        var (again, saved) = Reload();
        Assert.Equal(FolderStatus.Pending, saved.Status);
        Assert.NotNull(saved.GetStoreId());
        Assert.NotEqual(LatchState.Missing, FolderMigration.GetState(saved));

        Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(again, saved, _store));
        var folder = Reload().Entry.ToAdoptedFolder()!;
        Assert.Equal(entry.GetStoreId(), folder.Id); // the id saved before the rename is kept
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        JunctionLatch.Lock(folder, Scanner());
        AssertUnlocksCleanly(folder);
    }

    [Fact]
    public void AdoptionFailsAfterTheRename_EntryStaysPending_SoTheAppKeepsIt()
    {
        // Independent review M1: the app forgets a failed new folder only if its entry went back to NotAdopted (nothing
        // moved). A failure after the rename (e.g. the junction can't be created) leaves the data in the store: the entry
        // must stay Pending, in memory and on disk, so it is kept and finished at the next start.
        var (settings, entry) = V1Settings();
        Assert.Throws<IOException>(() => FolderMigration.Convert(settings, entry, _store, step =>
        {
            if (step == "A4")
            {
                throw new IOException("junction failed");
            }
        }));

        Assert.Equal(FolderStatus.Pending, entry.Status);
        var (again, saved) = Reload();
        Assert.Equal(FolderStatus.Pending, saved.Status);
        Assert.False(Path.Exists(Private));
        Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(again, saved, _store));
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(saved.ToAdoptedFolder()!));
    }

    [Fact]
    public void FileOpenInside_AdoptionFails_EntryBackToNotAdopted()
    {
        var (settings, entry) = V1Settings();
        using (new FileStream(Path.Combine(Private, "a.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            Assert.Throws<IOException>(() => FolderMigration.Convert(settings, entry, _store));
        }

        Assert.Equal(FolderStatus.NotAdopted, Reload().Entry.Status);
        Assert.False(File.GetAttributes(Private).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal(FolderStatus.Adopted, FolderMigration.Convert(settings, entry, _store));
    }

    [Fact]
    public void MissingFolder_IsLeftAlone()
    {
        var (settings, entry) = V1Settings();
        entry.Path = Path.Combine(_temp.Root, "gone");

        Assert.Equal(FolderStatus.NotAdopted, FolderMigration.Convert(settings, entry, _store));
        Assert.Equal(LatchState.Missing, FolderMigration.GetState(entry));
    }

    // ------------------------------------------------------------------ v1-locked folders (M1, M2)

    [Fact]
    public void V1LockedFolder_IsMigratedWhileHidden_ThenOldDenyRemoved()
    {
        var (settings, entry) = V1Settings();
        TestShellLinks.Create(Path.Combine(_links, "a.lnk"), Path.Combine(Private, "a.txt")); // made while unlocked
        Latch.Lock(Private);
        AssertV1Hidden(Private);
        Assert.Equal(LatchState.Locked, FolderMigration.GetState(entry));

        // M1: never visible. At every step the old path is the hidden, denied v1 folder or nothing; never a junction.
        var seen = new List<string>();
        var status = FolderMigration.Convert(settings, entry, _store, step =>
        {
            seen.Add(step);
            if (Path.Exists(Private))
            {
                AssertV1Hidden(Private);
            }
        });

        Assert.Equal(FolderStatus.Migrating, status);
        Assert.Equal(["C:saved", "M1:origin", "M1:rename", "M1:deny", "M1:attributes"], seen);
        Assert.False(Path.Exists(Private));
        var folder = entry.ToAdoptedFolder()!;
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        Assert.Equal(LatchState.Locked, FolderMigration.GetState(entry));
        Assert.Equal(FolderStatus.Migrating, Reload().Entry.Status);
        Assert.True(JunctionLatch.IsOldStyleLocked(folder.IdFolder)); // the old deny moved with the folder
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "sub", "b.txt")));

        // M2 in the background: progress counts objects only.
        long last = 0;
        var objects = FolderMigration.CompleteMigration(settings, entry, _store, Scanner(), n => last = n);

        Assert.True(objects >= 7, $"objects {objects}"); // root, a, sub, b, deep, d, dir, c
        Assert.Equal(objects, last);
        Assert.Equal(FolderStatus.Adopted, Reload().Entry.Status);
        Assert.False(FolderMigration.HasPendingWork(settings));
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        Assert.False(JunctionLatch.IsOldStyleLocked(folder.IdFolder));
        Assert.Equal(DenyRecord.Locked, DenyRecord.Read(folder.RecordPath)!.LastState);
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(folder.IdFolder));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "a.txt"))); // shortcut target
        Assert.Equal("d", File.ReadAllText(Path.Combine(folder.IdFolder, "sub", "deep", "d.txt"))); // known gap: exact real path

        AssertUnlocksCleanly(folder);
    }

    [Fact]
    public void V1LockedFolder_WithAFolderShortcutTarget_MigrationCompletes()
    {
        // Regression (functional test 2026-12-02): a shortcut to a SUBFOLDER (Recent, Quick Access) gets the v2 folder deny
        // (ReadData = List) before the walk; the forced-propagation walk must list that subfolder to reach the files below.
        var (settings, entry) = V1Settings();
        TestShellLinks.Create(Path.Combine(_links, "sub.lnk"), Path.Combine(Private, "sub")); // made while unlocked
        TestShellLinks.Create(Path.Combine(_links, "b.lnk"), Path.Combine(Private, "sub", "b.txt"));
        Latch.Lock(Private);
        Assert.Equal(FolderStatus.Migrating, FolderMigration.Convert(settings, entry, _store));

        FolderMigration.CompleteMigration(settings, entry, _store, Scanner());

        Assert.Equal(FolderStatus.Adopted, Reload().Entry.Status);
        var folder = entry.ToAdoptedFolder()!;
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(Path.Combine(folder.IdFolder, "sub"))); // still denied
        Assert.Equal("d", File.ReadAllText(Path.Combine(folder.IdFolder, "sub", "deep", "d.txt"))); // old inherited deny gone below it
        AssertUnlocksCleanly(folder);
    }

    [Theory]
    [InlineData("C:saved")]
    [InlineData("M1:origin")]
    [InlineData("M1:rename")]
    [InlineData("M1:deny")]
    [InlineData("M1:attributes")]
    public void V1LockedMigration_CutInM1_Resumes(string cut)
    {
        var (settings, entry) = V1Settings();
        Latch.Lock(Private);

        Assert.Throws<CutOff>(() => FolderMigration.Convert(settings, entry, _store, V2Folder.StopAt(cut)));

        // Saved as Migrating, with the id, BEFORE the rename; the folder is hidden whatever happened.
        var (again, saved) = Reload();
        Assert.Equal(FolderStatus.Migrating, saved.Status);
        Assert.Equal(entry.GetStoreId(), saved.GetStoreId());
        Assert.Equal(LatchState.Locked, FolderMigration.GetState(saved));
        if (Path.Exists(Private))
        {
            AssertV1Hidden(Private);
        }

        Assert.Equal(FolderStatus.Migrating, FolderMigration.Convert(again, saved, _store));
        FolderMigration.CompleteMigration(again, saved, _store, Scanner());
        Assert.Equal(FolderStatus.Adopted, Reload().Entry.Status);
        AssertUnlocksCleanly(saved.ToAdoptedFolder()!);
    }

    [Theory]
    [InlineData("M1:deny")] // CompleteMigration finishes a cut M1 first
    [InlineData("M2:locking")]
    [InlineData("L1")]
    [InlineData("L4")]
    [InlineData("L6")]
    [InlineData("M2:targets")]
    [InlineData("M2:open")]
    [InlineData("M2:reset")]
    [InlineData("M2:deny")]
    [InlineData("M2:folders")]
    public void V1LockedMigration_CutInM2_Resumes(string cut)
    {
        var (settings, entry) = V1Settings();
        TestShellLinks.Create(Path.Combine(_links, "b.lnk"), Path.Combine(Private, "sub", "b.txt"));
        TestShellLinks.Create(Path.Combine(_links, "dir.lnk"), Path.Combine(Private, "dir")); // a folder target too
        Latch.Lock(Private);
        if (cut == "M1:deny")
        {
            Assert.Throws<CutOff>(() => FolderMigration.Convert(settings, entry, _store, V2Folder.StopAt(cut))); // M2 must finish M1
        }
        else
        {
            Assert.Equal(FolderStatus.Migrating, FolderMigration.Convert(settings, entry, _store));
        }

        var (again, saved) = Reload();
        if (cut != "M1:deny")
        {
            Assert.Throws<CutOff>(() =>
                FolderMigration.CompleteMigration(again, saved, _store, Scanner(), null, V2Folder.StopAt(cut), CancellationToken.None));
            (again, saved) = Reload();
        }

        Assert.Equal(FolderStatus.Migrating, saved.Status);
        Assert.False(Path.Exists(Private)); // still hidden
        Assert.Equal(LatchState.Locked, FolderMigration.GetState(saved));

        FolderMigration.CompleteMigration(again, saved, _store, Scanner());

        Assert.Equal(FolderStatus.Adopted, Reload().Entry.Status);
        var folder = saved.ToAdoptedFolder()!;
        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, "sub", "b.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFileSystemEntries(Path.Combine(folder.IdFolder, "dir"))); // folder target denied again
        AssertUnlocksCleanly(folder);
    }

    [Fact]
    public void M2_CancelledMidWalk_LeavesStaleDenies_NextRunClearsThem()
    {
        var (settings, entry) = V1Settings();
        for (var i = 0; i < 30; i++)
        {
            _temp.WriteFile(Path.Combine("bulk", $"f{i}", "x.txt"), "x");
        }

        Latch.Lock(Private);
        Assert.Equal(FolderStatus.Migrating, FolderMigration.Convert(settings, entry, _store));

        using var cts = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            FolderMigration.CompleteMigration(settings, entry, _store, Scanner(), n =>
            {
                if (n == 5)
                {
                    cts.Cancel();
                }
            }, cts.Token));

        var (again, saved) = Reload();
        Assert.Equal(FolderStatus.Migrating, saved.Status);
        var folder = saved.ToAdoptedFolder()!;
        Assert.False(JunctionLatch.IsOldStyleLocked(folder.IdFolder)); // the top ACE went first ...
        Assert.Throws<UnauthorizedAccessException>(() =>                // ... deeper objects still carry the stale inherited deny
            File.ReadAllText(Path.Combine(folder.IdFolder, "bulk", "f29", "x.txt")));
        Assert.Equal(LatchState.Locked, FolderMigration.GetState(saved)); // the walk had the id deny off; still reads Locked

        FolderMigration.CompleteMigration(again, saved, _store, Scanner()); // forced propagation: runs although the top ACE is gone

        Assert.Equal(FolderStatus.Adopted, Reload().Entry.Status);
        Assert.Equal("x", File.ReadAllText(Path.Combine(folder.IdFolder, "bulk", "f29", "x.txt")));
        AssertUnlocksCleanly(folder);
    }

    [Fact]
    public void V1LockedFolder_WithAnItemWhosePermissionsCantBeChanged_MigrationCompletes()
    {
        // Independent review H2: an item the user can't WRITE_DAC (e.g. created by an administrator) never got the 1.0 deny
        // either. The walk can't rewrite it, but it carries no stale deny: that must not stop the conversion for ever.
        var admin = _temp.WriteFile(Path.Combine("sub", "admin.txt"), "admin");
        RestrictedAcl.Apply(admin, RestrictedAcl.Read);
        var (settings, entry) = V1Settings();
        Latch.Lock(Private);
        FolderMigration.Convert(settings, entry, _store);
        var folder = entry.ToAdoptedFolder()!;

        FolderMigration.CompleteMigration(settings, entry, _store, Scanner());

        Assert.Equal(FolderStatus.Adopted, Reload().Entry.Status);
        JunctionLatch.Unlock(folder);
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        Assert.Equal("admin", File.ReadAllText(Path.Combine(Private, "sub", "admin.txt")));
        Assert.Equal("d", File.ReadAllText(Path.Combine(Private, "sub", "deep", "d.txt")));
        File.Delete(Path.Combine(folder.IdFolder, "sub", "admin.txt")); // its DACL can't be changed: delete it for the clean-up
    }

    [Fact]
    public void V1LockedFolder_WithAStaleDenyThatCantBeRemoved_StaysMigrating()
    {
        // The same item, but it still carries an inherited copy of the 1.0 deny: the conversion must not report done.
        var admin = _temp.WriteFile(Path.Combine("sub", "admin.txt"), "admin");
        var (settings, entry) = V1Settings();
        Latch.Lock(Private);
        RestrictedAcl.Apply(admin, RestrictedAcl.Read, staleV1Deny: true);
        FolderMigration.Convert(settings, entry, _store);
        var folder = entry.ToAdoptedFolder()!;

        Assert.Throws<IOException>(() => FolderMigration.CompleteMigration(settings, entry, _store, Scanner()));

        Assert.Equal(FolderStatus.Migrating, Reload().Entry.Status);
        File.Delete(Path.Combine(folder.IdFolder, "sub", "admin.txt"));
    }

    [Fact]
    public void Unlock_DuringMigration_RemovesTheOldLockFirst()
    {
        var (settings, entry) = V1Settings();
        Latch.Lock(Private);
        FolderMigration.Convert(settings, entry, _store);
        var folder = entry.ToAdoptedFolder()!;

        AssertUnlocksCleanly(folder); // JunctionLatch.Unlock never shows a folder that still carries the old deny
    }

    [Fact]
    public void LatchUnlock_StillRemovesV1Locks()
    {
        Latch.Lock(Private);
        Assert.True(JunctionLatch.IsOldStyleLocked(Private));

        Latch.Unlock(Private);

        Assert.Equal(LatchState.Unlocked, Latch.GetState(Private));
        Assert.Equal("d", File.ReadAllText(Path.Combine(Private, "sub", "deep", "d.txt")));
        Assert.False(File.GetAttributes(Private).HasFlag(FileAttributes.Hidden));
    }
}
