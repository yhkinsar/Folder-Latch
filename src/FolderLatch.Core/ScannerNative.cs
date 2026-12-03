using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FolderLatch.Core;

/// <summary>
/// Non-throwing Win32 helpers used by <see cref="ShortcutScanner"/>: metadata-only opens (by path or by NTFS object ID),
/// file identity, final paths and volume GUID paths (all through the P/Invokes in <see cref="FileIds"/>), the drive
/// type, and the shell's IDList-to-path conversion. Nothing here reads file data or writes anything.
/// </summary>
internal static partial class ScannerNative
{
    /// <summary>Opens a file or folder for attributes only (follows junctions). Null if it can't be opened.</summary>
    public static SafeFileHandle? OpenForAttributes(string path) => FileIds.TryOpenForAttributes(path);

    /// <summary>Opens a file or folder by NTFS object ID on the volume of <paramref name="volumeHint"/>. Null if not found.</summary>
    public static SafeFileHandle? OpenByObjectId(SafeFileHandle volumeHint, Guid objectId) => FileIds.TryOpenByObjectId(volumeHint, objectId);

    /// <summary>Drive-letter (or mount-folder) path of an open handle, without the \\?\ prefix. Null on failure.</summary>
    public static string? FinalPath(SafeFileHandle handle) => FileIds.TryGetFinalPath(handle);

    /// <summary>The 128-bit NTFS file ID (FILE_ID_INFO) and the volume serial of an open handle.</summary>
    public static (UInt128 FileId, ulong VolumeSerial)? GetFileId(SafeFileHandle handle) => FileIds.TryGetFileId(handle);

    public static bool? IsDirectory(SafeFileHandle handle) => FileIds.TryIsDirectory(handle);

    /// <summary>Mount point of the volume holding <paramref name="path"/>, e.g. <c>H:\</c>. Null on failure.</summary>
    public static string? VolumeMountPoint(string path) => FileIds.TryGetVolumeMountPoint(path);

    /// <summary>Volume GUID path (<c>\\?\Volume{guid}\</c>) of a mount point. Null on failure.</summary>
    public static string? VolumeGuidPath(string mountPoint) => FileIds.TryGetVolumeGuidPathOfMountPoint(mountPoint);

    /// <summary>
    /// True unless the path is a plain local drive-letter path (<c>X:\...</c>, optionally with <c>\\?\</c>) on a drive that
    /// is not remote. UNC, device and relative paths count as network/unknown. Only the path string and the drive type
    /// are looked at; nothing on the network is contacted.
    /// </summary>
    public static bool IsNetworkOrUnknown(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length > 6 && path[5] == ':')
        {
            path = path[4..];
        }

        if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || !char.IsAsciiLetter(path[0]))
        {
            return true;
        }

        // 0 DRIVE_UNKNOWN, 1 DRIVE_NO_ROOT_DIR, 4 DRIVE_REMOTE.
        var type = VolumeInfo.DriveType(path[..3]);
        return type is 0 or 1 or 4;
    }

    /// <summary>
    /// File-system path of a serialized absolute IDList (shell string conversion only: nothing is opened or resolved).
    /// </summary>
    public static string? PathFromIdList(ReadOnlySpan<byte> idList)
    {
        // Copy with two extra zero bytes so a malformed list is always terminated inside our buffer.
        var bytes = new byte[idList.Length + 2];
        idList.CopyTo(bytes);
        var copy = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, copy, bytes.Length);
            var buffer = new char[32768];
            if (!SHGetPathFromIDListEx(copy, buffer, (uint)buffer.Length, 0))
            {
                return null;
            }

            var end = Array.IndexOf(buffer, '\0');
            return end <= 0 ? null : new string(buffer, 0, end);
        }
        finally
        {
            Marshal.FreeHGlobal(copy);
        }
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SHGetPathFromIDListEx(IntPtr pidl, [Out] char[] path, uint length, int options);
}
