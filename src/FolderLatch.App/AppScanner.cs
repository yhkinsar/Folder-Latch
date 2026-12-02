using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>The shortcut scanner the app uses: the fixed default sources (docs/LOCK-V2-DESIGN.md section 5).</summary>
internal static class AppScanner
{
    public static IShortcutScanner Create()
    {
#if DEBUG
        // Debug builds only (never in the published Release exe): FOLDERLATCH_TEST_SCAN_SOURCES=<folder>[;<folder>...] makes
        // a test copy scan only those folders (top level), so tests never read the real Recent, jump lists, Desktop or
        // Start Menu.
        if (Environment.GetEnvironmentVariable("FOLDERLATCH_TEST_SCAN_SOURCES") is { Length: > 0 } testSources)
        {
            return new ShortcutScanner(testSources.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
#endif
        return ShortcutScanner.CreateDefault();
    }
}
