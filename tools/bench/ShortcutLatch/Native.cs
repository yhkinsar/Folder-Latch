using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ShortcutLatch;

/// <summary>NTFS file identity: volume serial + 128-bit file ID (FILE_ID_INFO). Survives renames and moves on the volume.</summary>
internal readonly record struct FileId(ulong Serial, ulong Lo, ulong Hi)
{
    public override string ToString() => $"{Serial:X16}:{Hi:X16}{Lo:X16}";

    public static FileId Parse(string s)
    {
        var parts = s.Split(':');
        var id = parts[1];
        return new FileId(Convert.ToUInt64(parts[0], 16), Convert.ToUInt64(id[16..], 16), Convert.ToUInt64(id[..16], 16));
    }
}

internal static class Native
{
    public const uint FILE_READ_ATTRIBUTES = 0x80;
    public const uint READ_CONTROL = 0x20000;
    public const uint WRITE_DAC = 0x40000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint SHARE_ALL = 7;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    public const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    public const uint DACL_SECURITY_INFORMATION = 0x4;
    public const uint FSCTL_SET_REPARSE_POINT = 0x000900A4;
    public const uint FSCTL_GET_REPARSE_POINT = 0x000900A8;
    public const uint FSCTL_GET_OBJECT_ID = 0x0009009C;
    public const uint FSCTL_CREATE_OR_GET_OBJECT_ID = 0x000900C0;
    public const uint IOCTL_DISK_PERFORMANCE = 0x00070020;

    public static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct FILE_ID_DESCRIPTOR
    {
        [FieldOffset(0)] public uint dwSize;
        [FieldOffset(4)] public int Type; // 0 FileIdType, 1 ObjectIdType, 2 ExtendedFileIdType
        [FieldOffset(8)] public Guid ObjectId;
        [FieldOffset(8)] public ulong Lo;
        [FieldOffset(16)] public ulong Hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public ulong Lo;
        public ulong Hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ATTRIBUTE_TAG_INFO
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition,
        uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenFileById(SafeFileHandle hint, ref FILE_ID_DESCRIPTOR id, uint access,
        uint share, IntPtr sa, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, char[] buf, uint cch, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, out FILE_ID_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, out FILE_ATTRIBUTE_TAG_INFO info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? inBuf, int inSize, byte[]? outBuf,
        int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool RemoveDirectoryW(string path);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetFileSecurityW(string name, uint si, byte[] sd);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetFileSecurityW(string name, uint si, byte[]? sd, uint len, out uint needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetKernelObjectSecurity(SafeFileHandle h, uint si, byte[]? sd, uint len, out uint needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetKernelObjectSecurity(SafeFileHandle h, uint si, byte[] sd);

    public static Win32Exception LastError(string what) => new(Marshal.GetLastWin32Error(), what);

    /// <summary>Opens a file or folder by path for metadata/ACL work (never data). Follows junctions unless asked not to.</summary>
    public static SafeFileHandle Open(string path, uint access, bool noFollow = false)
    {
        Guard.ThrowIfForbidden(path);
        var h = CreateFileW(path, access, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | (noFollow ? FILE_FLAG_OPEN_REPARSE_POINT : 0), IntPtr.Zero);
        if (h.IsInvalid)
        {
            throw LastError("open " + path);
        }

        return h;
    }

    public static SafeFileHandle OpenByObjectId(SafeFileHandle hint, Guid objectId, uint access)
    {
        var d = new FILE_ID_DESCRIPTOR { dwSize = 24, Type = 1, ObjectId = objectId };
        var h = OpenFileById(hint, ref d, access, SHARE_ALL, IntPtr.Zero, FILE_FLAG_BACKUP_SEMANTICS);
        if (h.IsInvalid)
        {
            throw LastError("OpenFileById(object id " + objectId + ")");
        }

        return h;
    }

    public static SafeFileHandle OpenByFileId(SafeFileHandle hint, FileId id, uint access)
    {
        var d = new FILE_ID_DESCRIPTOR { dwSize = 24, Type = 2, Lo = id.Lo, Hi = id.Hi };
        var h = OpenFileById(hint, ref d, access, SHARE_ALL, IntPtr.Zero, FILE_FLAG_BACKUP_SEMANTICS);
        if (h.IsInvalid)
        {
            throw LastError("OpenFileById(file id " + id + ")");
        }

        return h;
    }

    /// <summary>Path of an open handle, without the \\?\ prefix.</summary>
    public static string FinalPath(SafeFileHandle h)
    {
        var buf = new char[1024];
        var n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
        if (n > buf.Length)
        {
            buf = new char[n];
            n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
        }

        if (n == 0)
        {
            throw LastError("GetFinalPathNameByHandle");
        }

        var s = new string(buf, 0, (int)n);
        if (s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            return @"\\" + s[8..];
        }

        return s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
    }

    public static FileId GetFileId(SafeFileHandle h)
    {
        if (!GetFileInformationByHandleEx(h, 18 /* FileIdInfo */, out FILE_ID_INFO info, 24))
        {
            throw LastError("FileIdInfo");
        }

        return new FileId(info.VolumeSerialNumber, info.Lo, info.Hi);
    }

    public static bool IsDirectory(SafeFileHandle h)
    {
        if (!GetFileInformationByHandleEx(h, 9 /* FileAttributeTagInfo */, out FILE_ATTRIBUTE_TAG_INFO info, 8))
        {
            throw LastError("FileAttributeTagInfo");
        }

        return (info.FileAttributes & 0x10) != 0;
    }

    /// <summary>FILE_OBJECTID_BUFFER: object ID, birth volume, birth object ID. Null + error code if none / failed.</summary>
    public static (Guid obj, Guid birthVol, Guid birthObj)? GetObjectId(SafeFileHandle h, bool create, out int error)
    {
        var buf = new byte[64];
        error = 0;
        if (!DeviceIoControl(h, create ? FSCTL_CREATE_OR_GET_OBJECT_ID : FSCTL_GET_OBJECT_ID, null, 0, buf, 64, out _, IntPtr.Zero))
        {
            error = Marshal.GetLastWin32Error();
            return null;
        }

        return (new Guid(buf.AsSpan(0, 16)), new Guid(buf.AsSpan(16, 16)), new Guid(buf.AsSpan(32, 16)));
    }

    public static void RemoveDirectoryOrThrow(string path)
    {
        Guard.ThrowIfForbidden(path);
        if (!RemoveDirectoryW(path))
        {
            throw LastError("RemoveDirectory " + path);
        }
    }

    // ---------------- ACLs (one object at a time; nothing here walks a tree) ----------------

    public static byte[] GetDacl(SafeFileHandle h)
    {
        GetKernelObjectSecurity(h, DACL_SECURITY_INFORMATION, null, 0, out var need);
        var sd = new byte[need];
        if (!GetKernelObjectSecurity(h, DACL_SECURITY_INFORMATION, sd, need, out _))
        {
            throw LastError("GetKernelObjectSecurity");
        }

        return sd;
    }

    public static byte[] GetDacl(string path)
    {
        Guard.ThrowIfForbidden(path);
        GetFileSecurityW(path, DACL_SECURITY_INFORMATION, null, 0, out var need);
        if (need == 0)
        {
            throw LastError("GetFileSecurity " + path);
        }

        var sd = new byte[need];
        if (!GetFileSecurityW(path, DACL_SECURITY_INFORMATION, sd, need, out _))
        {
            throw LastError("GetFileSecurity " + path);
        }

        return sd;
    }

    /// <summary>Explicit (non-inherited) Deny Everyone with exactly this mask present?</summary>
    public static bool HasDeny(byte[] sd, int mask) => FindDeny(sd, mask).Count > 0;

    /// <summary>Any explicit Deny Everyone that blocks reading (any FolderLatch-style ACE).</summary>
    public static bool HasAnyReadDeny(byte[] sd)
    {
        var raw = new RawSecurityDescriptor(sd, 0);
        if (raw.DiscretionaryAcl is null)
        {
            return false;
        }

        foreach (var a in raw.DiscretionaryAcl)
        {
            if (a is CommonAce c && c.AceQualifier == AceQualifier.AccessDenied && c.SecurityIdentifier == Everyone
                && (c.AccessMask & 0x1) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static List<int> FindDeny(byte[] sd, int mask)
    {
        var raw = new RawSecurityDescriptor(sd, 0);
        var hits = new List<int>();
        if (raw.DiscretionaryAcl is null)
        {
            return hits;
        }

        for (var i = 0; i < raw.DiscretionaryAcl.Count; i++)
        {
            if (raw.DiscretionaryAcl[i] is CommonAce c && c.AceQualifier == AceQualifier.AccessDenied && !c.IsInherited
                && c.SecurityIdentifier == Everyone && c.AccessMask == mask && c.InheritanceFlags == InheritanceFlags.None)
            {
                hits.Add(i);
            }
        }

        return hits;
    }

    /// <summary>New SD with the ACE added (first) or removed; null when nothing would change.</summary>
    public static byte[]? WithDeny(byte[] sd, int mask, bool add)
    {
        var raw = new RawSecurityDescriptor(sd, 0);
        var hits = FindDeny(sd, mask);
        var acl = raw.DiscretionaryAcl ?? new RawAcl(GenericAcl.AclRevision, 1);
        if (add)
        {
            if (hits.Count > 0)
            {
                return null;
            }

            acl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessDenied, mask, Everyone, false, null));
        }
        else
        {
            if (hits.Count == 0)
            {
                return null;
            }

            for (var i = hits.Count - 1; i >= 0; i--)
            {
                acl.RemoveAce(hits[i]);
            }
        }

        raw.DiscretionaryAcl = acl;
        raw.SetFlags(raw.ControlFlags | ControlFlags.DiscretionaryAclPresent);
        var outSd = new byte[raw.BinaryLength];
        raw.GetBinaryForm(outSd, 0);
        return outSd;
    }

    /// <summary>Adds/removes the deny on an open handle (NtSetSecurityObject, like SetFileSecurity). True if written.</summary>
    public static bool SetDeny(SafeFileHandle h, int mask, bool add)
    {
        var sd = WithDeny(GetDacl(h), mask, add);
        if (sd is null)
        {
            return false;
        }

        if (!SetKernelObjectSecurity(h, DACL_SECURITY_INFORMATION, sd))
        {
            throw LastError("SetKernelObjectSecurity");
        }

        return true;
    }

    /// <summary>Adds/removes the deny on one path with SetFileSecurity (no propagation to children). True if written.</summary>
    public static bool SetDeny(string path, int mask, bool add)
    {
        var sd = WithDeny(GetDacl(path), mask, add);
        if (sd is null)
        {
            return false;
        }

        if (!SetFileSecurityW(path, DACL_SECURITY_INFORMATION, sd))
        {
            throw LastError("SetFileSecurity " + path);
        }

        return true;
    }

    // ---------------- Junctions ----------------

    /// <summary>Creates a junction (mount-point reparse point) like mklink /J. No admin rights needed.</summary>
    public static void CreateJunction(string link, string target)
    {
        Guard.ThrowIfForbidden(link);
        Guard.ThrowIfForbidden(target);
        Directory.CreateDirectory(link);
        var subst = @"\??\" + Path.GetFullPath(target);
        var print = Path.GetFullPath(target);
        var substBytes = Encoding.Unicode.GetBytes(subst);
        var printBytes = Encoding.Unicode.GetBytes(print);
        var pathBuf = new byte[substBytes.Length + 2 + printBytes.Length + 2];
        Buffer.BlockCopy(substBytes, 0, pathBuf, 0, substBytes.Length);
        Buffer.BlockCopy(printBytes, 0, pathBuf, substBytes.Length + 2, printBytes.Length);
        var dataLen = 8 + pathBuf.Length;
        var buf = new byte[8 + dataLen];
        BitConverter.GetBytes(0xA0000003u).CopyTo(buf, 0);
        BitConverter.GetBytes((ushort)dataLen).CopyTo(buf, 4);
        BitConverter.GetBytes((ushort)0).CopyTo(buf, 8);
        BitConverter.GetBytes((ushort)substBytes.Length).CopyTo(buf, 10);
        BitConverter.GetBytes((ushort)(substBytes.Length + 2)).CopyTo(buf, 12);
        BitConverter.GetBytes((ushort)printBytes.Length).CopyTo(buf, 14);
        Buffer.BlockCopy(pathBuf, 0, buf, 16, pathBuf.Length);

        using var h = CreateFileW(link, GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (h.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            Directory.Delete(link);
            throw new Win32Exception(err, "open junction dir " + link);
        }

        if (!DeviceIoControl(h, FSCTL_SET_REPARSE_POINT, buf, buf.Length, null, 0, out _, IntPtr.Zero))
        {
            var err = Marshal.GetLastWin32Error();
            h.Dispose();
            Directory.Delete(link);
            throw new Win32Exception(err, "FSCTL_SET_REPARSE_POINT " + link);
        }
    }

    /// <summary>Target of a junction, or null if the path is not a junction (or doesn't exist).</summary>
    public static string? JunctionTarget(string path)
    {
        Guard.ThrowIfForbidden(path);
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            return null;
        }

        var attrs = File.GetAttributes(path);
        if (!attrs.HasFlag(FileAttributes.ReparsePoint))
        {
            return null;
        }

        using var h = Open(path, FILE_READ_ATTRIBUTES, noFollow: true);
        var buf = new byte[16 * 1024];
        if (!DeviceIoControl(h, FSCTL_GET_REPARSE_POINT, null, 0, buf, buf.Length, out _, IntPtr.Zero))
        {
            throw LastError("FSCTL_GET_REPARSE_POINT " + path);
        }

        if (BitConverter.ToUInt32(buf, 0) != 0xA0000003u)
        {
            return null;
        }

        int off = BitConverter.ToUInt16(buf, 8), len = BitConverter.ToUInt16(buf, 10);
        var s = Encoding.Unicode.GetString(buf, 16 + off, len);
        return s.StartsWith(@"\??\", StringComparison.Ordinal) ? s[4..] : s;
    }

    // ---------------- Disk counters ----------------

    /// <summary>Cumulative volume I/O counters (IOCTL_DISK_PERFORMANCE). Null if the volume doesn't report them.</summary>
    public static DiskCounters? ReadDisk(char driveLetter)
    {
        if (char.ToUpperInvariant(driveLetter) == 'G')
        {
            return null; // never touch G:
        }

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

/// <summary>The one place that decides whether a path may be touched at all. Drive G: is the owner's data: never.</summary>
internal static class Guard
{
    public static bool IsForbidden(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return true;
        }

        var p = path;
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        if (p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        if (p.Length >= 2 && p[1] == ':' && char.ToUpperInvariant(p[0]) == 'G')
        {
            return true;
        }

        // Network paths (UNC, \\?\UNC\, \\localhost\G$ ...) are never opened by this tool.
        return p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("UNC\\", StringComparison.OrdinalIgnoreCase);
    }

    public static void ThrowIfForbidden(string path)
    {
        if (IsForbidden(path))
        {
            throw new InvalidOperationException("Refusing path (drive G: or network): " + path);
        }
    }
}
