namespace FolderLatch.Core.Tests;

/// <summary>v0.1 settings files (single FolderPath) must keep working after upgrading to v0.2.</summary>
public sealed class SettingsMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FolderLatchTests", Guid.NewGuid().ToString("N"));

    public SettingsMigrationTests() => Directory.CreateDirectory(_dir);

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

    private SettingsStore StoreWith(string json)
    {
        var path = Path.Combine(_dir, SettingsStore.FileName);
        File.WriteAllText(path, json);
        return new SettingsStore(path);
    }

    [Fact]
    public void V010File_MovesFolderPathIntoFolders_AndKeepsEverythingElse()
    {
        var code = UnlockCode.Create("1234", 1_000);
        var store = StoreWith($$"""
            {
              "FolderPath": "D:\\Private",
              "TrayName": "Notes",
              "AutoLockMinutes": 7,
              "LockOnWindowsLock": false,
              "LockOnStart": true,
              "HotkeyEnabled": true,
              "LockHotkey": "Ctrl+Shift+F9",
              "CodeSalt": "{{Convert.ToBase64String(code.Salt)}}",
              "CodeHash": "{{Convert.ToBase64String(code.Hash)}}",
              "CodeIterations": 1000
            }
            """);

        var s = store.Load();

        Assert.NotNull(s);
        Assert.Equal([@"D:\Private"], s.FolderPaths);
        Assert.Null(s.FolderPath);
        Assert.Equal(2, s.SchemaVersion);
        Assert.True(s.IsConfigured);
        Assert.True(s.VerifyCode("1234"));
        Assert.Equal("Notes", s.TrayName);
        Assert.Equal(7, s.AutoLockMinutes);
        Assert.False(s.LockOnWindowsLock);
        Assert.Equal("Ctrl+Shift+F9", s.GetLockHotkey().ToString());
    }

    [Fact]
    public void MigratedFile_IsSavedWithoutFolderPath()
    {
        var store = StoreWith("""{ "FolderPath": "D:\\Private" }""");
        var s = store.Load()!;
        store.Save(s);

        var json = File.ReadAllText(store.SettingsPath);
        Assert.DoesNotContain("FolderPath", json, StringComparison.Ordinal);
        Assert.Contains("\"SchemaVersion\": 2", json, StringComparison.Ordinal);
        Assert.Equal([@"D:\Private"], store.Load()!.FolderPaths);
    }

    [Fact]
    public void V010File_WithoutFolder_IsNotConfigured()
    {
        var s = StoreWith("""{ "TrayName": "x" }""").Load()!;
        Assert.Empty(s.Folders);
        Assert.False(s.IsConfigured);
    }

    [Fact]
    public void NullFolders_IsTreatedAsEmpty()
    {
        var s = StoreWith("""{ "SchemaVersion": 2, "Folders": null }""").Load()!;
        Assert.NotNull(s.Folders);
        Assert.Empty(s.Folders);
    }

    [Fact]
    public void NullFolderEntries_AreDropped()
    {
        var s = StoreWith("""{ "SchemaVersion": 2, "Folders": [ null, { "Path": "D:\\Private" }, null ] }""").Load()!;
        Assert.Equal([@"D:\Private"], s.FolderPaths);
    }

    [Theory]
    [InlineData("not base64!", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", 1000)]
    [InlineData("AQIDBAUGBwgJCgsMDQ4PEA==", "dG9vIHNob3J0", 1000)]
    [InlineData("AQIDBAUGBwgJCgsMDQ4PEA==", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", 0)]
    public void DamagedCode_IsNotReadable(string salt, string hash, int iterations)
    {
        var s = new LatchSettings { CodeSalt = salt, CodeHash = hash, CodeIterations = iterations };
        Assert.True(s.HasCode);
        Assert.False(s.HasReadableCode);
    }

    [Fact]
    public void ValidCode_IsReadable()
    {
        var s = new LatchSettings();
        Assert.False(s.HasReadableCode);
        s.SetCode(UnlockCode.Create("1234", 1_000));
        Assert.True(s.HasReadableCode);
    }

    [Fact]
    public void Migrate_DoesNotDuplicateAFolderAlreadyInTheList()
    {
        var s = new LatchSettings { FolderPath = @"d:\private\", Folders = [new FolderEntry(@"D:\Private")] };
        Assert.True(s.MigrateLegacy());
        Assert.Single(s.Folders);
        Assert.False(s.MigrateLegacy());
    }

    [Fact]
    public void Clone_CopiesTheFolderList()
    {
        var s = new LatchSettings { Folders = [new FolderEntry(@"D:\A")] };
        var copy = s.Clone();
        copy.Folders.Add(new FolderEntry(@"D:\B"));
        copy.Folders[0].Path = @"D:\Changed";

        Assert.Equal([@"D:\A"], s.FolderPaths);
    }

    [Theory]
    [InlineData(@"D:\Private\Photos", "Photos")]
    [InlineData(@"D:\Private\Photos\", "Photos")]
    [InlineData(@"E:\Games", "Games")]
    public void FolderEntry_Name_IsTheFoldersOwnName(string path, string name)
    {
        Assert.Equal(name, new FolderEntry(path).Name);
    }

    [Fact]
    public void Delete_RemovesTheFile_AndIsSafeWhenMissing()
    {
        var store = StoreWith("{}");
        store.Delete();
        Assert.False(File.Exists(store.SettingsPath));
        store.Delete();
        Assert.Null(store.Load());
    }
}
