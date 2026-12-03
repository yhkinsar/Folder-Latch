using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using FolderLatch.Core;

namespace LockScale;

/// <summary>
/// PROTOTYPE of the "junction swap" lock. Not product code.
///
/// Adopt (once):  move &lt;parent&gt;\Name to &lt;parent&gt;\.latch-store\&lt;random id&gt; (a same-volume rename, instant),
///                then create a junction &lt;parent&gt;\Name -> that folder. The store is Hidden+System and denies
///                Everyone "List folder" on itself only (no inheritance), so its contents can't be listed.
/// Lock:          remove the junction (the path Name disappears) and deny "List folder" on the id folder itself.
/// Unlock:        remove that deny, recreate the junction.
/// Lock and unlock write one small ACL with SetFileSecurity, which, unlike SetNamedSecurityInfo/SetSecurityInfo
/// (what .NET's SetAccessControl uses), does NOT walk the children.
/// </summary>
internal static class JunctionLatch
{
    public const string StoreName = ".latch-store";

    public static string StoreOf(string folder) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, StoreName);

    /// <summary>Moves the folder into the store and leaves a junction at its old path. Returns the real path.</summary>
    public static string Adopt(string folder)
    {
        folder = Path.GetFullPath(folder);
        var store = StoreOf(folder);
        if (!Directory.Exists(store))
        {
            var di = Directory.CreateDirectory(store);
            di.Attributes |= FileAttributes.Hidden | FileAttributes.System;
            SetDenyList(store, deny: true);
        }

        var real = Path.Combine(store, Guid.NewGuid().ToString("N"));
        Directory.Move(folder, real); // same volume: a rename; fails (not copies) across volumes
        CreateJunction(folder, real);
        return real;
    }

    public static void Lock(string folder, string real)
    {
        if (IsJunction(folder))
        {
            Native.RemoveDirectoryOrThrow(folder); // removes the link only, never the target's contents
        }

        SetDenyList(real, deny: true);
    }

    public static void Unlock(string folder, string real)
    {
        SetDenyList(real, deny: false);
        if (!Directory.Exists(folder))
        {
            CreateJunction(folder, real);
        }
    }

    /// <summary>Undo the adoption: junction removed, data moved back to its original path.</summary>
    public static void Release(string folder, string real)
    {
        Unlock(folder, real);
        Native.RemoveDirectoryOrThrow(folder);
        Directory.Move(real, folder);
    }

    public static bool IsJunction(string path)
    {
        var fi = new DirectoryInfo(path);
        return fi.Exists && fi.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    /// <summary>Adds or removes an explicit, NON-inherited Deny "List folder" for Everyone, without propagation.</summary>
    public static void SetDenyList(string dir, bool deny)
    {
        var sec = new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access);
        var rule = new FileSystemAccessRule(Latch.Everyone, FileSystemRights.ReadData,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
        if (deny)
        {
            sec.AddAccessRule(rule);
        }
        else
        {
            sec.RemoveAccessRuleSpecific(rule);
        }

        var sd = sec.GetSecurityDescriptorBinaryForm();
        if (!Native.SetFileSecurityW(dir, Native.DACL_SECURITY_INFORMATION, sd))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetFileSecurity " + dir);
        }
    }

    /// <summary>Same ACE change written the way .NET does it (SetNamedSecurityInfo) — for comparison only.</summary>
    public static void SetDenyListNamed(string dir, bool deny)
    {
        var di = new DirectoryInfo(dir);
        var sec = di.GetAccessControl(AccessControlSections.Access);
        var rule = new FileSystemAccessRule(Latch.Everyone, FileSystemRights.ReadData,
            InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
        if (deny)
        {
            sec.AddAccessRule(rule);
        }
        else
        {
            sec.RemoveAccessRuleSpecific(rule);
        }

        di.SetAccessControl(sec);
    }

    /// <summary>Creates a junction (mount-point reparse point) like mklink /J. No admin rights needed.</summary>
    public static void CreateJunction(string link, string target)
    {
        Directory.CreateDirectory(link);
        var subst = @"\??\" + Path.GetFullPath(target);
        var print = Path.GetFullPath(target);
        var substBytes = Encoding.Unicode.GetBytes(subst);
        var printBytes = Encoding.Unicode.GetBytes(print);

        // REPARSE_DATA_BUFFER (MountPointReparseBuffer)
        var pathBuf = new byte[substBytes.Length + 2 + printBytes.Length + 2];
        Buffer.BlockCopy(substBytes, 0, pathBuf, 0, substBytes.Length);
        Buffer.BlockCopy(printBytes, 0, pathBuf, substBytes.Length + 2, printBytes.Length);
        var dataLen = 8 + pathBuf.Length;
        var buf = new byte[8 + dataLen];
        BitConverter.GetBytes(0xA0000003u).CopyTo(buf, 0);       // IO_REPARSE_TAG_MOUNT_POINT
        BitConverter.GetBytes((ushort)dataLen).CopyTo(buf, 4);    // ReparseDataLength
        BitConverter.GetBytes((ushort)0).CopyTo(buf, 8);          // SubstituteNameOffset
        BitConverter.GetBytes((ushort)substBytes.Length).CopyTo(buf, 10);
        BitConverter.GetBytes((ushort)(substBytes.Length + 2)).CopyTo(buf, 12); // PrintNameOffset
        BitConverter.GetBytes((ushort)printBytes.Length).CopyTo(buf, 14);
        Buffer.BlockCopy(pathBuf, 0, buf, 16, pathBuf.Length);

        using var h = Native.CreateFileW(link, Native.GENERIC_WRITE, 0, IntPtr.Zero, Native.OPEN_EXISTING,
            Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (h.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            Directory.Delete(link);
            throw new Win32Exception(err, "open junction dir " + link);
        }

        if (!Native.DeviceIoControl(h, Native.FSCTL_SET_REPARSE_POINT, buf, buf.Length, null, 0, out _, IntPtr.Zero))
        {
            var err = Marshal.GetLastWin32Error();
            h.Dispose();
            Directory.Delete(link);
            throw new Win32Exception(err, "FSCTL_SET_REPARSE_POINT " + link);
        }
    }
}
