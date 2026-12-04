using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace FolderLatch.Core;

/// <summary>
/// Directory junctions (mount-point reparse points, like <c>mklink /J</c>). Creating, reading and removing one needs
/// no admin rights. <see cref="Remove"/> removes the link only, never the target's contents.
/// </summary>
public static partial class Junction
{
    private const uint MountPointTag = 0xA0000003;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint FsctlGetReparsePoint = 0x000900A8;
    private const string NtPrefix = @"\??\";

    /// <summary>Creates a new junction at <paramref name="link"/> pointing to <paramref name="target"/>.</summary>
    /// <exception cref="IOException">Something already exists at <paramref name="link"/>, or the junction could not be written.</exception>
    public static void Create(string link, string target)
    {
        link = Path.GetFullPath(link);
        target = Path.GetFullPath(target).TrimEnd('\\');
        if (!CreateDirectoryW(FileIds.LongPath(link), IntPtr.Zero))
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"Could not create the junction {link}: {new Win32Exception(error).Message}", error);
        }

        try
        {
            using var handle = FileIds.CreateFileW(FileIds.LongPath(link), GenericWrite, 0, IntPtr.Zero, OpenExisting,
                FileFlagBackupSemantics | FileFlagOpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                throw FileIds.LastError("Could not open the new junction " + link);
            }

            var buffer = BuildMountPoint(target);
            if (!DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length, null, 0, out _, IntPtr.Zero))
            {
                throw FileIds.LastError("Could not write the junction " + link);
            }
        }
        catch (Win32Exception ex)
        {
            RemoveDirectoryW(FileIds.LongPath(link)); // the empty folder we just made
            throw new IOException(ex.Message, ex);
        }
    }

    /// <summary>The target of the junction at <paramref name="path"/>, or null if nothing or not a junction is there.</summary>
    public static string? GetTarget(string path)
    {
        path = Path.GetFullPath(path);
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path); // does not follow reparse points
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        if (!attributes.HasFlag(FileAttributes.ReparsePoint) || !attributes.HasFlag(FileAttributes.Directory))
        {
            return null;
        }

        using var handle = FileIds.OpenForMetadata(path, noFollow: true);
        var buffer = new byte[16 * 1024];
        if (!DeviceIoControl(handle, FsctlGetReparsePoint, null, 0, buffer, buffer.Length, out _, IntPtr.Zero))
        {
            throw FileIds.LastError("Could not read the junction " + path);
        }

        if (BitConverter.ToUInt32(buffer, 0) != MountPointTag)
        {
            return null; // a symbolic link or another kind of reparse point
        }

        int offset = BitConverter.ToUInt16(buffer, 8), length = BitConverter.ToUInt16(buffer, 10);
        var target = Encoding.Unicode.GetString(buffer, 16 + offset, length);
        return target.StartsWith(NtPrefix, StringComparison.Ordinal) ? target[NtPrefix.Length..] : target;
    }

    /// <summary>True if the junction at <paramref name="link"/> points to <paramref name="target"/>.</summary>
    public static bool PointsTo(string link, string target) =>
        GetTarget(link) is { } actual && SamePath(actual, target);

    /// <summary>Removes the junction itself (the link only). Throws if <paramref name="link"/> is not a junction.</summary>
    public static void Remove(string link) => Remove(link, expectedTarget: null);

    /// <summary>
    /// Removes the junction itself (the link only), but only if it still points to <paramref name="expectedTarget"/>
    /// (checked right before removing; null: any junction). Throws if it is not a junction or points elsewhere.
    /// </summary>
    public static void Remove(string link, string? expectedTarget)
    {
        link = Path.GetFullPath(link);
        if (GetTarget(link) is not { } target)
        {
            throw new IOException("Not a junction: " + link);
        }

        if (expectedTarget is not null && !SamePath(target, expectedTarget))
        {
            throw new IOException("Not FolderLatch's junction (it points elsewhere): " + link);
        }

        if (!RemoveDirectoryW(FileIds.LongPath(link)))
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"Could not remove the junction {link}: {new Win32Exception(error).Message}", error);
        }
    }

    /// <summary>Case-insensitive comparison of two full paths, ignoring a trailing separator.</summary>
    internal static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>REPARSE_DATA_BUFFER for a mount point: substitute name \??\target, print name target.</summary>
    private static byte[] BuildMountPoint(string target)
    {
        var substitute = Encoding.Unicode.GetBytes(NtPrefix + target);
        var print = Encoding.Unicode.GetBytes(target);
        var pathBuffer = substitute.Length + 2 + print.Length + 2;
        var dataLength = 8 + pathBuffer;
        var buffer = new byte[8 + dataLength];
        BitConverter.GetBytes(MountPointTag).CopyTo(buffer, 0);
        BitConverter.GetBytes((ushort)dataLength).CopyTo(buffer, 4);
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8);
        BitConverter.GetBytes((ushort)substitute.Length).CopyTo(buffer, 10);
        BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(buffer, 12);
        BitConverter.GetBytes((ushort)print.Length).CopyTo(buffer, 14);
        substitute.CopyTo(buffer, 16);
        print.CopyTo(buffer, 16 + substitute.Length + 2);
        return buffer;
    }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateDirectoryW(string path, IntPtr security);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveDirectoryW(string path);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle handle, uint code, byte[]? inBuffer,
        int inSize, [Out] byte[]? outBuffer, int outSize, out int returned, IntPtr overlapped);
}
