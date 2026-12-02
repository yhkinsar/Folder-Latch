using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>Where the exe lives and which folders must never be latched.</summary>
internal static class AppPaths
{
    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FolderLatch.exe");

    public static string ExeDirectory => Path.GetDirectoryName(ExePath) ?? AppContext.BaseDirectory;

    public static PathGuard CreatePathGuard(SettingsStoreV3 store) =>
        PathGuard.CreateDefault(ExeDirectory, store.SettingsDirectory);
}
