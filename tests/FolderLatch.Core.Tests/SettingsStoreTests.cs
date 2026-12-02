namespace FolderLatch.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FolderLatchTests", Guid.NewGuid().ToString("N"));

    public SettingsStoreTests() => Directory.CreateDirectory(_dir);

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

    [Fact]
    public void Load_ReturnsNull_WhenFileMissing()
    {
        var store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
        Assert.Null(store.Load());
    }

    [Fact]
    public void SaveThenLoad_RoundTrips_AndLeavesNoTempFile()
    {
        var store = new SettingsStore(Path.Combine(_dir, "sub", SettingsStore.FileName));
        var settings = new LatchSettings
        {
            Folders = [new FolderEntry(@"D:\Private"), new FolderEntry(@"E:\Games")],
            TrayName = "Notes",
            AutoLockMinutes = 5,
            LockOnWindowsLock = false,
            LockOnStart = false,
            HotkeyEnabled = false,
        };
        settings.SetCode(UnlockCode.Create("1234", 1_000));

        store.Save(settings);
        store.Save(settings); // overwrite works

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal([@"D:\Private", @"E:\Games"], loaded.FolderPaths);
        Assert.Null(loaded.FolderPath);
        Assert.Equal(LatchSettings.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.Equal("Notes", loaded.TrayName);
        Assert.Equal(5, loaded.AutoLockMinutes);
        Assert.False(loaded.LockOnWindowsLock);
        Assert.False(loaded.LockOnStart);
        Assert.False(loaded.HotkeyEnabled);
        Assert.True(loaded.IsConfigured);
        Assert.True(loaded.VerifyCode("1234"));
        Assert.False(File.Exists(store.SettingsPath + ".tmp"));
    }

    [Fact]
    public void SavedFile_DoesNotContainPlainCode()
    {
        var store = new SettingsStore(Path.Combine(_dir, SettingsStore.FileName));
        var settings = new LatchSettings();
        settings.SetCode(UnlockCode.Create("plain-text-code", 1_000));
        store.Save(settings);

        Assert.DoesNotContain("plain-text-code", File.ReadAllText(store.SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public void Load_DamagedFile_ThrowsInvalidData()
    {
        var path = Path.Combine(_dir, SettingsStore.FileName);
        File.WriteAllText(path, "{ not json");
        Assert.Throws<InvalidDataException>(() => new SettingsStore(path).Load());
    }

    [Fact]
    public void Defaults_AreSensible()
    {
        var s = new LatchSettings();
        Assert.Equal("FolderLatch", s.TrayName);
        Assert.Equal(15, s.AutoLockMinutes);
        Assert.True(s.LockOnWindowsLock);
        Assert.True(s.LockOnStart);
        Assert.True(s.HotkeyEnabled);
        Assert.False(s.IsConfigured);
        Assert.Equal("FolderLatch", new LatchSettings { TrayName = "  " }.DisplayName);
    }

    [Fact]
    public void CreateDefault_UsesExeFolder_WhenWritable()
    {
        var store = SettingsStore.CreateDefault(_dir, Path.Combine(_dir, "appdata"));
        Assert.Equal(Path.Combine(_dir, SettingsStore.FileName), store.SettingsPath);
    }

    [Fact]
    public void CreateDefault_FallsBackToLocalAppData_WhenExeFolderNotUsable()
    {
        var missing = Path.Combine(_dir, "no-such-dir");
        var appData = Path.Combine(_dir, "appdata");
        var store = SettingsStore.CreateDefault(missing, appData);
        Assert.Equal(Path.Combine(appData, "FolderLatch", SettingsStore.FileName), store.SettingsPath);
    }
}
