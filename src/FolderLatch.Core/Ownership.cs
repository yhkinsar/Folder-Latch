using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FolderLatch.Core;

/// <summary>
/// Owner of one file or folder, for "Recover folders" (<see cref="FolderRecovery"/>, <see cref="OwnershipRepair"/>):
/// read and set the owner through a handle (GetKernelObjectSecurity / SetKernelObjectSecurity with
/// OWNER_SECURITY_INFORMATION only: no DACL is read or written, nothing propagates), open an object ITSELF (never through a
/// junction or symbolic link), read FolderLatch's own small files, the user check for the invoking SID, and the backup and
/// restore privileges of the elevated helper. Nothing here walks a tree.
/// </summary>
internal static partial class Ownership
{
    internal const uint WriteOwner = 0x80000;
    private const uint GenericRead = 0x80000000;
    private const uint ShareAll = 7;
    private const uint OpenExisting = 3;
    internal const uint FlagsNoFollow = 0x02000000 /* backup semantics */ | 0x00200000 /* open reparse point */;
    private const uint OwnerSecurityInformation = 0x1;
    private const int FileStandardInfoClass = 1;
    private const int ErrorNotAllAssigned = 1300;
    private const int SidTypeUser = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_STANDARD_INFO
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint Low;
        public int High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint Count;
        public LUID Luid;
        public uint Attributes;
    }

    /// <summary>The current Windows user's SID.</summary>
    public static SecurityIdentifier CurrentUser
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User ?? throw new InvalidOperationException("The current Windows user has no SID.");
        }
    }

    /// <summary>
    /// Every SID whose ownership gives this process the owner's implicit rights (WRITE_DAC): the user and each ENABLED group
    /// of the token (deny-only groups are left out, as Windows does). An account whose token has BUILTIN\Administrators
    /// enabled (the built-in Administrator, UAC turned off, or the app run as administrator) creates files owned by that
    /// group, not by the user's own SID, and can still change their permissions without anything more.
    /// </summary>
    public static HashSet<SecurityIdentifier> CurrentOwners
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            var owners = new HashSet<SecurityIdentifier> { identity.User ?? throw new InvalidOperationException("The current Windows user has no SID.") };
            foreach (var group in identity.Groups ?? [])
            {
                if (group is SecurityIdentifier sid)
                {
                    owners.Add(sid); // WindowsIdentity.Groups lists only enabled, non-deny-only, non-logon groups
                }
            }

            return owners;
        }
    }

    /// <summary>
    /// Opens a file or folder ITSELF (a junction or symbolic link is opened as the link, never followed), with backup
    /// semantics, for its attributes and owner; <paramref name="writeOwner"/> also asks for WRITE_OWNER.
    /// </summary>
    /// <exception cref="Win32Exception">Not found or not allowed.</exception>
    public static SafeFileHandle OpenNoFollow(string path, bool writeOwner)
    {
        var handle = FileIds.CreateFileW(FileIds.LongPath(path), Access(writeOwner), ShareAll, IntPtr.Zero, OpenExisting, FlagsNoFollow, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw FileIds.LastError("Could not open " + path);
        }

        return handle;
    }

    /// <summary>Opens by file ID, the object itself (no-follow), for its attributes and owner (+ WRITE_OWNER).</summary>
    /// <exception cref="Win32Exception">Not found (<see cref="FileIds.IsNotFound"/>) or not allowed.</exception>
    public static SafeFileHandle OpenByIdNoFollow(SafeFileHandle volumeHint, UInt128 fileId, bool writeOwner) =>
        FileIds.OpenById(volumeHint, fileId, Access(writeOwner), FlagsNoFollow);

    private static uint Access(bool writeOwner) => FileIds.FileReadAttributes | FileIds.ReadControl | (writeOwner ? WriteOwner : 0);

    /// <summary>The owner of an open file or folder.</summary>
    public static SecurityIdentifier GetOwner(SafeFileHandle handle)
    {
        GetKernelObjectSecurity(handle, OwnerSecurityInformation, null, 0, out var needed);
        if (needed == 0)
        {
            throw FileIds.LastError("Could not read the owner");
        }

        var descriptor = new byte[needed];
        if (!GetKernelObjectSecurity(handle, OwnerSecurityInformation, descriptor, needed, out _))
        {
            throw FileIds.LastError("Could not read the owner");
        }

        return new RawSecurityDescriptor(descriptor, 0).Owner ?? throw new Win32Exception(1338, "The object has no owner.");
    }

    /// <summary>The owner of one path (the object itself, never through a link).</summary>
    public static SecurityIdentifier GetOwner(string path)
    {
        using var handle = OpenNoFollow(path, writeOwner: false);
        return GetOwner(handle);
    }

    /// <summary>
    /// Sets the owner of exactly this one object (OWNER_SECURITY_INFORMATION only: the DACL is not read or written and
    /// nothing propagates to children). Writes nothing if <paramref name="owner"/> already owns it. True if written.
    /// Needs WRITE_OWNER on the handle; another SID than the caller's own needs SeRestorePrivilege.
    /// </summary>
    public static bool SetOwner(SafeFileHandle handle, SecurityIdentifier owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (GetOwner(handle).Equals(owner))
        {
            return false;
        }

        WriteOwnerOf(handle, owner);
        return true;
    }

    /// <summary>Writes the owner unconditionally (also the same owner again). Test aid for the no-op case.</summary>
    internal static void WriteOwnerOf(SafeFileHandle handle, SecurityIdentifier owner)
    {
        var descriptor = new RawSecurityDescriptor(ControlFlags.SelfRelative, owner, null, null, null);
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        if (!SetKernelObjectSecurity(handle, OwnerSecurityInformation, bytes))
        {
            throw FileIds.LastError("Could not set the owner");
        }
    }

    /// <summary>Number of hard links of an open file (1 for a normal file).</summary>
    public static uint LinkCount(SafeFileHandle handle) =>
        GetFileInformationByHandleEx(handle, FileStandardInfoClass, out FILE_STANDARD_INFO info, (uint)Marshal.SizeOf<FILE_STANDARD_INFO>())
            ? info.NumberOfLinks
            : throw FileIds.LastError("Could not read the link count");

    /// <summary>
    /// Reads one of FolderLatch's own small files (<c>&lt;id&gt;.origin</c>, <c>&lt;id&gt;.denies</c>, the settings file)
    /// with backup semantics, never through a link. Refuses a folder, a reparse point and anything over
    /// <paramref name="maxBytes"/>.
    /// </summary>
    /// <exception cref="Win32Exception">Not found or not allowed.</exception>
    /// <exception cref="IOException">A folder, a link or too big.</exception>
    public static byte[] ReadSmallFile(string path, int maxBytes)
    {
        using var handle = FileIds.CreateFileW(FileIds.LongPath(path), GenericRead, ShareAll, IntPtr.Zero, OpenExisting, FlagsNoFollow, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            throw FileIds.LastError("Could not open " + path);
        }

        var attributes = FileIds.TryGetAttributes(handle) ?? throw FileIds.LastError("Could not read the attributes of " + path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            throw new IOException("Not a plain file: " + path);
        }

        using var stream = new FileStream(handle, FileAccess.Read, bufferSize: 0);
        var buffer = new byte[Math.Min(maxBytes + 1L, Math.Max(stream.Length + 1, 1))];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0)
        {
            total += read;
        }

        if (total > maxBytes)
        {
            throw new IOException("File too big: " + path);
        }

        return buffer[..total];
    }

    /// <summary>
    /// Turns on SeBackupPrivilege and SeRestorePrivilege in this process's token (the elevated helper: list and read
    /// FolderLatch's denied store, and set an owner other than itself). False if the token doesn't hold both (not
    /// elevated); nothing else changes then.
    /// </summary>
    public static bool EnableBackupAndRestore() => Enable("SeBackupPrivilege") & Enable("SeRestorePrivilege");

    private static bool Enable(string privilege)
    {
        if (!OpenProcessToken(new IntPtr(-1), 0x20 /* adjust privileges */ | 0x8 /* query */, out var token))
        {
            return false;
        }

        try
        {
            if (!LookupPrivilegeValueW(null, privilege, out var luid))
            {
                return false;
            }

            var state = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = 0x2 /* enabled */ };
            return AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero)
                   && Marshal.GetLastPInvokeError() != ErrorNotAllAssigned;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    /// <summary>
    /// True if <paramref name="sid"/> is a real user account of this PC or its domain (S-1-5-21-…, and Windows looks it up
    /// as a user, not a group, alias or well-known SID).
    /// </summary>
    public static bool IsUserAccount(SecurityIdentifier sid)
    {
        ArgumentNullException.ThrowIfNull(sid);
        if (!sid.IsAccountSid() || !sid.Value.StartsWith("S-1-5-21-", StringComparison.Ordinal))
        {
            return false;
        }

        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        var name = new char[256];
        var domain = new char[256];
        uint nameLength = (uint)name.Length, domainLength = (uint)domain.Length;
        return LookupAccountSidW(null, bytes, name, ref nameLength, domain, ref domainLength, out var use) && use == SidTypeUser;
    }

    /// <summary>The profile folder of <paramref name="sid"/> (HKLM ProfileList, read only), or null.</summary>
    public static string? ProfileDirectory(SecurityIdentifier sid)
    {
        ArgumentNullException.ThrowIfNull(sid);
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid.Value);
        return key?.GetValue("ProfileImagePath") is string path && path.Length > 0
            ? Environment.ExpandEnvironmentVariables(path)
            : null;
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetKernelObjectSecurity(SafeFileHandle handle, uint info, [Out] byte[]? descriptor, uint length, out uint needed);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKernelObjectSecurity(SafeFileHandle handle, uint info, byte[] descriptor);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FILE_STANDARD_INFO info, uint size);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupPrivilegeValueW(string? system, string name, out LUID luid);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AdjustTokenPrivileges(IntPtr token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TOKEN_PRIVILEGES state, uint length, IntPtr previous, IntPtr returnLength);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LookupAccountSidW(string? system, byte[] sid, [Out] char[] name, ref uint nameLength,
        [Out] char[] domain, ref uint domainLength, out int use);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
