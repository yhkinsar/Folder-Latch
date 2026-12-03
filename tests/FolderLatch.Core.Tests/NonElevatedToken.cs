using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace FolderLatch.Core.Tests;

/// <summary>
/// Makes the test process behave like the app's normal (non-elevated) process even when the test runner itself is
/// elevated, e.g. the GitHub-hosted Windows runner (built-in Administrator, UAC off). Runs once, before any test. On a
/// normal non-elevated run both steps change nothing.
/// <list type="number">
/// <item>Removes SeBackupPrivilege and SeRestorePrivilege from this process's token. <see cref="OwnershipRepair.Run"/>
/// turns them on (the elevated helper does), and once on they stay on for the whole process: every later test, in any
/// class running in parallel, would then list and read through the very denies it checks (.NET opens folders with backup
/// semantics).</item>
/// <item>Sets the token's default owner to the user's own SID. An elevated administrator's token makes
/// BUILTIN\Administrators the owner of every new file; the tests that check "owned by the user, so nothing to change"
/// (<see cref="OwnershipRepairTests"/>) need the files the user's own. Group ownership is tested on purpose in
/// <see cref="FolderRecoveryTests"/>.</item>
/// </list>
/// </summary>
internal static class NonElevatedToken
{
    private const uint TokenAdjustPrivileges = 0x20;
    private const uint TokenQuery = 0x8;
    private const uint TokenAdjustDefault = 0x80;
    private const uint PrivilegeRemoved = 0x4;
    private const int TokenOwnerClass = 4;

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

    [ModuleInitializer]
    internal static void Apply()
    {
        if (!OpenProcessToken(new IntPtr(-1), TokenAdjustPrivileges | TokenQuery | TokenAdjustDefault, out var token))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the test process's token.");
        }

        try
        {
            Remove(token, "SeBackupPrivilege");
            Remove(token, "SeRestorePrivilege");
            SetDefaultOwnerToUser(token);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    /// <summary>Removes the privilege for good. Not held (the normal case): nothing to do.</summary>
    private static void Remove(IntPtr token, string privilege)
    {
        if (!LookupPrivilegeValueW(null, privilege, out var luid))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unknown privilege " + privilege);
        }

        var state = new TOKEN_PRIVILEGES { Count = 1, Luid = luid, Attributes = PrivilegeRemoved };
        if (!AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not remove " + privilege);
        }
    }

    private static void SetDefaultOwnerToUser(IntPtr token)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("The current Windows user has no SID.");
        var sid = new byte[user.BinaryLength];
        user.GetBinaryForm(sid, 0);
        var pinned = GCHandle.Alloc(sid, GCHandleType.Pinned);
        try
        {
            // TOKEN_OWNER is one pointer to the SID.
            var owner = pinned.AddrOfPinnedObject();
            if (!SetTokenInformation(token, TokenOwnerClass, ref owner, (uint)IntPtr.Size))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not set the default owner of the test process.");
            }
        }
        finally
        {
            pinned.Free();
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, uint length,
        IntPtr previous, IntPtr returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref IntPtr info, uint length);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
