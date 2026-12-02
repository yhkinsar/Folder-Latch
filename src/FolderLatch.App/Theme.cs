using Microsoft.Win32;

namespace FolderLatch.App;

/// <summary>
/// The app's look: light or dark colours (following the Windows "app mode" setting when the app starts),
/// Windows 11 fonts with fallbacks, and icon glyphs.
/// </summary>
internal static class Theme
{
    private static readonly Dictionary<float, Font> IconFonts = [];

    static Theme()
    {
        // FOLDERLATCH_THEME=light|dark overrides the Windows setting (for screenshots and testing).
        var forced = Environment.GetEnvironmentVariable("FOLDERLATCH_THEME");
        var dark = forced?.Equals("dark", StringComparison.OrdinalIgnoreCase) == true
            || (forced?.Equals("light", StringComparison.OrdinalIgnoreCase) != true && ReadWindowsAppsUseDarkMode());
        Current = dark ? Palette.Dark : Palette.Light;

        var text = PickFamily("Segoe UI Variable Text", "Segoe UI");
        var semibold = PickFamily("Segoe UI Variable Text Semibold", "Segoe UI Semibold", "Segoe UI");
        var displaySemibold = PickFamily("Segoe UI Variable Display Semib", "Segoe UI Semibold", "Segoe UI");
        IconFamily = PickFamily("Segoe Fluent Icons", "Segoe MDL2 Assets", "Segoe UI Symbol");

        Body = new Font(text, 10f);
        BodyStrong = new Font(semibold, 10f, semibold == "Segoe UI" ? FontStyle.Bold : FontStyle.Regular);
        Caption = new Font(text, 9f);
        Subtitle = new Font(displaySemibold, 13f, displaySemibold == "Segoe UI" ? FontStyle.Bold : FontStyle.Regular);
        Title = new Font(displaySemibold, 18f, displaySemibold == "Segoe UI" ? FontStyle.Bold : FontStyle.Regular);
    }

    public static Palette Current { get; }

    public static Font Body { get; }

    public static Font BodyStrong { get; }

    public static Font Caption { get; }

    public static Font Subtitle { get; }

    public static Font Title { get; }

    public static string IconFamily { get; }

    /// <summary>The icon font (Segoe Fluent Icons on Windows 11) at the given size in points.</summary>
    public static Font Icon(float points)
    {
        if (!IconFonts.TryGetValue(points, out var font))
        {
            font = new Font(IconFamily, points);
            IconFonts[points] = font;
        }

        return font;
    }

    private static bool ReadWindowsAppsUseDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static string PickFamily(params string[] names)
    {
        foreach (var name in names)
        {
            try
            {
                using var family = new FontFamily(name);
                return family.Name;
            }
            catch (ArgumentException)
            {
                // not installed; try the next one
            }
        }

        return Control.DefaultFont.FontFamily.Name;
    }
}
