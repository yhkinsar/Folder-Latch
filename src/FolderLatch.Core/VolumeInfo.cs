using System.Runtime.InteropServices;

namespace FolderLatch.Core;

/// <summary>Volume checks for adoption: local fixed/removable NTFS drive, not inside a cloud-filter sync root.</summary>
internal static partial class VolumeInfo
{
    private const uint DriveRemovable = 2;
    private const uint DriveFixed = 3;

    /// <summary>True if the volume holding <paramref name="path"/> is a local fixed or removable NTFS volume.</summary>
    public static bool IsLocalNtfs(string path)
    {
        var volume = FileIds.GetVolumeGuidPath(path);
        var type = GetDriveTypeW(volume);
        if (type is not (DriveFixed or DriveRemovable))
        {
            return false;
        }

        var fileSystem = new char[64];
        if (!GetVolumeInformationW(volume, null, 0, out _, out _, out _, fileSystem, (uint)fileSystem.Length))
        {
            return false;
        }

        return new string(fileSystem, 0, Array.IndexOf(fileSystem, '\0')) == "NTFS";
    }

    /// <summary>True if <paramref name="path"/> is inside a cloud-filter sync root (OneDrive and other cloud-file providers).</summary>
    public static bool IsInCloudSyncRoot(string path)
    {
        try
        {
            var info = new byte[64];
            return CfGetSyncRootInfoByPath(FileIds.LongPath(path), 0 /* CF_SYNC_ROOT_INFO_BASIC */, info, (uint)info.Length, out _) >= 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false; // no cloud filter API on this Windows: nothing can be a sync root
        }
    }

    /// <summary>GetDriveType of a root (<c>X:\</c> or a volume GUID path): 0 unknown, 1 no root, 2 removable, 3 fixed, 4 remote, ...</summary>
    internal static uint DriveType(string root) => GetDriveTypeW(root);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveTypeW(string root);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationW(string root, [Out] char[]? name, uint nameLength, out uint serial,
        out uint maxComponent, out uint flags, [Out] char[] fileSystem, uint fileSystemLength);

    [LibraryImport("cldapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CfGetSyncRootInfoByPath(string path, int infoClass, [Out] byte[] info, uint length, out uint returned);
}
