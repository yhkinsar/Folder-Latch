namespace FolderLatch.Core.Tests;

/// <summary>The v3 settings file (folderlatch2.settings.json): round trip, DPAPI ids, migration from v0.1–v1.0 files.</summary>
public sealed class SettingsStoreV3Tests : IDisposable
{
    private const string Id = "0123456789abcdef0123456789abcdef";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FolderLatchTests", Guid.NewGuid().ToString("N"));

    public SettingsStoreV3Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private SettingsStoreV3 Store => new(Path.Combine(_dir, SettingsStoreV3.FileName));

    private string LegacyPath => Path.Combine(_dir, SettingsStore.FileName);

    private static string CodeJson(UnlockCode code) =>
        $"\"CodeSalt\": \"{Convert.ToBase64String(code.Salt)}\", \"CodeHash\": \"{Convert.ToBase64String(code.Hash)}\", \"CodeIterations\": {code.Iterations}";

    [Fact]
    public void Missing_IsNull()
    {
        Assert.Null(Store.Load());
        Assert.False(File.Exists(Store.SettingsPath));
    }

    [Fact]
    public void Save_WithoutChange_DoesNotRewriteTheFile()
    {
        var settings = new LatchSettings { Folders = [new FolderEntry(@"D:\Private") { Status = FolderStatus.Adopted }] };
        settings.Folders[0].SetStoreId(Id);
        settings.SetCode(UnlockCode.Create("1234", 1_000));
        Store.Save(settings);
        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Store.SettingsPath, written);

        Store.Save(Store.Load()!); // same content (as Settings → Save without a change)
        Assert.Equal(written, File.GetLastWriteTimeUtc(Store.SettingsPath));

        settings.AutoLockMinutes = 3;
        Store.Save(settings);
        Assert.NotEqual(written, File.GetLastWriteTimeUtc(Store.SettingsPath));
        Assert.Equal(3, Store.Load()!.AutoLockMinutes);
    }

    [Fact]
    public void RoundTrip_KeepsOptionsCodeIdAndStatus()
    {
        var settings = new LatchSettings { TrayName = "Notes", AutoLockMinutes = 7, LockOnWindowsLock = false, LockHotkey = "Ctrl+Shift+F9" };
        settings.SetCode(UnlockCode.Create("1234", 1_000));
        var adopted = new FolderEntry(@"D:\Private") { Status = FolderStatus.Adopted };
        adopted.SetStoreId(Id);
        var migrating = new FolderEntry(@"E:\Old") { Status = FolderStatus.Migrating };
        migrating.SetStoreId(Id.ToUpperInvariant());
        settings.Folders = [adopted, migrating, new FolderEntry(@"E:\New")];

        Store.Save(settings);
        var loaded = Store.Load()!;

        Assert.Equal(LatchSettings.V3SchemaVersion, loaded.SchemaVersion);
        Assert.True(loaded.VerifyCode("1234"));
        Assert.Equal(("Notes", 7, false, "Ctrl+Shift+F9"), (loaded.TrayName, loaded.AutoLockMinutes, loaded.LockOnWindowsLock, loaded.LockHotkey));
        Assert.Equal([@"D:\Private", @"E:\Old", @"E:\New"], loaded.FolderPaths);
        Assert.Equal([FolderStatus.Adopted, FolderStatus.Migrating, FolderStatus.NotAdopted], loaded.Folders.Select(f => f.EffectiveStatus));
        Assert.Equal(Id, loaded.Folders[0].GetStoreId());
        Assert.Equal(Id, loaded.Folders[1].GetStoreId());
        Assert.Null(loaded.Folders[2].GetStoreId());
        Assert.Equal(new AdoptedFolder(@"D:\Private", Id), loaded.Folders[0].ToAdoptedFolder());
        Assert.False(File.Exists(Store.SettingsPath + ".tmp"));
    }

    [Fact]
    public void File_NeverHoldsTheIdInPlainText()
    {
        var settings = new LatchSettings();
        var entry = new FolderEntry(@"D:\Private") { Status = FolderStatus.Adopted };
        entry.SetStoreId(Id);
        settings.Folders = [entry];

        Store.Save(settings);
        var json = File.ReadAllText(Store.SettingsPath);

        Assert.DoesNotContain(Id, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(JunctionLatch.StoreName, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"SchemaVersion\": 3", json, StringComparison.Ordinal);
        Assert.Contains("\"Status\": \"Adopted\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("FolderPath", json, StringComparison.Ordinal);
    }

    [Fact]
    public void DamagedOrForeignId_ReadsAsNoId()
    {
        Assert.Null(new FolderEntry(@"D:\P") { Id = "not base64!" }.GetStoreId());
        Assert.Null(new FolderEntry(@"D:\P") { Id = Convert.ToBase64String(Dpapi.Protect("x"u8.ToArray())) }.GetStoreId());
        Assert.Null(new FolderEntry(@"D:\P") { Id = Dpapi.ProtectStoreId("too-short") }.GetStoreId());
        Assert.Throws<ArgumentException>(() => new FolderEntry(@"D:\P").SetStoreId("nope"));
    }

    [Fact]
    public void V1File_IsMigrated_ThenDeleted()
    {
        var code = UnlockCode.Create("1234", 1_000);
        File.WriteAllText(LegacyPath, $$"""
            { "SchemaVersion": 2, "Folders": [ { "Path": "D:\\A" }, { "Path": "E:\\B" } ],
              "TrayName": "T", "AutoLockMinutes": 3, {{CodeJson(code)}} }
            """);

        var loaded = Store.Load()!;

        Assert.False(File.Exists(LegacyPath));
        Assert.True(File.Exists(Store.SettingsPath));
        Assert.Equal([@"D:\A", @"E:\B"], loaded.FolderPaths);
        Assert.All(loaded.Folders, f => Assert.Equal(FolderStatus.NotAdopted, f.Status));
        Assert.All(loaded.Folders, f => Assert.Null(f.Id));
        Assert.True(loaded.VerifyCode("1234"));
        Assert.Equal(("T", 3), (loaded.TrayName, loaded.AutoLockMinutes));
        Assert.Equal(LatchSettings.V3SchemaVersion, loaded.SchemaVersion);

        var again = Store.Load()!; // from the v3 file now
        Assert.Equal([@"D:\A", @"E:\B"], again.FolderPaths);
        Assert.True(again.VerifyCode("1234"));
    }

    [Fact]
    public void V01File_WithFolderPath_IsMigrated()
    {
        var code = UnlockCode.Create("1234", 1_000);
        File.WriteAllText(LegacyPath, $$"""{ "FolderPath": "D:\\Private", "LockHotkey": "Ctrl+Alt+K", {{CodeJson(code)}} }""");

        var loaded = Store.Load()!;

        Assert.Equal([@"D:\Private"], loaded.FolderPaths);
        Assert.Null(loaded.FolderPath);
        Assert.True(loaded.IsConfigured);
        Assert.Equal("Ctrl+Alt+K", loaded.LockHotkey);
        Assert.False(File.Exists(LegacyPath));
        Assert.DoesNotContain("FolderPath", File.ReadAllText(Store.SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public void DamagedV1File_Throws_AndIsKept()
    {
        File.WriteAllText(LegacyPath, "{ not json");

        Assert.Throws<InvalidDataException>(() => Store.Load());
        Assert.True(File.Exists(LegacyPath));
        Assert.False(File.Exists(Store.SettingsPath));
    }

    [Fact]
    public void InterruptedMigration_V3WrittenV1NotDeleted_FinishesOnNextLoad()
    {
        File.WriteAllText(LegacyPath, """{ "SchemaVersion": 2, "Folders": [ { "Path": "D:\\Old" } ] }""");
        File.SetLastWriteTimeUtc(LegacyPath, DateTime.UtcNow.AddMinutes(-5));
        var settings = new LatchSettings { Folders = [new FolderEntry(@"D:\New") { Status = FolderStatus.NotAdopted }] };
        Store.Save(settings); // as if the process died right after writing v3

        var loaded = Store.Load()!;

        Assert.Equal([@"D:\New"], loaded.FolderPaths); // v3 wins
        Assert.False(File.Exists(LegacyPath));
    }

    [Fact]
    public void V1FileNewerThanV3_IsLeftAloneAndIgnored()
    {
        Store.Save(new LatchSettings { Folders = [new FolderEntry(@"D:\New")] });
        File.SetLastWriteTimeUtc(Store.SettingsPath, DateTime.UtcNow.AddMinutes(-5));
        File.WriteAllText(LegacyPath, """{ "SchemaVersion": 2, "Folders": [ { "Path": "D:\\WrittenByV1" } ] }""");

        var loaded = Store.Load()!;

        Assert.Equal([@"D:\New"], loaded.FolderPaths);
        Assert.True(File.Exists(LegacyPath)); // a downgrade wrote it: not ours to delete
    }

    [Fact]
    public void NewerSchema_IsRefused()
    {
        File.WriteAllText(Store.SettingsPath, """{ "SchemaVersion": 4, "Folders": [] }""");
        Assert.Throws<InvalidDataException>(() => Store.Load());
    }

    [Fact]
    public void Delete_RemovesV3AndLeftoverV1()
    {
        Store.Save(new LatchSettings());
        File.WriteAllText(LegacyPath, "{}");

        Store.Delete();

        Assert.False(File.Exists(Store.SettingsPath));
        Assert.False(File.Exists(LegacyPath));
        Store.Delete();
    }

    [Fact]
    public void CreateDefault_StaysNextToAnExistingV1File()
    {
        File.WriteAllText(LegacyPath, "{}");
        var store = SettingsStoreV3.CreateDefault(_dir, Path.Combine(_dir, "appdata"));
        Assert.Equal(Path.Combine(_dir, SettingsStoreV3.FileName), store.SettingsPath);
        Assert.Equal(LegacyPath, store.LegacySettingsPath);
    }

    /// <summary>Independent review L17: Setup kept no copy of a settings file it could not read before saving over it.</summary>
    [Fact]
    public void SetAsideDamaged_KeepsTheDamagedFile_BeforeTheFirstSave()
    {
        File.WriteAllText(Store.SettingsPath, "{ damaged");
        Assert.Throws<InvalidDataException>(() => Store.Load());

        var kept = Store.SetAsideDamaged();
        Store.Save(new LatchSettings());

        Assert.Equal(Path.Combine(_dir, "folderlatch2.settings.damaged.json"), kept);
        Assert.Equal("{ damaged", File.ReadAllText(kept!));
        Assert.NotNull(Store.Load());
    }

    [Fact]
    public void SetAsideDamaged_NeverOverwritesAnOlderDifferentCopy_AndKeepsAnIdenticalOne()
    {
        // Review 2.0.2 B4: an older, different damaged copy was overwritten.
        var second = Path.Combine(_dir, "folderlatch2.settings.damaged-2.json");
        File.WriteAllText(Store.DamagedPath, "older");
        File.WriteAllText(Store.SettingsPath, "newer");
        Assert.Equal(second, Store.SetAsideDamaged());
        Assert.Equal("older", File.ReadAllText(Store.DamagedPath));
        Assert.Equal("newer", File.ReadAllText(second));
        Assert.False(File.Exists(Store.SettingsPath));

        File.WriteAllText(Store.SettingsPath, "newer");
        Assert.Equal(second, Store.SetAsideDamaged());
        Assert.Equal("newer", File.ReadAllText(second));
        Assert.False(File.Exists(Store.SettingsPath));
        Assert.False(File.Exists(Path.Combine(_dir, "folderlatch2.settings.damaged-3.json")));
    }

    [Fact]
    public void DeleteDamagedCopies_RemovesEveryKeptCopy_AndNothingElse()
    {
        // Review 2.0.2 B3: the kept copies hold plain-text paths and an old code hash; removing the last folder deletes them.
        Store.Save(new LatchSettings());
        File.WriteAllText(Store.DamagedPath, "a");
        File.WriteAllText(Path.Combine(_dir, "folderlatch2.settings.damaged-2.json"), "b");
        File.WriteAllText(Store.LegacyDamagedPath, "c");
        var other = Path.Combine(_dir, "folderlatch2.settings.damaged-notes.json");
        File.WriteAllText(other, "not ours");
        var signed = Path.Combine(_dir, "folderlatch2.settings.damaged-+2.json"); // digits only, like the recovery script
        File.WriteAllText(signed, "not ours either");

        Assert.Equal(3, Store.DamagedCopies().Count);
        Store.Delete();
        Store.DeleteDamagedCopies();

        Assert.Empty(Store.DamagedCopies());
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(signed));
        Assert.False(File.Exists(Store.SettingsPath));
        Store.DeleteDamagedCopies();
    }

    [Fact]
    public void SetAsideDamaged_ADamagedV1File_IsKeptUnderItsOwnName_AndNothingThereIsNull()
    {
        Assert.Null(Store.SetAsideDamaged());

        File.WriteAllText(LegacyPath, "{ damaged v1");
        var kept = Store.SetAsideDamaged();

        Assert.Equal(Path.Combine(_dir, "folderlatch.settings.damaged.json"), kept);
        Assert.False(File.Exists(LegacyPath));
        Assert.Equal("{ damaged v1", File.ReadAllText(kept!));
    }

    [Fact]
    public void SetAsideDamaged_WhenTheRenameFails_Throws_AndTheFileStays()
    {
        File.WriteAllText(Store.SettingsPath, "{ damaged");
        using (new FileStream(Store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read)) // no delete sharing
        {
            Assert.ThrowsAny<IOException>(() => Store.SetAsideDamaged());
        }

        Assert.Equal("{ damaged", File.ReadAllText(Store.SettingsPath));
    }

    [Fact]
    public void CreateDefault_UsesTheWritableExeFolder_WhenNoSettingsExistAnywhere()
    {
        var store = SettingsStoreV3.CreateDefault(_dir, Path.Combine(_dir, "appdata"));
        Assert.Equal(Path.Combine(_dir, SettingsStoreV3.FileName), store.SettingsPath);
    }

    /// <summary>Independent review M4: an existing %LOCALAPPDATA% file wins over a writable exe folder without settings.</summary>
    [Theory]
    [InlineData(SettingsStoreV3.FileName)]
    [InlineData(SettingsStore.FileName)]
    public void CreateDefault_PrefersAnExistingLocalAppDataFile_OverAWritableExeFolder(string existing)
    {
        var appData = Path.Combine(_dir, "appdata");
        Directory.CreateDirectory(Path.Combine(appData, SettingsStore.AppDataFolderName));
        File.WriteAllText(Path.Combine(appData, SettingsStore.AppDataFolderName, existing), "{}");

        var store = SettingsStoreV3.CreateDefault(_dir, appData);

        Assert.Equal(Path.Combine(appData, SettingsStore.AppDataFolderName, SettingsStoreV3.FileName), store.SettingsPath);
    }

    [Fact]
    public void CreateDefault_ASettingsFileNextToTheExe_WinsOverLocalAppData()
    {
        var appData = Path.Combine(_dir, "appdata");
        Directory.CreateDirectory(Path.Combine(appData, SettingsStore.AppDataFolderName));
        File.WriteAllText(Path.Combine(appData, SettingsStore.AppDataFolderName, SettingsStoreV3.FileName), "{}");
        File.WriteAllText(Path.Combine(_dir, SettingsStoreV3.FileName), "{}");

        var store = SettingsStoreV3.CreateDefault(_dir, appData);

        Assert.Equal(Path.Combine(_dir, SettingsStoreV3.FileName), store.SettingsPath);
    }

    [Fact]
    public void CreateDefault_FallsBackToLocalAppData_WhenTheExeFolderIsNotWritable()
    {
        var appData = Path.Combine(_dir, "appdata");
        var store = SettingsStoreV3.CreateDefault(Path.Combine(_dir, "missing-exe-folder"), appData);
        Assert.Equal(Path.Combine(appData, SettingsStore.AppDataFolderName, SettingsStoreV3.FileName), store.SettingsPath);
    }

    /// <summary>
    /// Downgrade (docs/LOCK-V2-DESIGN.md section 7): v1.0's store (unchanged here: same file name and location rule) finds
    /// no settings after the migration, so v1.0 starts Setup and <c>--lock</c> exits with 2; it never reads or rewrites
    /// the v3 file (which would drop the ids).
    /// </summary>
    [Fact]
    public void Downgrade_V1StoreFindsNothingAfterMigration()
    {
        File.WriteAllText(LegacyPath, """{ "SchemaVersion": 2, "Folders": [ { "Path": "D:\\A" } ] }""");
        Store.Load();

        var v1 = SettingsStore.CreateDefault(_dir, Path.Combine(_dir, "appdata"));

        Assert.Equal(LegacyPath, v1.SettingsPath);
        Assert.Null(v1.Load());
        Assert.NotEqual(SettingsStore.FileName, SettingsStoreV3.FileName, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void V1Store_StillWritesNoV3Fields()
    {
        var store = new SettingsStore(LegacyPath);
        store.Save(new LatchSettings { Folders = [new FolderEntry(@"D:\A")] });

        var json = File.ReadAllText(LegacyPath);

        Assert.DoesNotContain("\"Id\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Status\"", json, StringComparison.Ordinal);
        Assert.Contains("\"SchemaVersion\": 2", json, StringComparison.Ordinal);
    }
}
