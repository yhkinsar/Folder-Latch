using System.Runtime.InteropServices;

namespace FolderLatch.App;

/// <summary>
/// Windows 11 window frame: dark title bar in dark mode, rounded corners and the Mica title-bar backdrop.
/// Every call is best-effort; older Windows versions simply ignore the attributes.
/// </summary>
internal static partial class WindowChrome
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtMainWindow = 2;

    public static void Apply(Form form)
    {
        form.HandleCreated += (_, _) => ApplyTo(form.Handle);
        if (form.IsHandleCreated)
        {
            ApplyTo(form.Handle);
        }
    }

    private static void ApplyTo(IntPtr hwnd)
    {
        Set(hwnd, DwmwaUseImmersiveDarkMode, Theme.Current.IsDark ? 1 : 0);
        Set(hwnd, DwmwaWindowCornerPreference, DwmwcpRound);
        if (Environment.OSVersion.Version.Build >= 22621)
        {
            Set(hwnd, DwmwaSystemBackdropType, DwmsbtMainWindow);
        }
    }

    private static void Set(IntPtr hwnd, int attribute, int value) =>
        _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
