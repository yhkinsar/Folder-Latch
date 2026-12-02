using System.Runtime.InteropServices;
using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// Tells File Explorer that a latched folder appeared or vanished so open windows refresh (docs/LOCK-V2-DESIGN.md
/// sections 1 and 10): a removed junction is a removed folder (RMDIR), a recreated one a new folder (MKDIR), plus
/// UPDATEDIR on the parent. Only called when something actually changed. Safe from any thread; never throws.
/// </summary>
internal static partial class ShellNotify
{
    private const int ShcneMkdir = 0x00000008;
    private const int ShcneRmdir = 0x00000010;
    private const int ShcneAttributes = 0x00000800;
    private const int ShcneUpdateDir = 0x00001000;
    private const uint ShcnfPathW = 0x0005;
    private const uint ShcnfFlushNoWait = 0x3000;

    /// <summary>Visible before a lock, or still at its path and unlocked the old way (v0.1–v1.0 entries).</summary>
    public static bool WasVisibleUnlocked(FolderEntry entry)
    {
        try
        {
            if (!Path.Exists(entry.Path))
            {
                return false;
            }

            return entry.EffectiveStatus is not (FolderStatus.NotAdopted or FolderStatus.Pending)
                   || File.GetAttributes(entry.Path).HasFlag(FileAttributes.ReparsePoint)
                   || Latch.GetState(entry.Path) == LatchState.Unlocked;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>After a lock: the folder vanished (junction removed) → RMDIR; still there (old-style lock) → ATTRIBUTES.</summary>
    public static void AfterLock(string folderPath, bool wasVisibleUnlocked, bool succeeded)
    {
        if (!wasVisibleUnlocked || !succeeded)
        {
            return;
        }

        Send(folderPath, Exists(folderPath) ? ShcneAttributes : ShcneRmdir);
    }

    /// <summary>After an unlock: the folder appeared (junction recreated) → MKDIR.</summary>
    public static void AfterUnlock(string folderPath, bool wasVisible)
    {
        if (!wasVisible && Exists(folderPath))
        {
            Send(folderPath, ShcneMkdir);
        }
    }

    /// <summary>The folder was replaced in place (adopted or released): refresh its parent only.</summary>
    public static void ParentChanged(string folderPath) => Send(folderPath, 0);

    private static bool Exists(string path)
    {
        try
        {
            return Path.Exists(path);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void Send(string folderPath, int folderEvent)
    {
        try
        {
            var full = Path.GetFullPath(folderPath).TrimEnd('\\', '/');
            if (folderEvent != 0)
            {
                Notify(folderEvent, full);
            }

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
