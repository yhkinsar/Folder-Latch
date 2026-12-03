using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;

namespace FolderLatch.Core;

/// <summary>
/// The ONE tree walk in lock v2: removing a v0.1–v1.0 lock with forced propagation (TreeResetNamedSecurityInfo) during
/// migration step M2 (docs/LOCK-V2-DESIGN.md section 7). The folder's DACL is rewritten without the old inherited
/// Deny Everyone, and every object below gets its inherited ACEs recomputed while keeping its own explicit ACEs
/// (e.g. v2 shortcut-target denies). Always writes, even when the top ACE is already gone: a cut-off v1 lock or a
/// cut-off M2 leaves deep objects with stale inherited denies, and only a forced reset clears them.
/// </summary>
internal static class TreeSecurity
{
    private const int SeFileObject = 1;
    private const uint DaclSecurityInformation = 0x4;
    private const uint ProtectedDacl = 0x80000000;
    private const uint UnprotectedDacl = 0x20000000;
    private const int ProgressInvokeEveryObject = 2;
    private const int ProgressCancelOperation = 4;
    private const int ErrorCancelled = 1223;

    // PPROG_INVOKE_SETTING and PBOOL as raw pointers: Windows may pass NULL for pSecuritySet.
    private delegate void ProgressCallback(IntPtr objectName, uint status, IntPtr invokeSetting, IntPtr args, IntPtr securitySet);

    /// <summary>
    /// Rewrites the DACL of <paramref name="folder"/> with its explicit ACEs minus every v0.1–v1.0 style deny and minus
    /// the v2 folder deny (the walk must list the folder; the owner has no List right while either deny is there), and
    /// resets inheritance on everything below, keeping explicit ACEs. The caller puts the v2 deny back afterwards.
    /// </summary>
    /// <param name="folder">The folder (never a reparse point: the caller checks).</param>
    /// <param name="onProgress">Called with the number of objects done so far (no names). On the calling thread.</param>
    /// <param name="cancellationToken">Stops the walk between objects (process exit); the state is safe and resumable.</param>
    /// <returns>Objects visited, and objects whose security could not be set and that still carry the old deny.</returns>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    /// <exception cref="Win32Exception">The folder's own DACL could not be read or written.</exception>
    public static (long Objects, long Errors) ResetRemovingOldLock(string folder, Action<long>? onProgress, CancellationToken cancellationToken)
    {
        var raw = new RawSecurityDescriptor(FileIds.GetSecurity(folder), 0);
        var acl = new RawAcl(GenericAcl.AclRevision, raw.DiscretionaryAcl?.Count ?? 0);
        foreach (var ace in raw.DiscretionaryAcl?.OfType<GenericAce>() ?? [])
        {
            if (ace.IsInherited || IsOldStyle(ace) || IsV2FolderDeny(ace))
            {
                continue;
            }

            acl.InsertAce(acl.Count, ace);
        }

        var aclBytes = new byte[acl.BinaryLength];
        acl.GetBinaryForm(aclBytes, 0);
        var info = DaclSecurityInformation
                   | (raw.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected) ? ProtectedDacl : UnprotectedDacl);

        long objects = 0, errors = 0;
        ProgressCallback callback = (objectName, status, invokeSetting, _, _) =>
        {
            objects++;
            if (status != 0 && StillDenied(objectName))
            {
                errors++;
            }

            onProgress?.Invoke(objects);
            if (cancellationToken.IsCancellationRequested && invokeSetting != IntPtr.Zero)
            {
                Marshal.WriteInt32(invokeSetting, ProgressCancelOperation);
            }
        };

        var result = TreeResetNamedSecurityInfoW(FileIds.LongPath(folder), SeFileObject, info, IntPtr.Zero, IntPtr.Zero, aclBytes,
            IntPtr.Zero, keepExplicit: true, callback, ProgressInvokeEveryObject, IntPtr.Zero);
        GC.KeepAlive(callback);
        // After ProgressCancelOperation the call returns an error (seen: ERROR_ACCESS_DENIED, not ERROR_CANCELLED).
        if (result == ErrorCancelled || cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (result != 0)
        {
            throw new Win32Exception((int)result, $"Could not update the permissions inside the folder ({new Win32Exception((int)result).Message})");
        }

        return (objects, errors);
    }

    /// <summary>
    /// For an object the walk could not update (e.g. no WRITE_DAC: owned by Administrators): true if it still carries the
    /// old deny, explicit or an inherited copy, or its permissions can't be read. Such an item never got the 1.0 deny in
    /// the first place when its permissions could not be changed then either; only one that still has it counts as an error
    /// (independent review H2: one such item kept a converted folder "Updating" for ever and it could never be unlocked).
    /// </summary>
    private static bool StillDenied(IntPtr objectName)
    {
        var path = objectName == IntPtr.Zero ? null : Marshal.PtrToStringUni(objectName);
        if (string.IsNullOrEmpty(path))
        {
            return true;
        }

        try
        {
            var acl = new RawSecurityDescriptor(FileIds.GetSecurity(path), 0).DiscretionaryAcl;
            return acl is not null && acl.OfType<GenericAce>().Any(ace => IsOldStyle(ace) || IsInheritedOldCopy(ace));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return true;
        }
    }

    /// <summary>An inherited Deny Everyone with ReadData or Execute: a copy of the old deny that a walk would have removed.</summary>
    private static bool IsInheritedOldCopy(GenericAce ace) =>
        ace is CommonAce { AceQualifier: AceQualifier.AccessDenied } common && common.IsInherited
        && common.SecurityIdentifier.Equals(Latch.Everyone) && (common.AccessMask & DenyAce.FileMask) != 0;

    /// <summary>Explicit, inheritable Deny Everyone with ReadData or Execute (v0.1–v1.0). Same rule as <see cref="DenyAce.HasOldStyle"/>.</summary>
    private static bool IsOldStyle(GenericAce ace) =>
        ace is CommonAce { AceQualifier: AceQualifier.AccessDenied } common && common.SecurityIdentifier.Equals(Latch.Everyone)
        && (common.InheritanceFlags & (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) != 0
        && (common.AccessMask & DenyAce.FileMask) != 0;

    private static bool IsV2FolderDeny(GenericAce ace) =>
        ace is CommonAce { AceQualifier: AceQualifier.AccessDenied, AceFlags: AceFlags.None } common
        && common.SecurityIdentifier.Equals(Latch.Everyone) && common.AccessMask == DenyAce.FolderMask;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint TreeResetNamedSecurityInfoW(string objectName, int objectType, uint securityInfo, IntPtr owner,
        IntPtr group, byte[] dacl, IntPtr sacl, [MarshalAs(UnmanagedType.Bool)] bool keepExplicit, ProgressCallback progress,
        int invokeSetting, IntPtr args);
}
