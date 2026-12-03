using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>Where the exe lives and which folders must never be latched.</summary>
internal static class AppPaths
{
    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FolderLatch.exe");

    public static string ExeDirectory => Path.GetDirectoryName(ExePath) ?? AppContext.BaseDirectory;

    /// <summary>
    /// Debug builds only (compiled out of the published Release exe): with <c>FOLDERLATCH_TEST_SETTINGS_DIR=&lt;folder&gt;</c> a
    /// test copy reads and writes its settings in that folder only, so it can never pick up the owner's real settings in
    /// %LOCALAPPDATA%\FolderLatch (tools/testenv, tools/functest). Null in Release builds or when not set.
    /// </summary>
    public static string? TestSettingsDirectory
    {
        get
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("FOLDERLATCH_TEST_SETTINGS_DIR") is { Length: > 0 } dir && Path.IsPathFullyQualified(dir))
            {
                return Path.GetFullPath(dir);
            }
#endif
            return null;
        }
    }

    /// <summary>The settings file: <see cref="SettingsStoreV3.CreateDefault"/>, or the Debug-only test folder.</summary>
    public static SettingsStoreV3 CreateSettingsStore() =>
        TestSettingsDirectory is { } test
            ? new SettingsStoreV3(Path.Combine(test, SettingsStoreV3.FileName))
            : SettingsStoreV3.CreateDefault(ExeDirectory);

    public static PathGuard CreatePathGuard(SettingsStoreV3 store) =>
        PathGuard.CreateDefault(ExeDirectory, store.SettingsDirectory);
}
