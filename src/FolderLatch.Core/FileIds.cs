using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FolderLatch.Core;

/// <summary>
/// NTFS file identity and one-object security, through small P/Invoke wrappers:
/// the 128-bit file ID (FILE_ID_INFO), the volume GUID path (\\?\Volume{guid}\), opening by file ID
/// (OpenFileById, ExtendedFileIdType), the final path of a handle, and reading/writing the DACL of exactly one
/// file or folder (GetKernelObjectSecurity / SetKernelObjectSecurity, GetFileSecurity / SetFileSecurity).
/// Nothing here walks a tree. Never use .NET SetAccessControl for v2 ACEs: it calls SetNamedSecurityInfo, which
/// propagates through the whole tree (docs/BENCHMARKS.md section 7).
/// The volume serial is NOT an identity: some volumes report 0 (docs/BENCHMARKS.md section 8).
/// </summary>
public static partial class FileIds
{
    internal const uint FileReadAttributes = 0x80;
    internal const uint ReadControl = 0x20000;
    internal const uint WriteDac = 0x40000;
    internal const int AccessDenied = 5;
    private const uint ShareAll = 7; // read | write | delete
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint DaclSecurityInformation = 0x4;
    private const int FileIdInfoClass = 18;
    private const int FileAttributeTagInfoClass = 9;
    private const int ObjectIdType = 1;
    private const int ExtendedFileIdType = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public ulong Low;
        public ulong High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ATTRIBUTE_TAG_INFO
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct FILE_ID_DESCRIPTOR
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public int Type;
        [FieldOffset(8)] public ulong Low;
        [FieldOffset(16)] public ulong High;
    }

    /// <summary>Opens a file or folder for metadata or ACL work (never its data). Follows junctions unless <paramref name="noFollow"/>.</summary>
    /// <param name="path">Full path.</param>
    /// <param name="writeDac">Also ask for READ_CONTROL | WRITE_DAC.</param>
    /// <param name="noFollow">Open a reparse point itself, not its target.</param>
    public static SafeFileHandle OpenForMetadata(string path, bool writeDac = false, bool noFollow = false)
    {
        var access = FileReadAttributes | ReadControl | (writeDac ? WriteDac : 0);
        var flags = FileFlagBackupSemantics | (noFollow ? FileFlagOpenReparsePoint : 0);
        var handle = CreateFileW(LongPath(path), access, ShareAll, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw LastError("Could not open " + path);
        }

        return handle;
    }

    /// <summary>Opens a file or folder by its 128-bit file ID on the volume of <paramref name="volumeHint"/>.</summary>
    /// <exception cref="Win32Exception">Not found (error 2, 3, 87 or 1006 when the ID no longer exists) or not allowed.</exception>
    public static SafeFileHandle OpenById(SafeFileHandle volumeHint, UInt128 fileId, bool writeDac = false) =>
        OpenById(volumeHint, fileId, FileReadAttributes | ReadControl | (writeDac ? WriteDac : 0), FileFlagBackupSemantics);

    /// <summary>Opens by file ID with exactly <paramref name="access"/> and <paramref name="flags"/> (CreateFile flags).</summary>
    /// <exception cref="Win32Exception">Not found (see <see cref="IsNotFound"/>) or not allowed.</exception>
    internal static SafeFileHandle OpenById(SafeFileHandle volumeHint, UInt128 fileId, uint access, uint flags)
    {
        ArgumentNullException.ThrowIfNull(volumeHint);
        var descriptor = new FILE_ID_DESCRIPTOR
        {
            Size = 24,
            Type = ExtendedFileIdType,
            Low = (ulong)fileId,
            High = (ulong)(fileId >> 64),
        };
        var handle = OpenFileById(volumeHint, ref descriptor, access, ShareAll, IntPtr.Zero, flags);
        if (handle.IsInvalid)
        {
            throw LastError($"Could not open file ID {fileId:x32}");
        }

        return handle;
    }

    /// <summary>
    /// Opens a file or folder for attributes only by its NTFS object ID (distributed link tracking) on the volume of
    /// <paramref name="volumeHint"/>. Null if not found.
    /// </summary>
    internal static SafeFileHandle? TryOpenByObjectId(SafeFileHandle volumeHint, Guid objectId)
    {
        Span<byte> bytes = stackalloc byte[16];
        objectId.TryWriteBytes(bytes);
        var descriptor = new FILE_ID_DESCRIPTOR
        {
            Size = 24,
            Type = ObjectIdType,
            Low = BitConverter.ToUInt64(bytes[..8]),
            High = BitConverter.ToUInt64(bytes[8..]),
        };
        return Valid(OpenFileById(volumeHint, ref descriptor, FileReadAttributes, ShareAll, IntPtr.Zero, FileFlagBackupSemantics));
    }

    /// <summary>
    /// Opens a file or folder for attributes only (follows junctions); null if it can't be opened. Long paths get the
    /// \\?\ prefix (a link target in a deep folder, or mapped to the longer store path, is still found).
    /// </summary>
    internal static SafeFileHandle? TryOpenForAttributes(string path)
    {
        string full;
        try
        {
            full = LongPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null; // a path stored in a link that is not a valid path
        }

        return Valid(CreateFileW(full, FileReadAttributes, ShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero));
    }

    private static SafeFileHandle? Valid(SafeFileHandle handle)
    {
        if (!handle.IsInvalid)
        {
            return handle;
        }

        handle.Dispose();
        return null;
    }

    private const uint InvalidFileAttributes = uint.MaxValue;
    private const int FirstSecurityBuffer = 512;

    /// <summary>
    /// The attributes of <paramref name="path"/> (a reparse point itself, not its target), or null when nothing is there
    /// (error 2 or 3), without the first-chance exception <see cref="File.GetAttributes(string)"/> throws then. Any other
    /// error is left to <see cref="File.GetAttributes(string)"/> (same exceptions as before).
    /// </summary>
    internal static FileAttributes? GetAttributesOrNull(string path)
    {
        var attributes = GetFileAttributesW(LongPath(path));
        if (attributes != InvalidFileAttributes)
        {
            return (FileAttributes)attributes;
        }

        return Marshal.GetLastPInvokeError() is 2 or 3 ? null : File.GetAttributes(path);
    }

    /// <summary>
    /// Every name (hard link) of the file at <paramref name="path"/>, as full paths on the same drive (FindFirstFileNameW /
    /// FindNextFileNameW; the names come volume-relative and get <paramref name="path"/>'s drive root).
    /// </summary>
    /// <exception cref="Win32Exception">The names could not be read (2.0.2: never silently "no name", so a caller that
    /// removes a deny counts it as an error and keeps its record for the next attempt).</exception>
    internal static IReadOnlyList<string> GetHardLinkNames(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
        {
            throw new Win32Exception(87, "Not a full path: " + path); // ERROR_INVALID_PARAMETER
        }

        var names = new List<string>();
        var buffer = new char[1024];
        var length = (uint)buffer.Length;
        var find = FindFirstFileNameW(LongPath(path), 0, ref length, buffer);
        if (find == InvalidHandle && Marshal.GetLastPInvokeError() == MoreData)
        {
            buffer = new char[length + 1];
            length = (uint)buffer.Length;
            find = FindFirstFileNameW(LongPath(path), 0, ref length, buffer);
        }

        if (find == InvalidHandle)
        {
            throw LastError("Could not read the names of " + path);
        }

        try
        {
            while (true)
            {
                var name = new string(buffer, 0, (int)Math.Min(length, (uint)buffer.Length)).TrimEnd('\0');
                names.Add(Path.Combine(root, name.TrimStart('\\')));
                length = (uint)buffer.Length;
                if (FindNextFileNameW(find, ref length, buffer))
                {
                    continue;
                }

                var error = Marshal.GetLastPInvokeError();
                if (error == MoreData)
                {
                    buffer = new char[length + 1];
                    length = (uint)buffer.Length;
                    if (FindNextFileNameW(find, ref length, buffer))
                    {
                        continue;
                    }

                    error = Marshal.GetLastPInvokeError();
                }

                if (error == HandleEof)
                {
                    break;
                }

                throw new Win32Exception(error, "Could not read the names of " + path);
            }
        }
        finally
        {
            FindClose(find);
        }

        return names;
    }

    private const int MoreData = 234; // ERROR_MORE_DATA
    private const int HandleEof = 38; // ERROR_HANDLE_EOF

    /// <summary>True if nothing is at <paramref name="path"/> (error 2 or 3); false if something is, or on any other error.</summary>
    internal static bool IsMissing(string path) =>
        GetFileAttributesW(LongPath(path)) == InvalidFileAttributes && Marshal.GetLastPInvokeError() is 2 or 3;

    /// <summary>True for the Win32 errors OpenFileById gives when the ID no longer names a file.</summary>
    public static bool IsNotFound(Win32Exception ex) => ex.NativeErrorCode is 2 or 3 or 87 or 1006;

    /// <summary>The 128-bit NTFS file ID (FILE_ID_INFO). Survives renames and moves on the same volume.</summary>
    public static UInt128 GetFileId(SafeFileHandle handle) =>
        TryGetFileId(handle) is { } id ? id.FileId : throw LastError("Could not read the file ID");

    /// <summary>The file ID and the volume serial of an open handle, or null (last error set) on failure.</summary>
    internal static (UInt128 FileId, ulong VolumeSerial)? TryGetFileId(SafeFileHandle handle) =>
        GetFileInformationByHandleEx(handle, FileIdInfoClass, out FILE_ID_INFO info, (uint)Marshal.SizeOf<FILE_ID_INFO>())
            ? (new UInt128(info.High, info.Low), info.VolumeSerialNumber)
            : null;

    public static bool IsDirectory(SafeFileHandle handle) =>
        TryIsDirectory(handle) ?? throw LastError("Could not read the file attributes");

    /// <summary>The attributes of an open handle (a reparse point itself when opened with no-follow), or null (last error set).</summary>
    internal static FileAttributes? TryGetAttributes(SafeFileHandle handle) =>
        GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out FILE_ATTRIBUTE_TAG_INFO info, 8)
            ? (FileAttributes)info.FileAttributes
            : null;

    /// <summary>Whether an open handle is a folder, or null (last error set) on failure.</summary>
    internal static bool? TryIsDirectory(SafeFileHandle handle) =>
        GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out FILE_ATTRIBUTE_TAG_INFO info, 8)
            ? (info.FileAttributes & (uint)FileAttributes.Directory) != 0
            : null;

    /// <summary>The path of an open handle (GetFinalPathNameByHandle), without the \\?\ prefix.</summary>
    public static string GetFinalPath(SafeFileHandle handle) =>
        TryGetFinalPath(handle) ?? throw LastError("Could not read the final path");

    /// <summary>The path of an open handle without the \\?\ prefix, or null (last error set) on failure.</summary>
    internal static string? TryGetFinalPath(SafeFileHandle handle)
    {
        var buffer = System.Buffers.ArrayPool<char>.Shared.Rent(512); // called per target and per link: no new buffer each time
        string path;
        try
        {
            var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length >= buffer.Length)
            {
                System.Buffers.ArrayPool<char>.Shared.Return(buffer);
                buffer = System.Buffers.ArrayPool<char>.Shared.Rent((int)length + 1);
                length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            }

            if (length == 0 || length >= buffer.Length)
            {
                return null;
            }

            path = new string(buffer, 0, (int)length);
        }
        finally
        {
            System.Buffers.ArrayPool<char>.Shared.Return(buffer);
        }

        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            return @"\\" + path[8..];
        }

        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    /// <summary>
    /// The volume GUID path (<c>\\?\Volume{guid}\</c>) of the volume that holds <paramref name="path"/>
    /// (GetVolumePathName + GetVolumeNameForVolumeMountPoint). This, not the serial, identifies a volume.
    /// </summary>
    public static string GetVolumeGuidPath(string path)
    {
        var mountPoint = TryGetVolumeMountPoint(path) ?? throw LastError("Could not find the volume of " + path);
        return TryGetVolumeGuidPathOfMountPoint(mountPoint) ?? throw LastError("Could not read the volume name of " + mountPoint);
    }

    /// <summary>Mount point of the volume holding <paramref name="path"/>, e.g. <c>H:\</c>; null (last error set) on failure.</summary>
    internal static string? TryGetVolumeMountPoint(string path)
    {
        var mount = new char[1024];
        if (!GetVolumePathNameW(LongPath(path), mount, (uint)mount.Length))
        {
            return null;
        }

        var mountPoint = new string(mount, 0, Array.IndexOf(mount, '\0'));
        return mountPoint.StartsWith(@"\\?\", StringComparison.Ordinal) && !mountPoint.StartsWith(@"\\?\Volume", StringComparison.OrdinalIgnoreCase)
            ? mountPoint[4..]
            : mountPoint;
    }

    /// <summary>Volume GUID path (<c>\\?\Volume{guid}\</c>) of a mount point; null (last error set) on failure.</summary>
    internal static string? TryGetVolumeGuidPathOfMountPoint(string mountPoint)
    {
        var volume = new char[64];
        return GetVolumeNameForVolumeMountPointW(mountPoint, volume, (uint)volume.Length)
            ? new string(volume, 0, Array.IndexOf(volume, '\0'))
            : null;
    }

    /// <summary>The security descriptor (DACL part) of one open file or folder.</summary>
    public static byte[] GetSecurity(SafeFileHandle handle)
    {
        // Most DACLs fit in 512 bytes: one call instead of a size query plus the call (the buffer may be longer than the
        // descriptor; readers parse it from its own offsets).
        var first = new byte[FirstSecurityBuffer];
        if (GetKernelObjectSecurity(handle, DaclSecurityInformation, first, (uint)first.Length, out var needed))
        {
            return first;
        }

        if (needed <= first.Length)
        {
            throw LastError("Could not read the permissions");
        }

        var descriptor = new byte[needed];
        if (!GetKernelObjectSecurity(handle, DaclSecurityInformation, descriptor, needed, out _))
        {
            throw LastError("Could not read the permissions");
        }

        return descriptor;
    }

    /// <summary>Writes the DACL of exactly this one object (no propagation to children).</summary>
    public static void SetSecurity(SafeFileHandle handle, byte[] descriptor)
    {
        if (!SetKernelObjectSecurity(handle, DaclSecurityInformation, descriptor))
        {
            throw LastError("Could not write the permissions");
        }
    }

    /// <summary>The security descriptor (DACL part) of one file or folder, by path (GetFileSecurity; follows junctions).</summary>
    public static byte[] GetSecurity(string path)
    {
        var longPath = LongPath(path);
        var first = new byte[FirstSecurityBuffer];
        if (GetFileSecurityW(longPath, DaclSecurityInformation, first, (uint)first.Length, out var needed))
        {
            return first;
        }

        if (needed <= first.Length)
        {
            throw LastError("Could not read the permissions of " + path);
        }

        var descriptor = new byte[needed];
        if (!GetFileSecurityW(longPath, DaclSecurityInformation, descriptor, needed, out _))
        {
            throw LastError("Could not read the permissions of " + path);
        }

        return descriptor;
    }

    /// <summary>Writes the DACL of exactly this one file or folder with SetFileSecurity (no propagation to children).</summary>
    public static void SetSecurity(string path, byte[] descriptor)
    {
        if (!SetFileSecurityW(LongPath(path), DaclSecurityInformation, descriptor))
        {
            throw LastError("Could not write the permissions of " + path);
        }
    }

    /// <summary>Full path with the \\?\ prefix when it is long, so native calls accept it.</summary>
    internal static string LongPath(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length < 240 || full.StartsWith(@"\\", StringComparison.Ordinal) ? full : @"\\?\" + full;
    }

    internal static Win32Exception LastError(string message)
    {
        var error = Marshal.GetLastPInvokeError();
        return new Win32Exception(error, $"{message} ({new Win32Exception(error).Message})");
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition,
        uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFileAttributesW(string path);

    private static readonly IntPtr InvalidHandle = new(-1);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindFirstFileNameW(string fileName, uint flags, ref uint length, [Out] char[] linkName);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextFileNameW(IntPtr find, ref uint length, [Out] char[] linkName);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(IntPtr find);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle OpenFileById(SafeFileHandle hint, ref FILE_ID_DESCRIPTOR id, uint access, uint share,
        IntPtr security, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FILE_ID_INFO info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FILE_ATTRIBUTE_TAG_INFO info, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] buffer, uint length, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumePathNameW(string path, [Out] char[] volumePath, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] volumeName, uint length);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetKernelObjectSecurity(SafeFileHandle handle, uint info, [Out] byte[]? descriptor, uint length, out uint needed);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKernelObjectSecurity(SafeFileHandle handle, uint info, byte[] descriptor);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileSecurityW(string path, uint info, [Out] byte[]? descriptor, uint length, out uint needed);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileSecurityW(string path, uint info, byte[] descriptor);
}
