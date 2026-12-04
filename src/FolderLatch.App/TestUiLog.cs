using System.Diagnostics;

namespace FolderLatch.App;

/// <summary>
/// Debug builds only (calls are compiled out of the published Release exe): with FOLDERLATCH_TEST_UI_LOG=&lt;file&gt;, every
/// tray tooltip and balloon text and the tray icon's state (when it changes) is appended to that file, so the automated
/// functional test (tools/functest) can check that what is shown without the code never names a folder and shows only
/// Locked / Unlocked / not found. The tray itself can't be read on the test's hidden desktop.
/// </summary>
internal static class TestUiLog
{
    [Conditional("DEBUG")]
    public static void Write(string kind, string text)
    {
#if DEBUG // the body too, so the Release exe has no trace of the seam
        if (Environment.GetEnvironmentVariable("FOLDERLATCH_TEST_UI_LOG") is not { Length: > 0 } file)
        {
            return;
        }

        try
        {
            File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss.fff}\t{kind}\t{text.Replace('\n', ' ').Replace('\r', ' ')}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // Test aid only.
        }
#endif
    }
}
