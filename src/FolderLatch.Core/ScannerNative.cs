using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FolderLatch.Core;

/// <summary>
/// Win32 calls used by <see cref="ShortcutScanner"/>: metadata-only opens (by path or by NTFS object ID), file identity,
/// final paths and volume GUID paths. Nothing here reads file data or writes anything.
/// </summary>
internal static class ScannerNative
{
    private const uint FileReadAttributes = 0x80;
    private const uint ShareAll = 7; // read | write | delete
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000; // needed to open folders
    private const int FileAttributeTagInfoClass = 9;
    private const int FileIdInfoClass = 18;
    private const uint FileAttributeDirectory = 0x10;

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct FileIdDescriptor
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public int Type; // 1 = ObjectIdType
        [FieldOffset(8)] public Guid ObjectId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public ulong Low;
        public ulong High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenFileById(SafeFileHandle volumeHint, ref FileIdDescriptor id, uint access,
        uint share, IntPtr security, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, char[] buffer, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FileIdInfo info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FileAttributeTagInfo info,
        uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder volumePath, uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, uint length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveTypeW(string rootPath);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHGetPathFromIDListEx(IntPtr pidl, char[] path, uint length, int options);

    /// <summary>Opens a file or folder for attributes only (follows junctions). Null if it can't be opened.</summary>
    public static SafeFileHandle? OpenForAttributes(string path)
    {
        var handle = CreateFileW(path, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    /// <summary>Opens a file or folder by NTFS object ID on the volume of <paramref name="volumeHint"/>. Null if not found.</summary>
    public static SafeFileHandle? OpenByObjectId(SafeFileHandle volumeHint, Guid objectId)
    {
        var descriptor = new FileIdDescriptor { Size = 24, Type = 1, ObjectId = objectId };
        var handle = OpenFileById(volumeHint, ref descriptor, FileReadAttributes, ShareAll, IntPtr.Zero, FileFlagBackupSemantics);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    /// <summary>Drive-letter (or mount-folder) path of an open handle, without the \\?\ prefix. Null on failure.</summary>
    public static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[512];
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        if (length >= buffer.Length)
        {
            buffer = new char[length + 1];
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
        }

        if (length == 0 || length >= buffer.Length)
        {
            return null;
        }

        var path = new string(buffer, 0, (int)length);
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            return @"\\" + path[8..];
        }

        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    /// <summary>The 128-bit NTFS file ID (FILE_ID_INFO) and the volume serial of an open handle.</summary>
    public static (UInt128 FileId, ulong VolumeSerial)? GetFileId(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, FileIdInfoClass, out FileIdInfo info, (uint)Marshal.SizeOf<FileIdInfo>()))
        {
            return null;
        }

        return (new UInt128(info.High, info.Low), info.VolumeSerialNumber);
    }

    public static bool? IsDirectory(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out FileAttributeTagInfo info,
                (uint)Marshal.SizeOf<FileAttributeTagInfo>()))
        {
            return null;
        }

        return (info.FileAttributes & FileAttributeDirectory) != 0;
    }

    /// <summary>Mount point of the volume holding <paramref name="path"/>, e.g. <c>H:\</c>. Null on failure.</summary>
    public static string? VolumeMountPoint(string path)
    {
        var mount = new StringBuilder(1024);
        return GetVolumePathNameW(path, mount, (uint)mount.Capacity) ? mount.ToString() : null;
    }

    /// <summary>Volume GUID path (<c>\\?\Volume{guid}\</c>) of a mount point. Null on failure.</summary>
    public static string? VolumeGuidPath(string mountPoint)
    {
        var name = new StringBuilder(64);
        return GetVolumeNameForVolumeMountPointW(mountPoint, name, (uint)name.Capacity) ? name.ToString() : null;
    }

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
        var type = GetDriveTypeW(path[..3]);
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
}
