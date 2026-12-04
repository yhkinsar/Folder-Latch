namespace FolderLatch.Core.Tests;

/// <summary>
/// <see cref="SettingsLoader"/> (2.0.2): a damaged file vs one that can't be read right now (retried a few times first),
/// and the v0.1–v1.0 clean-up side effects of <see cref="SettingsStoreV3.Load"/> are best effort.
/// </summary>
public sealed class SettingsLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FolderLatchTests", Guid.NewGuid().ToString("N"));

    public SettingsLoaderTests()
    {
        Directory.CreateDirectory(_dir);
        Store = new SettingsStoreV3(Path.Combine(_dir, SettingsStoreV3.FileName));
    }

    private SettingsStoreV3 Store { get; }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static LatchSettings WithCode()
    {
        var settings = new LatchSettings { Folders = [new FolderEntry(@"D:\Private")] };
        settings.SetCode(UnlockCode.Create("1234", 1_000));
        return settings;
    }

    [Fact]
    public void A_file_held_for_a_moment_is_read_on_a_later_try()
    {
        Store.Save(WithCode());
        var held = new FileStream(Store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var sleeps = 0;

        var result = SettingsLoader.Load(Store, 5, TimeSpan.FromMilliseconds(1), _ =>
        {
            sleeps++;
            held.Dispose(); // the other program lets go
        });

        Assert.Equal(SettingsLoadProblem.None, result.Problem);
        Assert.NotNull(result.Settings);
        Assert.Equal(1, sleeps);
    }

    [Fact]
    public void A_file_that_stays_unreadable_is_reported_as_unreadable_not_damaged()
    {
        Store.Save(WithCode());
        var sleeps = 0;
        SettingsLoadResult result;
        using (new FileStream(Store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = SettingsLoader.Load(Store, 3, TimeSpan.FromMilliseconds(1), _ => sleeps++);
        }

        Assert.Equal(SettingsLoadProblem.Unreadable, result.Problem);
        Assert.Equal(Store.SettingsPath, result.Path);
        Assert.Equal(2, sleeps); // 3 tries
        Assert.False(File.Exists(Store.DamagedPath)); // nothing set aside
        Assert.NotNull(Store.Load()); // the file is intact
    }

    [Fact]
    public void A_damaged_file_is_damaged_at_once()
    {
        File.WriteAllText(Store.SettingsPath, "{ damaged");
        var result = SettingsLoader.Load(Store, 5, TimeSpan.Zero, _ => Assert.Fail("no retry for a damaged file"));
        Assert.Equal(SettingsLoadProblem.Damaged, result.Problem);
        Assert.Equal(Store.SettingsPath, result.Path);
    }

    [Fact]
    public void A_leftover_v1_file_that_cant_be_deleted_never_stops_the_load()
    {
        Store.Save(WithCode());
        File.WriteAllText(Store.LegacySettingsPath, "{}");
        File.SetLastWriteTimeUtc(Store.LegacySettingsPath, DateTime.UtcNow.AddDays(-1)); // older: deleted when possible
        SettingsLoadResult result;
        using (new FileStream(Store.LegacySettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read)) // no delete
        {
            result = SettingsLoader.Load(Store, 1, TimeSpan.Zero, _ => { });
        }

        Assert.Equal(SettingsLoadProblem.None, result.Problem);
        Assert.NotNull(result.Settings);
        Store.Load();
        Assert.False(File.Exists(Store.LegacySettingsPath)); // deleted at the next load
    }

    [Fact]
    public void A_v1_file_is_still_used_when_it_cant_be_deleted_after_conversion()
    {
        new SettingsStore(Store.LegacySettingsPath).Save(WithCode());
        SettingsLoadResult result;
        using (new FileStream(Store.LegacySettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read)) // no delete
        {
            result = SettingsLoader.Load(Store, 1, TimeSpan.Zero, _ => { });
        }

        Assert.Equal(SettingsLoadProblem.None, result.Problem);
        Assert.Equal(FolderStatus.NotAdopted, Assert.Single(result.Settings!.Folders).Status);
        Assert.True(File.Exists(Store.SettingsPath)); // v3 written
    }
}
