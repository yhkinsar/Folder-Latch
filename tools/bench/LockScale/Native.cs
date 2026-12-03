using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LockScale;

internal static partial class Native
{
    public const uint DACL_SECURITY_INFORMATION = 0x4;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    public const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    public const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
    public const uint IOCTL_DISK_PERFORMANCE = 0x00070020;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetFileSecurityW(string lpFileName, uint securityInformation, byte[] pSecurityDescriptor);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition,
        uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? inBuf, int inSize, byte[]? outBuf,
        int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool RemoveDirectoryW(string path);

    public static void RemoveDirectoryOrThrow(string path)
    {
        if (!RemoveDirectoryW(path))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "RemoveDirectory " + path);
        }
    }

    /// <summary>Cumulative volume I/O counters (IOCTL_DISK_PERFORMANCE). Null if the volume doesn't report them.</summary>
    public static DiskCounters? ReadDisk(char driveLetter)
    {
        using var h = CreateFileW($@"\\.\{driveLetter}:", 0, 3, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            return null;
        }

        var buf = new byte[88];
        if (!DeviceIoControl(h, IOCTL_DISK_PERFORMANCE, null, 0, buf, buf.Length, out _, IntPtr.Zero))
        {
            return null;
        }

        return new DiskCounters(BitConverter.ToInt64(buf, 0), BitConverter.ToInt64(buf, 8),
            BitConverter.ToUInt32(buf, 40), BitConverter.ToUInt32(buf, 44));
    }
}

internal readonly record struct DiskCounters(long BytesRead, long BytesWritten, uint Reads, uint Writes)
{
    public static DiskCounters operator -(DiskCounters a, DiskCounters b) =>
        new(a.BytesRead - b.BytesRead, a.BytesWritten - b.BytesWritten, a.Reads - b.Reads, a.Writes - b.Writes);
}
