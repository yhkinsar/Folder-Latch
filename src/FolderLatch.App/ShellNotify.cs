using System.Runtime.InteropServices;

namespace FolderLatch.App;

/// <summary>Tells File Explorer that a folder's attributes/contents changed so open windows refresh.</summary>
internal static partial class ShellNotify
{
    private const int ShcneAttributes = 0x00000800;
    private const int ShcneUpdateDir = 0x00001000;
    private const uint ShcnfPathW = 0x0005;
    private const uint ShcnfFlushNoWait = 0x3000;

    public static void FolderChanged(string folderPath)
    {
        try
        {
            var full = Path.GetFullPath(folderPath);
            Notify(ShcneAttributes, full);
            var parent = Path.GetDirectoryName(full);
            if (parent is not null)
            {
                Notify(ShcneUpdateDir, parent);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            // Refreshing Explorer is cosmetic; never fail a lock because of it.
        }
    }

    private static void Notify(int eventId, string path)
    {
        var ptr = Marshal.StringToHGlobalUni(path);
        try
        {
            SHChangeNotify(eventId, ShcnfPathW | ShcnfFlushNoWait, ptr, IntPtr.Zero);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
}
