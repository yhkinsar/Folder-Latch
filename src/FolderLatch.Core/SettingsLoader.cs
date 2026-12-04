namespace FolderLatch.Core;

/// <summary>
/// The app's start-up load of the settings (2.0.2): tells a damaged file (can't be understood: Setup may set it aside)
/// from one that can't be read right now (in use, access denied: never set aside or saved over). A read failure is
/// retried a few times over about two seconds first (e.g. a program holding the file at autostart). Only at start-up.
/// </summary>
public static class SettingsLoader
{
    public const int DefaultAttempts = 5;

    public static readonly TimeSpan DefaultPause = TimeSpan.FromMilliseconds(500);

    public static SettingsLoadResult Load(SettingsStoreV3 store) => Load(store, DefaultAttempts, DefaultPause, Thread.Sleep);

    /// <param name="sleep">Waits between tries (tests pass a fake).</param>
    public static SettingsLoadResult Load(SettingsStoreV3 store, int attempts, TimeSpan pause, Action<TimeSpan> sleep)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(sleep);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var settings = store.Load();
                if (settings is { HasCode: true, HasReadableCode: false })
                {
                    // Otherwise the first Unlock… would fail with an unhandled FormatException.
                    return new SettingsLoadResult(null, SettingsLoadProblem.Damaged, store.SettingsPath,
                        new InvalidDataException("The stored unlock code is damaged."));
                }

                return new SettingsLoadResult(settings, SettingsLoadProblem.None, null, null);
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException)
            {
                return new SettingsLoadResult(null, SettingsLoadProblem.Damaged, FileOf(store), ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= attempts)
                {
                    return new SettingsLoadResult(null, SettingsLoadProblem.Unreadable, FileOf(store), ex);
                }

                sleep(pause);
            }
        }
    }

    private static string FileOf(SettingsStoreV3 store) =>
        File.Exists(store.SettingsPath) || !File.Exists(store.LegacySettingsPath) ? store.SettingsPath : store.LegacySettingsPath;
}
