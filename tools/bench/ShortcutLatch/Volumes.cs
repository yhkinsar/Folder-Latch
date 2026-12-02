using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace ShortcutLatch;

/// <summary>Volume identity by volume GUID path (\?\Volume{guid}\). The volume serial is not usable: H: reports 0.</summary>
internal static class Volumes
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder volumePath, uint len);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, uint len);

    /// <summary>Volume GUID path of the volume holding <paramref name="path"/>. Throws if the path's volume does not exist.</summary>
    public static string GuidPath(string path)
    {
        Guard.ThrowIfForbidden(path);
        var mount = new StringBuilder(1024);
        if (!GetVolumePathNameW(Path.GetFullPath(path), mount, (uint)mount.Capacity))
        {
            throw Native.LastError("GetVolumePathName " + path);
        }

        var vol = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPointW(mount.ToString(), vol, (uint)vol.Capacity))
        {
            throw Native.LastError("GetVolumeNameForVolumeMountPoint " + mount);
        }

        return vol.ToString();
    }

    public static string? TryGuidPath(string path)
    {
        try
        {
            return GuidPath(path);
        }
        catch (Win32Exception)
        {
            return null;
        }
    }
}
