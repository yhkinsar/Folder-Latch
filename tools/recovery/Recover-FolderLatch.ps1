#Requires -Version 5.1
<#
.SYNOPSIS
  Last-resort recovery for FolderLatch: finds every folder FolderLatch has hidden and puts it back as a normal folder.

.DESCRIPTION
  Works without the FolderLatch app, without its settings file and without its code, in Windows PowerShell 5.1 (part of
  every Windows) and in PowerShell 7. It is one file: copy it anywhere (for example a USB stick) and run it.

  What it does, in this order:
    1. Scans the drives (every local fixed NTFS drive, or only the folders given with -Path) for
       - FolderLatch 2.0 storage folders (".folderlatch-store", hidden) and the folders kept in them,
       - folders still locked by FolderLatch 1.0 or earlier,
       - folders that were half-way through the conversion from 1.0 to 2.0.
       First a quick check of the places FolderLatch's settings name (seconds), then a full scan of the folders (only
       folders, never files) of every drive at the same time; a progress bar per drive shows the folder being scanned.
    2. Lists what it found and asks ONCE: "Put all N folders back? [Y/N]". Nothing is changed before you answer Y
       (without administrator rights a storage folder's block is lifted for a moment to read it during scanning, and
       put back).
    3. Puts every folder back at its old path as a normal folder: removes FolderLatch's blocks (Deny rules), its links
       and its storage folders. It never deletes or overwrites your files. An EMPTY folder at an old path (for example a
       link FolderLatch was making when it was stopped) is removed, only if it is still empty right before, and the
       folder put back there; the list says so before the question. The folder keeps its own Hidden attribute.
    4. Removes FolderLatch's settings (folderlatch2.settings.json, folderlatch.settings.json, the copies the app kept of
       a damaged one: folderlatch2.settings.damaged*.json) and its "start with Windows" entry, so FolderLatch is fully
       un-set-up. A copy of each settings file is kept in %TEMP% first.
    5. Shows a summary and writes a log file next to this script (or in %TEMP%).

  A folder is skipped and left exactly where it is (the summary says where) when:
    - something else (anything but an empty folder) is now at its old path,
    - FolderLatch's note of its old path (the ".origin" file) is missing, damaged or names another place,
    - two storage folders claim the same old path.
  It never guesses a path. Move such a folder by hand (docs/RECOVERY.md).

  If the folders belong to another Windows account (for example after reinstalling Windows), the script says so and
  asks you to run it again "as administrator". As administrator it makes you the owner of FolderLatch's storage folders
  and of the few files FolderLatch blocked one by one, nothing else.

  Exit FolderLatch first (tray icon, Exit). The script refuses to run while FolderLatch.exe runs (-Force overrides).

.PARAMETER Path
  Scan only these folders or drives (and everything below them), e.g. -Path 'D:\', 'E:\Photos'. Give the folder that
  CONTAINED the hidden folder (or the drive), not the hidden folder's own path. Default: every local fixed NTFS drive.

.PARAMETER AppFolder
  The folder that holds FolderLatch.exe, if its settings file is kept next to it. The usual places
  (%LOCALAPPDATA%\FolderLatch and the folder of the "start with Windows" entry) are always checked.

.PARAMETER Force
  Run even though FolderLatch.exe is running. Not recommended: FolderLatch may lock the folders again meanwhile.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Recover-FolderLatch.ps1
  Scans every local drive, lists what it found, asks once, then puts everything back.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Recover-FolderLatch.ps1 -Path 'D:\'
  Scans only drive D:.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File .\Recover-FolderLatch.ps1 -WhatIf
  Lists what it found and what it would do; changes nothing (a storage folder's block is lifted for a moment to read
  it during scanning, and put back).
#>
[CmdletBinding(SupportsShouldProcess = $true, PositionalBinding = $false)]
param(
    [string[]]$Path,
    [string[]]$AppFolder,
    [switch]$Force,

    # Test-only (tools/recovery/Test-RecoverFolderLatch.ps1): a fake settings folder instead of %LOCALAPPDATA%\FolderLatch.
    [Parameter(DontShow = $true)][string]$TestSettingsFolder,
    # Test-only: never read or change the registry (the "start with Windows" entry).
    [Parameter(DontShow = $true)][switch]$TestSkipRunKey,
    # Test-only: the answer to the question(s) instead of asking, and no "Press Enter" at the end.
    [Parameter(DontShow = $true)][ValidateSet('', 'Y', 'N')][string]$TestAnswer = '',
    # Test-only: after the answer and before anything is put back, create this empty file (it must be inside a -Path
    # folder), as if someone put something there meanwhile.
    [Parameter(DontShow = $true)][string]$TestCreateBeforePutBack = ''
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# ------------------------------------------------------------------------------------------------ native helpers
# Inline C# (C# 5, so Windows PowerShell 5.1 can compile it). Paths are passed with the \\?\ prefix, so long paths work.
$nativeSource = @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FolderLatchRecovery
{
    public static class Native
    {
        public const int FolderMask = 0x1;   // v2 deny on the store, id folders and folder targets: ReadData (List folder)
        public const int FileMask = 0x21;    // v2 deny on file targets, and the v1.0 lock: ReadData | ExecuteFile
        const uint FILE_LIST_DIRECTORY = 0x1;
        const uint FILE_READ_ATTRIBUTES = 0x80;
        const uint READ_CONTROL = 0x20000;
        const uint WRITE_DAC = 0x40000;
        const uint WRITE_OWNER = 0x80000;
        const uint SYNCHRONIZE = 0x100000;
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint SHARE_ALL = 7;
        const uint OPEN_EXISTING = 3;
        const uint BACKUP = 0x02000000;
        const uint OPEN_REPARSE = 0x00200000;
        const uint OWNER_INFO = 1;
        const uint DACL_INFO = 4;
        const uint ATTR_READONLY = 0x1;
        const uint ATTR_HIDDEN = 0x2;
        const uint ATTR_SYSTEM = 0x4;
        const uint ATTR_DIRECTORY = 0x10;
        const uint ATTR_REPARSE = 0x400;
        const uint INVALID_ATTR = 0xFFFFFFFF;
        const uint MOUNT_POINT_TAG = 0xA0000003;
        static readonly SecurityIdentifier Everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);

        // -------------------------------------------------------------------- paths and errors

        public static string LongPath(string path)
        {
            if (path.StartsWith(@"\\")) return path;
            return @"\\?\" + path;
        }

        public static string Join(string dir, string name)
        {
            return dir.TrimEnd('\\') + "\\" + name;
        }

        public static bool SamePath(string a, string b)
        {
            return string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsInside(string child, string parent)
        {
            return child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsNotFound(int code)
        {
            return code == 2 || code == 3 || code == 87 || code == 1006;
        }

        static Win32Exception Error(string what, string path)
        {
            int code = Marshal.GetLastWin32Error();
            return Error(code, what, path);
        }

        static Win32Exception Error(int code, string what, string path)
        {
            return new Win32Exception(code, what + " " + path + " (" + new Win32Exception(code).Message + ")");
        }

        // -------------------------------------------------------------------- attributes, handles

        /// <summary>The attributes of the item itself (a link is not followed); -1 if nothing is there.</summary>
        public static long GetAttributes(string path)
        {
            uint a = GetFileAttributesW(LongPath(path));
            if (a == INVALID_ATTR)
            {
                int code = Marshal.GetLastWin32Error();
                if (code == 2 || code == 3) return -1;
                throw Error(code, "Could not read the attributes of", path);
            }
            return a;
        }

        public static bool IsRealFolder(string path)
        {
            long a = GetAttributes(path);
            return a >= 0 && (a & ATTR_DIRECTORY) != 0 && (a & ATTR_REPARSE) == 0;
        }

        /// <summary>Clears Hidden and System on one item (what FolderLatch 1.0 set; Read-only is never touched). True if something changed.</summary>
        public static bool ClearHiddenSystem(string path)
        {
            long a = GetAttributes(path);
            if (a < 0) return false;
            uint old = (uint)a;
            uint updated = old & ~(ATTR_HIDDEN | ATTR_SYSTEM);
            if (updated == old) return false;
            uint toSet = updated & ~(ATTR_DIRECTORY | ATTR_REPARSE);
            if (!SetFileAttributesW(LongPath(path), toSet == 0 ? 0x80u : toSet)) throw Error("Could not change the attributes of", path);
            return true;
        }

        static SafeFileHandle Open(string path, uint access, uint flags)
        {
            SafeFileHandle h = CreateFileW(LongPath(path), access, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
            if (h.IsInvalid)
            {
                Win32Exception e = Error("Could not open", path);
                h.Dispose();
                throw e;
            }
            return h;
        }

        static string FinalPath(SafeFileHandle h)
        {
            StringBuilder sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n >= sb.Capacity)
            {
                sb = new StringBuilder((int)n + 1);
                n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            }
            if (n == 0) throw Error("Could not read the final path", "");
            string p = sb.ToString();
            if (p.StartsWith(@"\\?\UNC\")) return @"\\" + p.Substring(8);
            if (p.StartsWith(@"\\?\")) return p.Substring(4);
            return p;
        }

        static bool IsDirectory(SafeFileHandle h)
        {
            FILE_ATTRIBUTE_TAG_INFO info;
            if (!GetFileInformationByHandleEx(h, 9, out info, 8)) throw Error("Could not read the attributes", "");
            return (info.FileAttributes & ATTR_DIRECTORY) != 0;
        }

        static uint AttributesOf(SafeFileHandle h)
        {
            FILE_ATTRIBUTE_TAG_INFO info;
            if (!GetFileInformationByHandleEx(h, 9, out info, 8)) throw Error("Could not read the attributes", "");
            return info.FileAttributes;
        }

        // -------------------------------------------------------------------- listing

        /// <summary>
        /// Lists one folder through a handle (FILE_FULL_DIR_INFO). Entries: "D name", "F name", "J name" (a folder link or
        /// any other reparse point folder), "L name" (a file link). With administrator privileges enabled this also lists a
        /// folder the account has no List right on (backup semantics).
        /// </summary>
        public static List<string> List(string dir)
        {
            List<string> result = new List<string>();
            using (SafeFileHandle h = Open(dir, FILE_LIST_DIRECTORY | SYNCHRONIZE, BACKUP))
            {
                byte[] buffer = new byte[64 * 1024];
                int infoClass = 15; // FileFullDirectoryRestartInfo
                while (true)
                {
                    if (!GetFileInformationByHandleExBytes(h, infoClass, buffer, (uint)buffer.Length))
                    {
                        int code = Marshal.GetLastWin32Error();
                        if (code == 18) break; // no more files
                        throw Error(code, "Could not list", dir);
                    }
                    infoClass = 14; // FileFullDirectoryInfo
                    int offset = 0;
                    while (true)
                    {
                        int next = BitConverter.ToInt32(buffer, offset);
                        uint attributes = BitConverter.ToUInt32(buffer, offset + 56);
                        int nameLength = BitConverter.ToInt32(buffer, offset + 60);
                        string name = Encoding.Unicode.GetString(buffer, offset + 68, nameLength);
                        if (name != "." && name != "..")
                        {
                            bool isDir = (attributes & ATTR_DIRECTORY) != 0;
                            bool isLink = (attributes & ATTR_REPARSE) != 0;
                            string kind = isDir ? (isLink ? "J" : "D") : (isLink ? "L" : "F");
                            result.Add(kind + " " + name);
                        }
                        if (next == 0) break;
                        offset += next;
                    }
                }
            }
            return result;
        }

        // -------------------------------------------------------------------- scan

        /// <summary>
        /// Lists only the sub-folders of <paramref name="dir"/> (FindFirstFileExW, FindExInfoBasic, directories only,
        /// large fetch). Files are skipped without making a string for them. Each entry is {name, attributes}. Returns 0,
        /// or the Win32 error if the folder can't be listed.
        /// </summary>
        public static int ListFolders(string dir, List<KeyValuePair<string, uint>> result, IntPtr buffer)
        {
            IntPtr h = FindFirstFileExW(LongPath(Join(dir, "*")), 1 /* FindExInfoBasic */, buffer,
                1 /* FindExSearchLimitToDirectories */, IntPtr.Zero, 2 /* FIND_FIRST_EX_LARGE_FETCH */);
            if (h == new IntPtr(-1))
            {
                int code = Marshal.GetLastWin32Error();
                return code == 2 || code == 18 ? 0 : code; // an empty drive root has no "." entry
            }
            try
            {
                do
                {
                    uint attributes = (uint)Marshal.ReadInt32(buffer, 0);
                    if ((attributes & ATTR_DIRECTORY) == 0) continue;
                    string name = Marshal.PtrToStringUni(new IntPtr(buffer.ToInt64() + 44));
                    if (name == "." || name == "..") continue;
                    result.Add(new KeyValuePair<string, uint>(name, attributes));
                }
                while (FindNextFileW(h, buffer));
                int code = Marshal.GetLastWin32Error();
                return code == 18 ? 0 : code;
            }
            finally
            {
                FindClose(h);
            }
        }

        /// <summary>
        /// Walks <paramref name="root"/> folder by folder (folders only; files are never listed or counted) without following
        /// links. Findings: {"store", path}, {"v1", path}, {"unreadable", path, error code}. Never goes into a store or a
        /// v1-locked folder. A sub-folder's permissions are read only if it is Hidden or System, if it can't be listed (a
        /// 1.0 lock denies listing to everyone, its owner included), or for every folder with <paramref name="checkAllAcls"/>
        /// (administrator: backup privilege may list a 1.0-locked folder).
        /// </summary>
        public static List<string[]> Scan(string root, bool checkAllAcls)
        {
            ScanJob job = new ScanJob(new string[] { root }, checkAllAcls);
            job.Run();
            return job.Found;
        }

        internal static void ScanInto(string root, ScanJob job)
        {
            List<string[]> found = job.Found;
            string name = root.TrimEnd('\\');
            int slash = name.LastIndexOf('\\');
            name = slash >= 0 ? name.Substring(slash + 1) : "";
            bool isDriveRoot = root.TrimEnd('\\').Length == 2;
            if (!isDriveRoot && IsStoreName(name))
            {
                found.Add(new string[] { "store", root });
                return;
            }
            if (!isDriveRoot && CheckV1(root) == 1)
            {
                found.Add(new string[] { "v1", root });
                return;
            }
            Stack<string> stack = new Stack<string>();
            stack.Push(root);
            List<KeyValuePair<string, uint>> entries = new List<KeyValuePair<string, uint>>();
            IntPtr buffer = Marshal.AllocHGlobal(1024); // WIN32_FIND_DATAW (592 bytes)
            try
            {
                while (stack.Count > 0)
                {
                    string dir = stack.Pop();
                    Interlocked.Increment(ref job.Dirs);
                    job.Current = dir;
                    entries.Clear();
                    int error = ListFolders(dir, entries, buffer);
                    if (error != 0)
                    {
                        // A 1.0 lock without Hidden/System; else retry with backup semantics (administrator), else unreadable.
                        if (dir != root && CheckV1(dir) == 1)
                        {
                            found.Add(new string[] { "v1", dir });
                            continue;
                        }
                        try
                        {
                            entries.Clear();
                            foreach (string e in List(dir))
                            {
                                if (e[0] == 'D') entries.Add(new KeyValuePair<string, uint>(e.Substring(2), ATTR_DIRECTORY | ATTR_HIDDEN));
                            }
                        }
                        catch (Win32Exception e)
                        {
                            found.Add(new string[] { "unreadable", dir, e.NativeErrorCode.ToString() });
                            continue;
                        }
                    }
                    for (int i = entries.Count - 1; i >= 0; i--)
                    {
                        uint attributes = entries[i].Value;
                        if ((attributes & ATTR_REPARSE) != 0) continue; // links are never followed
                        string child = Join(dir, entries[i].Key);
                        if (IsStoreName(entries[i].Key))
                        {
                            found.Add(new string[] { "store", child });
                            continue;
                        }
                        if ((job.CheckAllAcls || (attributes & (ATTR_HIDDEN | ATTR_SYSTEM)) != 0) && CheckV1(child) == 1)
                        {
                            found.Add(new string[] { "v1", child });
                            continue;
                        }
                        stack.Push(child);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        static bool IsStoreName(string name)
        {
            return string.Equals(name, ".folderlatch-store", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>1 if the folder carries the v1.0 lock ACE, 0 if not, -1 if its permissions can't be read.</summary>
        static int CheckV1(string path)
        {
            byte[] sd = TryGetFileSecurity(path);
            if (sd == null) return -1;
            RawAcl acl = new RawSecurityDescriptor(sd, 0).DiscretionaryAcl;
            if (acl == null) return 0;
            foreach (GenericAce ace in acl) if (IsV1(ace)) return 1;
            return 0;
        }

        static byte[] TryGetFileSecurity(string path)
        {
            string lp = LongPath(path);
            byte[] sd = new byte[1024];
            uint needed;
            if (GetFileSecurityW(lp, DACL_INFO, sd, (uint)sd.Length, out needed)) return sd;
            if (Marshal.GetLastWin32Error() != 122 || needed == 0) return null;
            sd = new byte[needed];
            return GetFileSecurityW(lp, DACL_INFO, sd, needed, out needed) ? sd : null;
        }

        // -------------------------------------------------------------------- ACEs

        /// <summary>The v2 ACE: explicit, not inherited, not inheritable, Deny Everyone, exactly this mask.</summary>
        static bool IsV2(GenericAce g, int mask)
        {
            CommonAce a = g as CommonAce;
            return a != null && a.AceQualifier == AceQualifier.AccessDenied && a.AceFlags == AceFlags.None
                && a.SecurityIdentifier.Equals(Everyone) && a.AccessMask == mask;
        }

        /// <summary>The v1.0 lock ACE as Latch.cs writes it: explicit Deny Everyone ReadData|ExecuteFile, ContainerInherit|ObjectInherit.</summary>
        static bool IsV1(GenericAce g)
        {
            CommonAce a = g as CommonAce;
            return a != null && a.AceQualifier == AceQualifier.AccessDenied
                && a.AceFlags == (AceFlags.ContainerInherit | AceFlags.ObjectInherit)
                && a.SecurityIdentifier.Equals(Everyone) && a.AccessMask == FileMask;
        }

        /// <summary>An inherited copy of the v1.0 ACE.</summary>
        static bool IsInheritedV1(GenericAce g)
        {
            CommonAce a = g as CommonAce;
            return a != null && a.AceQualifier == AceQualifier.AccessDenied && (a.AceFlags & AceFlags.Inherited) != 0
                && a.SecurityIdentifier.Equals(Everyone) && a.AccessMask == FileMask;
        }

        static RawAcl GetDacl(string path)
        {
            using (SafeFileHandle h = Open(path, READ_CONTROL, BACKUP | OPEN_REPARSE))
            {
                return new RawSecurityDescriptor(GetSd(h, DACL_INFO), 0).DiscretionaryAcl;
            }
        }

        public static bool HasV2Deny(string path, int mask)
        {
            RawAcl acl = GetDacl(path);
            if (acl == null) return false;
            foreach (GenericAce ace in acl) if (IsV2(ace, mask)) return true;
            return false;
        }

        public static bool HasV1Deny(string path)
        {
            RawAcl acl = GetDacl(path);
            if (acl == null) return false;
            foreach (GenericAce ace in acl) if (IsV1(ace)) return true;
            return false;
        }

        /// <summary>
        /// True if an item directly inside <paramref name="folder"/> still carries an inherited copy of the v1.0 ACE while the
        /// folder itself has none (a conversion from 1.0 that stopped half-way through updating the items inside).
        /// </summary>
        public static bool HasStaleV1Inside(string folder)
        {
            RawAcl own = GetDacl(folder);
            if (own != null) foreach (GenericAce ace in own) if (IsInheritedV1(ace) || IsV1(ace)) return false;
            foreach (string entry in List(folder))
            {
                if (entry[0] == 'J' || entry[0] == 'L') continue;
                RawAcl acl;
                try { acl = GetDacl(Join(folder, entry.Substring(2))); }
                catch (Win32Exception) { continue; }
                if (acl == null) continue;
                foreach (GenericAce ace in acl) if (IsInheritedV1(ace)) return true;
            }
            return false;
        }

        /// <summary>Adds (first) or removes the v2 deny with exactly <paramref name="mask"/> on one item. True if written.</summary>
        public static bool SetV2Deny(string path, int mask, bool add)
        {
            using (SafeFileHandle h = Open(path, READ_CONTROL | WRITE_DAC, BACKUP | OPEN_REPARSE))
            {
                return SetV2Deny(h, mask, add, path);
            }
        }

        static bool SetV2Deny(SafeFileHandle h, int mask, bool add, string label)
        {
            RawSecurityDescriptor raw = new RawSecurityDescriptor(GetSd(h, DACL_INFO), 0);
            RawAcl acl = raw.DiscretionaryAcl;
            List<int> hits = new List<int>();
            if (acl != null)
            {
                for (int i = 0; i < acl.Count; i++) if (IsV2(acl[i], mask)) hits.Add(i);
            }
            if (add == (hits.Count > 0)) return false;
            if (acl == null) acl = new RawAcl(GenericAcl.AclRevision, 1);
            if (add)
            {
                acl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessDenied, mask, Everyone, false, null));
            }
            else
            {
                for (int i = hits.Count - 1; i >= 0; i--) acl.RemoveAce(hits[i]);
            }
            raw.DiscretionaryAcl = acl;
            raw.SetFlags(raw.ControlFlags | ControlFlags.DiscretionaryAclPresent);
            byte[] bytes = new byte[raw.BinaryLength];
            raw.GetBinaryForm(bytes, 0);
            if (!SetKernelObjectSecurity(h, DACL_INFO, bytes)) throw Error("Could not write the permissions of", label);
            return true;
        }

        /// <summary>True if this account may change the item's permissions (owner, or WRITE_DAC granted).</summary>
        public static bool CanWriteDac(string path)
        {
            SafeFileHandle h = CreateFileW(LongPath(path), READ_CONTROL | WRITE_DAC, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING,
                BACKUP | OPEN_REPARSE, IntPtr.Zero);
            if (!h.IsInvalid)
            {
                h.Dispose();
                return true;
            }
            int code = Marshal.GetLastWin32Error();
            h.Dispose();
            if (code == 5) return false;
            throw Error(code, "Could not open", path);
        }

        /// <summary>The owner SID (S-1-5-...) of one item, or null if it can't be read.</summary>
        public static string GetOwner(string path)
        {
            try
            {
                using (SafeFileHandle h = Open(path, READ_CONTROL, BACKUP | OPEN_REPARSE))
                {
                    SecurityIdentifier owner = new RawSecurityDescriptor(GetSd(h, OWNER_INFO), 0).Owner;
                    return owner == null ? null : owner.Value;
                }
            }
            catch (Win32Exception)
            {
                return null;
            }
        }

        /// <summary>The SDDL of the owner and DACL (for checks and the log).</summary>
        public static string GetSddl(string path)
        {
            using (SafeFileHandle h = Open(path, READ_CONTROL, BACKUP | OPEN_REPARSE))
            {
                return new RawSecurityDescriptor(GetSd(h, OWNER_INFO | DACL_INFO), 0).GetSddlForm(AccessControlSections.Owner | AccessControlSections.Access);
            }
        }

        static byte[] GetSd(SafeFileHandle h, uint info)
        {
            uint needed;
            GetKernelObjectSecurity(h, info, null, 0, out needed);
            if (needed == 0) throw Error("Could not read the permissions", "");
            byte[] sd = new byte[needed];
            if (!GetKernelObjectSecurity(h, info, sd, needed, out needed)) throw Error("Could not read the permissions", "");
            return sd;
        }

        // -------------------------------------------------------------------- recorded targets (opened by file ID)

        static SafeFileHandle OpenById(SafeFileHandle hint, string idHex, uint access, uint flags, out int error)
        {
            FILE_ID_DESCRIPTOR d = new FILE_ID_DESCRIPTOR();
            d.Size = 24;
            d.Type = 2; // ExtendedFileIdType
            d.High = Convert.ToUInt64(idHex.Substring(0, 16), 16);
            d.Low = Convert.ToUInt64(idHex.Substring(16, 16), 16);
            SafeFileHandle h = OpenFileById(hint, ref d, access, SHARE_ALL, IntPtr.Zero, flags);
            error = h.IsInvalid ? Marshal.GetLastWin32Error() : 0;
            if (h.IsInvalid)
            {
                h.Dispose();
                return null;
            }
            return h;
        }

        /// <summary>
        /// Every name (hard link) of the file at <paramref name="path"/> as full paths on its drive (FindFirstFileNameW /
        /// FindNextFileNameW). Throws if they can't be read.
        /// </summary>
        public static List<string> HardLinkNames(string path)
        {
            string root = Path.GetPathRoot(path);
            List<string> names = new List<string>();
            StringBuilder sb = new StringBuilder(1024);
            uint length = (uint)sb.Capacity;
            IntPtr find = FindFirstFileNameW(LongPath(path), 0, ref length, sb);
            if (find == new IntPtr(-1) && Marshal.GetLastWin32Error() == 234)
            {
                sb = new StringBuilder((int)length + 1);
                length = (uint)sb.Capacity;
                find = FindFirstFileNameW(LongPath(path), 0, ref length, sb);
            }
            if (find == new IntPtr(-1)) throw Error("Could not read the names of", path);
            try
            {
                while (true)
                {
                    names.Add(Join(root, sb.ToString().TrimStart('\\')));
                    length = (uint)sb.Capacity;
                    if (FindNextFileNameW(find, ref length, sb)) continue;
                    int code = Marshal.GetLastWin32Error();
                    if (code == 234)
                    {
                        sb = new StringBuilder((int)length + 1);
                        length = (uint)sb.Capacity;
                        if (FindNextFileNameW(find, ref length, sb)) continue;
                        code = Marshal.GetLastWin32Error();
                    }
                    if (code == 38) break; // ERROR_HANDLE_EOF: no more names
                    throw Error(code, "Could not read the names of", path);
                }
            }
            finally
            {
                FindClose(find);
            }
            return names;
        }

        static uint LinkCount(SafeFileHandle h)
        {
            BY_HANDLE_FILE_INFORMATION info;
            if (!GetFileInformationByHandle(h, out info)) throw Error("Could not read the link count", "");
            return info.NumberOfLinks;
        }

        /// <summary>
        /// Removes the v2 deny from each recorded target, opened by its file ID (as FolderLatch does), but only if the item
        /// is still inside <paramref name="root"/>. Exception (as the app): a hard-linked file one of whose names is inside
        /// <paramref name="root"/> (2.0.0/2.0.1 denied such files) gets its deny removed even when its final path is the
        /// outside name. Returns {lifted, unchanged, missing, outside, errors}.
        /// </summary>
        public static int[] LiftTargets(string root, string[] fileIds)
        {
            int lifted = 0, unchanged = 0, missing = 0, outside = 0, errors = 0;
            using (SafeFileHandle hint = Open(root, FILE_READ_ATTRIBUTES, BACKUP))
            {
                string rootFinal = FinalPath(hint);
                foreach (string id in fileIds)
                {
                    int error;
                    SafeFileHandle h = OpenById(hint, id, FILE_READ_ATTRIBUTES | READ_CONTROL | WRITE_DAC, BACKUP, out error);
                    if (h == null)
                    {
                        if (IsNotFound(error)) missing++; else errors++;
                        continue;
                    }
                    using (h)
                    {
                        try
                        {
                            string final = FinalPath(h);
                            bool isDirectory = IsDirectory(h);
                            if (!IsInside(final, rootFinal))
                            {
                                bool nameInside = false;
                                if (!isDirectory && LinkCount(h) > 1)
                                {
                                    foreach (string name in HardLinkNames(final))
                                    {
                                        if (IsInside(name, rootFinal)) { nameInside = true; break; }
                                    }
                                }
                                if (!nameInside) { outside++; continue; }
                            }
                            if (SetV2Deny(h, isDirectory ? FolderMask : FileMask, false, id)) lifted++; else unchanged++;
                        }
                        catch (Exception)
                        {
                            errors++;
                        }
                    }
                }
            }
            return new int[] { lifted, unchanged, missing, outside, errors };
        }

        // -------------------------------------------------------------------- ownership (administrator only)

        /// <summary>Enables SeBackup, SeRestore and SeTakeOwnership in this process. Returns the names that could not be enabled.</summary>
        public static string EnablePrivileges()
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token)) return "all";
            List<string> failed = new List<string>();
            try
            {
                foreach (string name in new string[] { "SeBackupPrivilege", "SeRestorePrivilege", "SeTakeOwnershipPrivilege" })
                {
                    TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                    tp.Count = 1;
                    tp.Attributes = 2; // SE_PRIVILEGE_ENABLED
                    if (!LookupPrivilegeValueW(null, name, out tp.Luid)
                        || !AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)
                        || Marshal.GetLastWin32Error() == 1300)
                    {
                        failed.Add(name);
                    }
                }
            }
            finally
            {
                CloseHandle(token);
            }
            return string.Join(", ", failed.ToArray());
        }

        static bool SetOwner(SafeFileHandle h, SecurityIdentifier sid, string label)
        {
            SecurityIdentifier current = new RawSecurityDescriptor(GetSd(h, OWNER_INFO), 0).Owner;
            if (current != null && current.Equals(sid)) return false;
            byte[] bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            uint r = SetSecurityInfo(h, 1, OWNER_INFO, bytes, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (r != 0) throw Error((int)r, "Could not change the owner of", label);
            return true;
        }

        /// <summary>Sets the owner of one item itself (never anything inside). Needs administrator privileges. True if changed.</summary>
        public static bool SetOwner(string path, string sid)
        {
            using (SafeFileHandle h = Open(path, READ_CONTROL | WRITE_OWNER | FILE_READ_ATTRIBUTES, BACKUP | OPEN_REPARSE))
            {
                if ((AttributesOf(h) & ATTR_REPARSE) != 0) throw new IOException("Refused: a link, not a folder: " + path);
                if (!SamePath(FinalPath(h), path)) throw new IOException("Refused: a link on the way to " + path);
                return SetOwner(h, new SecurityIdentifier(sid), path);
            }
        }

        /// <summary>
        /// Sets the owner of each recorded target (opened by file ID, no link followed) that is still inside
        /// <paramref name="root"/>, is not a link and, for files, has no other name. Returns {changed, skipped, errors}.
        /// </summary>
        public static int[] SetTargetOwners(string root, string[] fileIds, string sid)
        {
            int changed = 0, skipped = 0, errors = 0;
            SecurityIdentifier user = new SecurityIdentifier(sid);
            using (SafeFileHandle hint = Open(root, FILE_READ_ATTRIBUTES, BACKUP))
            {
                string rootFinal = FinalPath(hint);
                foreach (string id in fileIds)
                {
                    int error;
                    SafeFileHandle h = OpenById(hint, id, FILE_READ_ATTRIBUTES | READ_CONTROL | WRITE_OWNER, BACKUP | OPEN_REPARSE, out error);
                    if (h == null)
                    {
                        if (IsNotFound(error)) skipped++; else errors++;
                        continue;
                    }
                    using (h)
                    {
                        try
                        {
                            uint a = AttributesOf(h);
                            BY_HANDLE_FILE_INFORMATION info;
                            if (!GetFileInformationByHandle(h, out info)) throw Error("Could not read", id);
                            if (!IsInside(FinalPath(h), rootFinal) || (a & ATTR_REPARSE) != 0
                                || ((a & ATTR_DIRECTORY) == 0 && info.NumberOfLinks != 1))
                            {
                                skipped++;
                                continue;
                            }
                            if (SetOwner(h, user, id)) changed++;
                        }
                        catch (Exception)
                        {
                            errors++;
                        }
                    }
                }
            }
            return new int[] { changed, skipped, errors };
        }

        // -------------------------------------------------------------------- tree walks

        delegate void ProgressFn(IntPtr name, uint status, IntPtr invokeSetting, IntPtr args, IntPtr securitySet);

        /// <summary>
        /// Removes the v1.0 lock with forced propagation (TreeResetNamedSecurityInfo, as FolderLatch does): the folder's DACL
        /// is rewritten with its explicit ACEs minus the v1.0 ACE and the v2 folder deny, and every item below gets its
        /// inherited ACEs recomputed (its own explicit ACEs are kept). Returns {items visited, items that failed}.
        /// </summary>
        public static long[] ResetRemovingOldLock(string folder, Action<long> progress)
        {
            if ((GetAttributes(folder) & ATTR_REPARSE) != 0) throw new IOException("Refused: a link, not a folder: " + folder);
            RawSecurityDescriptor raw;
            using (SafeFileHandle h = Open(folder, READ_CONTROL, BACKUP | OPEN_REPARSE))
            {
                raw = new RawSecurityDescriptor(GetSd(h, DACL_INFO), 0);
            }
            RawAcl acl = new RawAcl(GenericAcl.AclRevision, raw.DiscretionaryAcl == null ? 0 : raw.DiscretionaryAcl.Count);
            if (raw.DiscretionaryAcl != null)
            {
                foreach (GenericAce ace in raw.DiscretionaryAcl)
                {
                    if ((ace.AceFlags & AceFlags.Inherited) != 0 || IsV1(ace) || IsV2(ace, FolderMask)) continue;
                    acl.InsertAce(acl.Count, ace);
                }
            }
            byte[] aclBytes = new byte[acl.BinaryLength];
            acl.GetBinaryForm(aclBytes, 0);
            uint info = DACL_INFO | ((raw.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0 ? 0x80000000u : 0x20000000u);
            long objects = 0, errors = 0;
            int tick = Environment.TickCount;
            ProgressFn fn = delegate(IntPtr n, uint status, IntPtr inv, IntPtr a, IntPtr s)
            {
                objects++;
                if (status != 0) errors++;
                if (progress != null && Environment.TickCount - tick > 250)
                {
                    tick = Environment.TickCount;
                    progress(objects);
                }
            };
            string name = folder.Length >= 240 ? LongPath(folder) : folder;
            uint r = TreeResetNamedSecurityInfoW(name, 1, info, IntPtr.Zero, IntPtr.Zero, aclBytes, IntPtr.Zero, true, fn, 2, IntPtr.Zero);
            GC.KeepAlive(fn);
            if (r != 0) throw Error((int)r, "Could not update the permissions inside", folder);
            return new long[] { objects, errors };
        }

        /// <summary>
        /// Fallback when the deny record is lost: walks the folder (no links followed) and removes the exact v2 deny from
        /// every item (folders: ReadData; files: ReadData|ExecuteFile). A folder's deny is removed before it is listed.
        /// Returns {items, denies removed, errors}.
        /// </summary>
        public static long[] SweepV2Denies(string folder, Action<long> progress)
        {
            long objects = 0, removed = 0, errors = 0;
            int tick = Environment.TickCount;
            Stack<string> stack = new Stack<string>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                objects++;
                try { if (SetV2Deny(dir, FolderMask, false)) removed++; }
                catch (Exception) { errors++; }
                List<string> entries;
                try { entries = List(dir); }
                catch (Exception) { errors++; continue; }
                foreach (string entry in entries)
                {
                    string full = Join(dir, entry.Substring(2));
                    if (entry[0] == 'D') { stack.Push(full); continue; }
                    if (entry[0] != 'F') continue;
                    objects++;
                    try { if (SetV2Deny(full, FileMask, false)) removed++; }
                    catch (Exception) { errors++; }
                }
                if (progress != null && Environment.TickCount - tick > 250)
                {
                    tick = Environment.TickCount;
                    progress(objects);
                }
            }
            return new long[] { objects, removed, errors };
        }

        /// <summary>Counts files and folders below <paramref name="folder"/> (links counted, not followed). {items, unreadable folders}.</summary>
        public static long[] CountItems(string folder)
        {
            long items = 0, unreadable = 0;
            Stack<string> stack = new Stack<string>();
            stack.Push(folder);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                List<string> entries;
                try { entries = List(dir); }
                catch (Exception) { unreadable++; continue; }
                foreach (string entry in entries)
                {
                    items++;
                    if (entry[0] == 'D') stack.Push(Join(dir, entry.Substring(2)));
                }
            }
            return new long[] { items, unreadable };
        }

        // -------------------------------------------------------------------- junctions, moves, files

        /// <summary>The target of the junction at <paramref name="path"/>; null if nothing or not a junction is there.</summary>
        public static string GetJunctionTarget(string path)
        {
            long a = GetAttributes(path);
            if (a < 0 || (a & ATTR_REPARSE) == 0 || (a & ATTR_DIRECTORY) == 0) return null;
            using (SafeFileHandle h = Open(path, FILE_READ_ATTRIBUTES, BACKUP | OPEN_REPARSE))
            {
                byte[] buffer = new byte[16 * 1024];
                int returned;
                if (!DeviceIoControl(h, 0x000900A8, null, 0, buffer, buffer.Length, out returned, IntPtr.Zero)) throw Error("Could not read the link", path);
                if (BitConverter.ToUInt32(buffer, 0) != MOUNT_POINT_TAG) return null;
                int offset = BitConverter.ToUInt16(buffer, 8), length = BitConverter.ToUInt16(buffer, 10);
                string target = Encoding.Unicode.GetString(buffer, 16 + offset, length);
                return target.StartsWith(@"\??\") ? target.Substring(4) : target;
            }
        }

        /// <summary>Removes the junction at <paramref name="link"/> (the link only) if it points to <paramref name="target"/>.</summary>
        public static void RemoveJunction(string link, string target)
        {
            string actual = GetJunctionTarget(link);
            if (actual == null || !SamePath(actual, target)) throw new IOException("Refused: not FolderLatch's link to " + target + ": " + link);
            if (!RemoveDirectoryW(LongPath(link))) throw Error("Could not remove the link", link);
        }

        /// <summary>Creates a junction (as FolderLatch does), used only to undo a removal when the move back fails.</summary>
        public static void CreateJunction(string link, string target)
        {
            target = target.TrimEnd('\\');
            if (!CreateDirectoryW(LongPath(link), IntPtr.Zero)) throw Error("Could not create the link", link);
            try
            {
                using (SafeFileHandle h = Open(link, GENERIC_WRITE, BACKUP | OPEN_REPARSE))
                {
                    byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
                    byte[] print = Encoding.Unicode.GetBytes(target);
                    int dataLength = 8 + substitute.Length + 2 + print.Length + 2;
                    byte[] buffer = new byte[8 + dataLength];
                    BitConverter.GetBytes(MOUNT_POINT_TAG).CopyTo(buffer, 0);
                    BitConverter.GetBytes((ushort)dataLength).CopyTo(buffer, 4);
                    BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8);
                    BitConverter.GetBytes((ushort)substitute.Length).CopyTo(buffer, 10);
                    BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(buffer, 12);
                    BitConverter.GetBytes((ushort)print.Length).CopyTo(buffer, 14);
                    substitute.CopyTo(buffer, 16);
                    print.CopyTo(buffer, 16 + substitute.Length + 2);
                    int returned;
                    if (!DeviceIoControl(h, 0x000900A4, buffer, buffer.Length, null, 0, out returned, IntPtr.Zero)) throw Error("Could not write the link", link);
                }
            }
            catch
            {
                RemoveDirectoryW(LongPath(link));
                throw;
            }
        }

        /// <summary>Renames a folder on the same drive. Fails if anything is at <paramref name="to"/> (never overwrites, never copies).</summary>
        public static void MoveFolder(string from, string to)
        {
            if (!MoveFileExW(LongPath(from), LongPath(to), 0)) throw Error("Could not move", from);
        }

        /// <summary>Deletes one file. False if it was not there.</summary>
        public static bool DeleteOneFile(string path)
        {
            if (DeleteFileW(LongPath(path))) return true;
            int code = Marshal.GetLastWin32Error();
            if (code == 2 || code == 3) return false;
            throw Error(code, "Could not delete", path);
        }

        /// <summary>Removes a folder only if it is empty. True if removed (or not there), false if not empty.</summary>
        public static bool RemoveEmptyFolder(string path)
        {
            if (RemoveDirectoryW(LongPath(path))) return true;
            int code = Marshal.GetLastWin32Error();
            if (code == 2 || code == 3) return true;
            if (code == 145) return false;
            throw Error(code, "Could not remove", path);
        }

        /// <summary>Reads a small file (at most <paramref name="max"/> bytes; null if larger). Backup semantics for administrators.</summary>
        public static byte[] ReadSmallFile(string path, int max)
        {
            using (SafeFileHandle h = Open(path, GENERIC_READ, BACKUP))
            using (FileStream stream = new FileStream(h, FileAccess.Read))
            {
                if (stream.Length > max) return null;
                byte[] bytes = new byte[(int)stream.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int n = stream.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return bytes;
            }
        }

        // -------------------------------------------------------------------- P/Invoke

        [StructLayout(LayoutKind.Sequential)]
        struct FILE_ATTRIBUTE_TAG_INFO { public uint FileAttributes; public uint ReparseTag; }

        [StructLayout(LayoutKind.Explicit)]
        struct FILE_ID_DESCRIPTOR
        {
            [FieldOffset(0)] public uint Size;
            [FieldOffset(4)] public int Type;
            [FieldOffset(8)] public ulong Low;
            [FieldOffset(16)] public ulong High;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public long CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        struct TOKEN_PRIVILEGES { public uint Count; public LUID Luid; public uint Attributes; }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeFileHandle OpenFileById(SafeFileHandle hint, ref FILE_ID_DESCRIPTOR id, uint access, uint share, IntPtr security, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, uint length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, out FILE_ATTRIBUTE_TAG_INFO info, uint size);

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
        static extern bool GetFileInformationByHandleExBytes(SafeFileHandle h, int infoClass, [Out] byte[] buffer, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr FindFirstFileExW(string name, int infoLevel, IntPtr findData, int searchOp, IntPtr filter, int flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FindNextFileW(IntPtr h, IntPtr findData);

        [DllImport("kernel32.dll")]
        static extern bool FindClose(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr FindFirstFileNameW(string fileName, uint flags, ref uint length, StringBuilder linkName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool FindNextFileNameW(IntPtr find, ref uint length, StringBuilder linkName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern uint GetFileAttributesW(string path);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetFileAttributesW(string path, uint attributes);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateDirectoryW(string path, IntPtr security);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool RemoveDirectoryW(string path);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool MoveFileExW(string from, string to, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool DeleteFileW(string path);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuffer, int inSize, [Out] byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetKernelObjectSecurity(SafeFileHandle h, uint info, [Out] byte[] sd, uint length, out uint needed);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetKernelObjectSecurity(SafeFileHandle h, uint info, byte[] sd);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool GetFileSecurityW(string path, uint info, [Out] byte[] sd, uint length, out uint needed);

        [DllImport("advapi32.dll")]
        static extern uint SetSecurityInfo(SafeFileHandle h, int type, uint info, byte[] owner, IntPtr group, IntPtr dacl, IntPtr sacl);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern uint TreeResetNamedSecurityInfoW(string name, int type, uint info, IntPtr owner, IntPtr group, byte[] dacl,
            IntPtr sacl, [MarshalAs(UnmanagedType.Bool)] bool keepExplicit, ProgressFn progress, int invokeSetting, IntPtr args);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool LookupPrivilegeValueW(string system, string name, out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, uint length, IntPtr previous, IntPtr returned);
    }

    /// <summary>
    /// One scan worker: walks its roots (all on one drive) on its own thread, so every drive is scanned at the same time
    /// and the total time is that of the slowest drive. The script reads Dirs and Current for the progress bar.
    /// </summary>
    public sealed class ScanJob
    {
        public readonly string[] Roots;
        public readonly bool CheckAllAcls;
        public readonly List<string[]> Found = new List<string[]>();
        public readonly List<string> Errors = new List<string>();
        public long Dirs;
        public volatile string Current = "";
        public long ElapsedMs;
        volatile bool done;
        Thread thread;

        public ScanJob(string[] roots, bool checkAllAcls)
        {
            Roots = roots;
            CheckAllAcls = checkAllAcls;
        }

        public bool Done { get { return done; } }

        public long DirsSoFar { get { return Interlocked.Read(ref Dirs); } }

        public void Start()
        {
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Start();
        }

        /// <summary>Waits up to <paramref name="milliseconds"/>; true when the worker has finished.</summary>
        public bool Wait(int milliseconds)
        {
            return thread == null ? done : thread.Join(milliseconds);
        }

        public void Run()
        {
            Stopwatch watch = Stopwatch.StartNew();
            try
            {
                foreach (string root in Roots)
                {
                    try
                    {
                        Native.ScanInto(root, this);
                    }
                    catch (Exception e)
                    {
                        Errors.Add(root + ": " + e.Message);
                        Found.Add(new string[] { "unreadable", root, "-1" });
                    }
                }
            }
            finally
            {
                ElapsedMs = watch.ElapsedMilliseconds;
                Current = "";
                done = true;
            }
        }
    }
}
'@

# ------------------------------------------------------------------------------------------------ output and log

$script:LogPath = $null
$script:Utf8Bom = New-Object System.Text.UTF8Encoding($true)

function Initialize-Log {
    $name = 'FolderLatch-recovery-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log'
    foreach ($dir in @($PSScriptRoot, $env:TEMP)) {
        if (-not $dir) { continue }
        $candidate = Join-Path $dir $name
        try {
            [System.IO.File]::WriteAllText($candidate, '', $script:Utf8Bom)
            $script:LogPath = $candidate
            return
        } catch {
            continue
        }
    }
}

function Write-Log([string]$Text) {
    if ($script:LogPath) {
        $line = (Get-Date -Format 'HH:mm:ss') + '  ' + $Text + "`r`n"
        try { [System.IO.File]::AppendAllText($script:LogPath, $line, $script:Utf8Bom) } catch { }
    }
}

function Say([string]$Text, [string]$Color = '') {
    if ($Color) { Write-Host $Text -ForegroundColor $Color } else { Write-Host $Text }
    Write-Log $Text
}

function Get-Answer([string]$Question) {
    if ($TestAnswer) {
        Say "$Question [Y/N] $TestAnswer (test)"
        return ($TestAnswer -eq 'Y')
    }
    $answer = Read-Host "$Question [Y/N]"
    Write-Log "$Question [Y/N] $answer"
    return ($answer -match '^\s*(y|yes)\s*$')
}

function Get-ErrorText($ErrorRecord) {
    $ex = $ErrorRecord.Exception
    while ($ex -is [System.Management.Automation.MethodInvocationException] -and $ex.InnerException) { $ex = $ex.InnerException }
    return $ex.Message
}

function Get-ErrorCode($ErrorRecord) {
    $ex = $ErrorRecord.Exception
    while ($ex) {
        if ($ex -is [System.ComponentModel.Win32Exception]) { return $ex.NativeErrorCode }
        $ex = $ex.InnerException
    }
    return -1
}

# ------------------------------------------------------------------------------------------------ helpers

$StoreName = '.folderlatch-store'

function Get-Parent([string]$P) {
    $trimmed = $P.TrimEnd('\')
    $i = $trimmed.LastIndexOf('\')
    if ($i -lt 0) { return $null }
    if ($i -eq 2) { return $trimmed.Substring(0, 3) }   # X:\
    return $trimmed.Substring(0, $i)
}

function Test-ValidId([string]$Id) { return ($Id -match '^[0-9a-fA-F]{32}$') }

# The old path written in an <id>.origin file: strict UTF-8, one line (optional final CR LF or LF), a full drive-letter
# path below a drive root, no control characters, no "." or ".." parts, not inside a .folderlatch-store. Else $null.
function ConvertFrom-Origin([byte[]]$Bytes) {
    if (-not $Bytes -or $Bytes.Length -eq 0 -or $Bytes.Length -gt 98303) { return $null }
    $strict = New-Object System.Text.UTF8Encoding($false, $true)
    try { $text = $strict.GetString($Bytes) } catch { return $null }
    if ($text.EndsWith("`r`n")) { $text = $text.Substring(0, $text.Length - 2) }
    elseif ($text.EndsWith("`n")) { $text = $text.Substring(0, $text.Length - 1) }
    if ($text.Length -lt 4) { return $null }
    foreach ($c in $text.ToCharArray()) { if ([char]::IsControl($c)) { return $null } }
    if ($text -notmatch '^[A-Za-z]:\\[^\\]') { return $null }
    if ($text.Contains('/') -or $text.EndsWith('\')) { return $null }
    foreach ($part in $text.Substring(3).Split('\')) {
        if ($part -eq '' -or $part -eq '.' -or $part -eq '..' -or $part -ieq $StoreName) { return $null }
    }
    return $text
}

# The deny record <id>.denies: returns @{ Ok; FileIds; LastState }. Ok is $false if it is missing or damaged.
# Decoded leniently: the file ids and keywords are ASCII, so a path line torn in the middle of a multi-byte character (a
# write cut off, or a sharing flicker) never marks the whole record damaged; an invalid byte becomes U+FFFD in that path.
function Read-DenyRecord([string]$RecordPath) {
    $result = @{ Exists = $false; Ok = $false; FileIds = @(); LastState = $null }
    if ([FolderLatchRecovery.Native]::GetAttributes($RecordPath) -lt 0) { return $result }
    $result.Exists = $true
    try { $bytes = [FolderLatchRecovery.Native]::ReadSmallFile($RecordPath, 64MB) } catch { return $result }
    if ($null -eq $bytes) { return $result }
    $lenient = New-Object System.Text.UTF8Encoding($false, $false)
    $text = $lenient.GetString($bytes).TrimStart([char]0xFEFF)
    $lines = $text -split "`r?`n"
    if ($lines.Count -eq 0 -or $lines[0] -ne 'FLDENY 1') { return $result }
    $ids = New-Object System.Collections.Generic.List[string]
    $seen = @{}
    foreach ($line in $lines) {
        if ($line -match '^T [FD] ([0-9a-fA-F]{32}) ') {
            $id = $Matches[1].ToLowerInvariant()
            if (-not $seen.ContainsKey($id)) { $seen[$id] = $true; $ids.Add($id) }
        } elseif ($line.StartsWith('state ')) {
            $result.LastState = $line.Substring(6)
        }
    }
    $result.Ok = $true
    $result.FileIds = $ids.ToArray()
    return $result
}

# What is at a folder's old path: Nothing, OurJunction (to IdFolder), RealFolder or Other.
function Get-AtOldPath([string]$OldPath, [string]$IdFolder) {
    $a = [FolderLatchRecovery.Native]::GetAttributes($OldPath)
    if ($a -lt 0) { return 'Nothing' }
    if (($a -band 0x400) -ne 0) {
        $target = $null
        try { $target = [FolderLatchRecovery.Native]::GetJunctionTarget($OldPath) } catch { }
        if ($target -and [FolderLatchRecovery.Native]::SamePath($target, $IdFolder)) { return 'OurJunction' }
        return 'Other'
    }
    if (($a -band 0x10) -ne 0) { return 'RealFolder' }
    return 'Other'
}

function Test-EmptyFolder([string]$P) {
    try { return ([FolderLatchRecovery.Native]::List($P).Count -eq 0) } catch { return $false }
}

function Format-Count($Items) {
    if ($null -eq $Items) { return '' }
    return "$Items item(s)"
}

function Format-Duration([long]$Milliseconds) {
    $s = [Math]::Round($Milliseconds / 1000.0, 1)
    if ($s -lt 60) { return "$s s" }
    $m = [Math]::Floor($s / 60)
    return "$m min $([Math]::Round($s - 60 * $m)) s"
}

# ---- FolderLatch's settings files and its "start with Windows" entry

function Get-RunKeyValue {
    if ($TestSkipRunKey) { return $null }
    try {
        $v = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'FolderLatch' -ErrorAction Stop).FolderLatch
        return $v
    } catch { return $null }
}

function Get-RunKeyExe {
    $v = Get-RunKeyValue
    if ($v -and $v -match '^\s*"([^"]+)"') { return $Matches[1] }
    if ($v -and $v -match '^\s*(\S+\.exe)') { return $Matches[1] }
    return $null
}

function Get-SettingsFiles {
    $dirs = New-Object System.Collections.Generic.List[string]
    if ($TestSettingsFolder) { $dirs.Add($TestSettingsFolder) }
    elseif ($env:LOCALAPPDATA) { $dirs.Add((Join-Path $env:LOCALAPPDATA 'FolderLatch')) }
    foreach ($a in @($AppFolder)) { if ($a) { $dirs.Add($a) } }
    if (-not $TestSkipRunKey) {
        $exe = Get-RunKeyExe
        if ($exe) { $dirs.Add((Split-Path -Parent $exe)) }
    }
    $files = New-Object System.Collections.Generic.List[string]
    foreach ($d in ($dirs | Sort-Object -Unique)) {
        foreach ($name in @('folderlatch2.settings.json', 'folderlatch.settings.json', 'folderlatch2.settings.json.tmp', 'folderlatch.settings.json.tmp')) {
            $f = Join-Path $d $name
            if (Test-Path -LiteralPath $f -PathType Leaf) { $files.Add($f) }
        }
        # Copies the app kept of a settings file it could not read (folderlatch2.settings.damaged.json, -2, -3, ...; also
        # the 1.0 name): folder paths in plain text and an old code hash.
        if (Test-Path -LiteralPath $d -PathType Container) {
            foreach ($c in @(Get-ChildItem -LiteralPath $d -Force -File -Filter 'folderlatch*.settings.damaged*.json' -ErrorAction SilentlyContinue)) {
                if ($c.Name -match '^folderlatch2?\.settings\.damaged(-\d+)?\.json$') { $files.Add($c.FullName) }
            }
        }
    }
    return , $files.ToArray()
}

# The folder paths listed in FolderLatch's settings files ("Folders": [{"Path": ...}], and the 0.1 "FolderPath").
# Read only; a file that can't be read or parsed is skipped (the full scan still finds everything).
function Get-SettingsFolderPaths([string[]]$Files) {
    $paths = New-Object System.Collections.Generic.List[string]
    foreach ($f in $Files) {
        try {
            if ((Get-Item -LiteralPath $f -Force).Length -gt 16MB) { continue }
            $json = [System.IO.File]::ReadAllText($f) | ConvertFrom-Json
        } catch {
            Write-Log "quick check: could not read $f ($(Get-ErrorText $_))"
            continue
        }
        if ($null -eq $json -or $json -isnot [System.Management.Automation.PSCustomObject]) { continue }
        $candidates = @()
        $folders = $json.PSObject.Properties['Folders']
        if ($folders) {
            foreach ($entry in @($folders.Value)) {
                if ($entry -is [System.Management.Automation.PSCustomObject] -and $entry.PSObject.Properties['Path']) { $candidates += $entry.PSObject.Properties['Path'].Value }
            }
        }
        $legacy = $json.PSObject.Properties['FolderPath']
        if ($legacy) { $candidates += $legacy.Value }
        foreach ($c in $candidates) {
            if ($c -isnot [string]) { continue }
            $p = ConvertFrom-Origin ([System.Text.Encoding]::UTF8.GetBytes($c))   # same strict rules as an .origin file
            if ($p) { $paths.Add($p) }
        }
    }
    return , $paths.ToArray()
}

function Test-InScope([string]$P, $Roots) {
    foreach ($r in $Roots) {
        if ([FolderLatchRecovery.Native]::SamePath($P, $r) -or [FolderLatchRecovery.Native]::IsInside($P, $r)) { return $true }
    }
    return $false
}

# ------------------------------------------------------------------------------------------------ start

Initialize-Log
Say 'FolderLatch recovery script'
Write-Log ('PowerShell ' + $PSVersionTable.PSVersion + ', command: ' + $MyInvocation.Line)

$running = @(Get-Process -Name 'FolderLatch' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    if (-not $Force) {
        Say 'FolderLatch is running. Exit it first (tray icon, then Exit), then run this script again.' 'Yellow'
        Say '(To run anyway, add -Force. Not recommended: FolderLatch may lock the folders again meanwhile.)'
        exit 2
    }
    Say 'FolderLatch is running; going on because of -Force.' 'Yellow'
}

if (-not ([System.Management.Automation.PSTypeName]'FolderLatchRecovery.Native').Type) {
    Add-Type -TypeDefinition $nativeSource -Language CSharp
}
$FL = [FolderLatchRecovery.Native]

$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$MySid = $identity.User.Value
$IsAdmin = (New-Object System.Security.Principal.WindowsPrincipal($identity)).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
if ($IsAdmin) {
    $notEnabled = $FL::EnablePrivileges()
    Say "Running as administrator (account $($identity.Name))." 'Cyan'
    if ($notEnabled) { Say "Could not enable: $notEnabled" 'Yellow' }
}
Write-Log "User $($identity.Name) $MySid, administrator: $IsAdmin"

# ---- roots to scan
$roots = New-Object System.Collections.Generic.List[string]
if ($Path) {
    # "-Path D:\,E:\" through powershell -File arrives as one string: split it unless such a folder really exists.
    $pathList = New-Object System.Collections.Generic.List[string]
    foreach ($p in $Path) {
        $exists = $false
        try { $exists = $FL::GetAttributes($p) -ge 0 } catch { }
        if ($p.Contains(',') -and -not $exists) {
            foreach ($part in $p.Split(',')) { if ($part.Trim()) { $pathList.Add($part.Trim()) } }
        } else {
            $pathList.Add($p)
        }
    }
    foreach ($p in $pathList) {
        $full = $p
        try {
            if (-not [System.IO.Path]::IsPathRooted($p)) { $full = Join-Path (Get-Location).ProviderPath $p }
            $full = [System.IO.Path]::GetFullPath($full)
        } catch {
            Say "Not a valid path: $p" 'Red'
            exit 2
        }
        if ($full -notmatch '^[A-Za-z]:\\') { Say "Only folders on a local drive (like D:\...) can be scanned: $p" 'Red'; exit 2 }
        if ($full.Length -gt 3) { $full = $full.TrimEnd('\') }
        $a = $FL::GetAttributes($full)
        if ($a -lt 0 -or ($a -band 0x10) -eq 0) { Say "Folder not found: $full  (give the folder that contained the hidden folder, or a drive like D:\)" 'Red'; exit 2 }
        if (($a -band 0x400) -ne 0) { Say "This is a link, not a folder: $full  (give the folder that contains it)" 'Red'; exit 2 }
        $drive = New-Object System.IO.DriveInfo($full.Substring(0, 1))
        if ($drive.DriveFormat -ne 'NTFS') { Say "Not an NTFS drive: $full" 'Red'; exit 2 }
        $roots.Add($full)
    }
} else {
    foreach ($d in [System.IO.DriveInfo]::GetDrives()) {
        try {
            if ($d.DriveType -eq 'Fixed' -and $d.IsReady -and $d.DriveFormat -eq 'NTFS') { $roots.Add($d.RootDirectory.FullName) }
        } catch { }
    }
}
Say ('Scanning: ' + ($roots -join ', '))
Say '(A big drive takes a while. Nothing is changed while scanning; a storage folder''s block is lifted for a moment to read it, and put back.)'

# ------------------------------------------------------------------------------------------------ scan

$findings = New-Object System.Collections.Generic.List[object]

# ---- 1. quick check: the places FolderLatch's settings name, and each drive's root (seconds)
# For each folder listed in a settings file: the storage next to it (<parent>\.folderlatch-store) and a 1.0 lock on the
# folder itself. Only places inside the folders being scanned count. The full scan below still looks everywhere.
$quickStores = 0; $quickV1 = 0
$quickFiles = Get-SettingsFiles
$quickPaths = Get-SettingsFolderPaths $quickFiles
foreach ($f in $quickFiles) { Write-Log "quick check: settings file $f" }
$candidates = New-Object System.Collections.Generic.List[string]
foreach ($p in $quickPaths) { $candidates.Add($FL::Join((Get-Parent $p), $StoreName)) }
foreach ($root in $roots) { $candidates.Add($FL::Join($root.Substring(0, 3), $StoreName)) }
$quickSeen = @{}
foreach ($c in $candidates) {
    $key = $c.ToLowerInvariant()
    if ($quickSeen.ContainsKey($key)) { continue }
    $quickSeen[$key] = $true
    if (-not (Test-InScope $c $roots)) { continue }
    $isStore = $false
    try { $isStore = $FL::IsRealFolder($c) } catch { }
    if ($isStore) { $findings.Add([string[]]@('store', $c)); $quickStores++ }
}
foreach ($p in $quickPaths) {
    if (-not (Test-InScope $p $roots) -or $quickSeen.ContainsKey('v1:' + $p.ToLowerInvariant())) { continue }
    $quickSeen['v1:' + $p.ToLowerInvariant()] = $true
    $isV1 = $false
    try { $isV1 = $FL::IsRealFolder($p) -and $FL::HasV1Deny($p) } catch { }
    if ($isV1) { $findings.Add([string[]]@('v1', $p)); $quickV1++ }
}
Say "Quick check ($($quickFiles.Count) settings file(s), drive roots): $quickStores FolderLatch storage folder(s), $quickV1 1.0 lock(s)."

# ---- 2. full scan: folders only (files are never listed or counted), every drive at the same time (one worker per drive)
$byDrive = [ordered]@{}
foreach ($root in $roots) {
    $d = $root.Substring(0, 1).ToUpperInvariant()
    if (-not $byDrive.Contains($d)) { $byDrive[$d] = New-Object System.Collections.Generic.List[string] }
    $byDrive[$d].Add($root)
}
$jobs = @()
foreach ($d in $byDrive.Keys) {
    $job = New-Object FolderLatchRecovery.ScanJob -ArgumentList @([string[]]$byDrive[$d].ToArray(), [bool]$IsAdmin)
    Write-Log "Scan $($byDrive[$d] -join ', ')"
    $job.Start()
    $jobs += [pscustomobject]@{ Drive = "${d}:"; Job = $job; Reported = $false }
}
while ($true) {
    $pending = @($jobs | Where-Object { -not $_.Job.Done })
    $k = 0
    foreach ($j in $jobs) {
        $k++
        if ($j.Job.Done) {
            if (-not $j.Reported) {
                $j.Reported = $true
                Write-Progress -Id $k -Activity "Looking for hidden folders on $($j.Drive)" -Completed
                Say "  $($j.Drive) scanned in $(Format-Duration $j.Job.ElapsedMs) ($($j.Job.DirsSoFar) folders)"
            }
            continue
        }
        Write-Progress -Id $k -Activity "Looking for hidden folders on $($j.Drive)" -Status "$($j.Job.DirsSoFar) folders checked" -CurrentOperation $j.Job.Current
    }
    if ($pending.Count -eq 0) { break }
    [void]$pending[0].Job.Wait(250)
}
foreach ($j in $jobs) {
    foreach ($e in $j.Job.Errors) { Say "Could not scan $e" 'Red' }
    foreach ($f in $j.Job.Found) { $findings.Add($f) }
}

# Items: one per folder to put back or to report.
#   Kind: V2Locked, V2Unlocked, Migrating, V1, Leftover, Skip
$items = New-Object System.Collections.Generic.List[object]
$stores = New-Object System.Collections.Generic.List[object]
$unreadable = New-Object System.Collections.Generic.List[string]
$seenStores = @{}
$seenV1 = @{}

function New-Item2([string]$Kind, [string]$OldPath) {
    return [pscustomobject]@{
        Kind = $Kind; Path = $OldPath; Store = $null; Id = $null; IdFolder = $null; Problem = $null; NeedsAdmin = $false
        Items = $null; Record = $null; Sweep = $false; Status = 'Found'; Note = $null; StoreInfo = $null; EmptyAtPath = $false
    }
}

function Open-StoreForReading($Store) {
    # Returns $true if the store can be listed now. Lifts its deny (non-admin) and remembers to put it back.
    if ($IsAdmin) { return $true }   # backup privilege: listing and reading need no change
    try {
        if ($FL::HasV2Deny($Store.Path, 1)) {
            if ($FL::SetV2Deny($Store.Path, 1, $false)) { $Store.DenyLifted = $true }
        }
        return $true
    } catch {
        if ((Get-ErrorCode $_) -eq 5) { $Store.NeedsAdmin = $true; return $false }
        $Store.Problem = Get-ErrorText $_
        return $false
    }
}

function Close-StoreAfterReading($Store) {
    if ($Store.DenyLifted) {
        try { [void]$FL::SetV2Deny($Store.Path, 1, $true); $Store.DenyLifted = $false } catch { Say "Could not put the block back on $($Store.Path): $(Get-ErrorText $_)" 'Yellow' }
    }
}

foreach ($f in $findings) {
    switch ($f[0]) {
        'unreadable' { $unreadable.Add($f[1]) }
        'v1' {
            if ($seenV1.ContainsKey($f[1].ToLowerInvariant())) { break }
            $seenV1[$f[1].ToLowerInvariant()] = $true
            $item = New-Item2 'V1' $f[1]
            if (-not $IsAdmin) {
                try { if (-not $FL::CanWriteDac($f[1])) { $item.NeedsAdmin = $true } } catch { $item.Problem = Get-ErrorText $_ }
            }
            $items.Add($item)
        }
        'store' {
            if ($seenStores.ContainsKey($f[1].ToLowerInvariant())) { break }
            $seenStores[$f[1].ToLowerInvariant()] = $true
            $stores.Add([pscustomobject]@{ Path = $f[1]; Parent = (Get-Parent $f[1]); NeedsAdmin = $false; Problem = $null; DenyLifted = $false; Others = @(); Items = @() })
        }
    }
}

foreach ($store in $stores) {
    $readable = Open-StoreForReading $store
    try {
        if (-not $readable) {
            $owner = $FL::GetOwner($store.Path)
            $item = New-Item2 'Skip' $null
            $item.Store = $store.Path
            $item.StoreInfo = $store
            $item.NeedsAdmin = $store.NeedsAdmin
            if ($store.NeedsAdmin) {
                $item.Problem = 'FolderLatch storage that belongs to another (or a deleted) Windows account' + $(if ($owner) { " ($owner)" } else { '' }) + '. Run this script as administrator to read it.'
            } else {
                $item.Problem = "FolderLatch storage that can't be read: $($store.Problem)"
            }
            $items.Add($item)
            continue
        }

        $entries = $FL::List($store.Path)
        $idFolders = @{}; $origins = @{}; $records = @{}; $others = New-Object System.Collections.Generic.List[string]
        foreach ($e in $entries) {
            $kind = $e.Substring(0, 1); $name = $e.Substring(2)
            if ($kind -eq 'D' -and (Test-ValidId $name)) { $idFolders[$name.ToLowerInvariant()] = $name; continue }
            if ($kind -eq 'F' -and $name -match '^([0-9a-fA-F]{32})\.origin$') { $origins[$Matches[1].ToLowerInvariant()] = $name; continue }
            if ($kind -eq 'F' -and $name -match '^([0-9a-fA-F]{32})\.denies$') { $records[$Matches[1].ToLowerInvariant()] = $name; continue }
            $others.Add($name)
        }
        $store.Others = $others.ToArray()

        $ids = @($idFolders.Keys) + @($origins.Keys) + @($records.Keys) | Sort-Object -Unique
        $storeItems = New-Object System.Collections.Generic.List[object]
        foreach ($id in $ids) {
            $idFolder = if ($idFolders.ContainsKey($id)) { $FL::Join($store.Path, $idFolders[$id]) } else { $FL::Join($store.Path, $id) }
            $hasIdFolder = $idFolders.ContainsKey($id)
            $oldPath = $null; $originProblem = $null
            if ($origins.ContainsKey($id)) {
                try {
                    $oldPath = ConvertFrom-Origin ($FL::ReadSmallFile($FL::Join($store.Path, $origins[$id]), 98303))
                    if (-not $oldPath) { $originProblem = "its note of the old path ($id.origin) is damaged" }
                } catch {
                    $originProblem = "its note of the old path ($id.origin) can't be read: $(Get-ErrorText $_)"
                }
            } else {
                $originProblem = "its note of the old path ($id.origin) is missing"
            }
            if ($oldPath -and -not [FolderLatchRecovery.Native]::SamePath((Get-Parent $oldPath), $store.Parent)) {
                $originProblem = "its note of the old path names a folder that is not next to this storage ($oldPath)"
                $oldPath = $null
            }

            $item = New-Item2 'Skip' $oldPath
            $item.Store = $store.Path; $item.Id = $id; $item.IdFolder = $idFolder; $item.StoreInfo = $store
            $recordPath = $FL::Join($store.Path, "$id.denies")
            if ($records.ContainsKey($id)) { $recordPath = $FL::Join($store.Path, $records[$id]) }

            if (-not $hasIdFolder) {
                if (-not $oldPath) {
                    $item.Kind = 'Leftover'
                    $item.Note = 'leftover notes of a folder that is no longer in the storage'
                    $item.Problem = $originProblem
                } elseif ($FL::IsRealFolder($oldPath)) {
                    $item.Kind = 'Leftover'
                    $item.Note = 'already back at its path; only FolderLatch''s leftovers remain'
                    $item.Record = Read-DenyRecord $recordPath
                } else {
                    $item.Problem = "the folder is not in FolderLatch's storage and not at its old path; nothing to put back"
                }
                $storeItems.Add($item)
                continue
            }

            if ($originProblem) {
                $item.Problem = $originProblem + ". It is left where it is: $idFolder"
                $storeItems.Add($item)
                continue
            }

            $at = Get-AtOldPath $oldPath $idFolder
            $emptyAtPath = $false
            if ($at -eq 'RealFolder' -or $at -eq 'Other') {
                if ($at -eq 'RealFolder' -and (Test-EmptyFolder $idFolder)) {
                    $item.Kind = 'Leftover'
                    $item.Note = 'already back at its path; only FolderLatch''s leftovers remain'
                    $item.Record = Read-DenyRecord $recordPath
                    $storeItems.Add($item)
                    continue
                } elseif ($at -eq 'RealFolder' -and (Test-EmptyFolder $oldPath)) {
                    # An EMPTY folder at the path (e.g. a link FolderLatch was making when it was stopped): you run this
                    # script to put everything back, so it is removed (only if still empty, checked again just before) and
                    # the folder is put back there. Listed before the one question.
                    $emptyAtPath = $true
                } else {
                    $item.Problem = "something else is now at its old path. Your folder is left where it is: $idFolder"
                    $storeItems.Add($item)
                    continue
                }
            }

            $migrating = $false
            try { $migrating = $FL::HasV1Deny($idFolder) } catch { }
            if ($migrating) { $item.Kind = 'Migrating' }
            elseif ($at -eq 'OurJunction') { $item.Kind = 'V2Unlocked' }
            else { $item.Kind = 'V2Locked' }
            $item.EmptyAtPath = $emptyAtPath
            $item.Record = Read-DenyRecord $recordPath
            # Sweep (check every item inside) when the list of blocked files can't be used: any 2.0 kind whose record
            # exists but is damaged, and a locked folder without one. The record is deleted only after the sweep.
            if (-not $item.Record.Ok -and ($item.Record.Exists -or $item.Kind -eq 'V2Locked')) {
                $item.Sweep = $true
                $item.Note = 'its list of blocked files is ' + $(if ($item.Record.Exists) { 'damaged' } else { 'missing' }) + '; every item inside will be checked (slower)'
            }
            if ($emptyAtPath) {
                $emptyNote = 'an EMPTY folder is at its old path; it is removed (only if still empty) and your folder put back there'
                $item.Note = if ($item.Note) { "$emptyNote; $($item.Note)" } else { $emptyNote }
            }
            if ($store.NeedsAdmin) { $item.NeedsAdmin = $true }
            elseif (-not $IsAdmin) {
                try { if (-not $FL::CanWriteDac($idFolder)) { $item.NeedsAdmin = $true } } catch { }
            }
            if ($item.Kind -eq 'V2Unlocked') {
                try { $c = $FL::CountItems($idFolder); if ($c[1] -eq 0) { $item.Items = $c[0] } } catch { }
            }
            $storeItems.Add($item)
        }

        # Two storage folders that claim the same old path: never guess.
        $groups = $storeItems | Where-Object { $_.Path -and $_.Kind -ne 'Leftover' } | Group-Object { $_.Path.ToLowerInvariant() } | Where-Object { $_.Count -gt 1 }
        foreach ($g in $groups) {
            foreach ($dup in $g.Group) {
                $dup.Kind = 'Skip'
                $dup.Problem = "$($g.Count) storage folders claim this same old path; none is moved. Yours is in: $($dup.IdFolder)"
            }
        }

        $store.Items = $storeItems.ToArray()
        foreach ($i in $storeItems) { $items.Add($i) }
    } finally {
        Close-StoreAfterReading $store
    }
}

# A 1.0-locked folder whose conversion had just started (an .origin for it, not moved yet) is "mid-conversion".
foreach ($v1 in @($items | Where-Object { $_.Kind -eq 'V1' })) {
    if (@($items | Where-Object { $_.Kind -eq 'Leftover' -and $_.Path -and [FolderLatchRecovery.Native]::SamePath($_.Path, $v1.Path) }).Count -gt 0) {
        $v1.Note = 'mid-conversion from FolderLatch 1.0 (not moved yet)'
    }
}

# ------------------------------------------------------------------------------------------------ report

$kindText = @{
    V2Locked = 'FolderLatch 2.0, locked (hidden)'
    V2Unlocked = 'FolderLatch 2.0, unlocked (a link at its path)'
    Migrating = 'mid-conversion from FolderLatch 1.0'
    V1 = 'FolderLatch 1.0 lock'
    Leftover = 'leftovers only'
}

$toRestore = @($items | Where-Object { $_.Kind -in @('V2Locked', 'V2Unlocked', 'Migrating', 'V1') })
$leftovers = @($items | Where-Object { $_.Kind -eq 'Leftover' })
$skipped = @($items | Where-Object { $_.Kind -eq 'Skip' })
$needAdmin = @($toRestore | Where-Object { $_.NeedsAdmin }) + @($skipped | Where-Object { $_.NeedsAdmin })

Say ''
if ($toRestore.Count -eq 0 -and $skipped.Count -eq 0 -and $leftovers.Count -eq 0) {
    Say 'No folders hidden by FolderLatch were found.' 'Green'
} else {
    Say "Found $($toRestore.Count) folder(s) to put back:" 'Cyan'
    $n = 0
    foreach ($i in $toRestore) {
        $n++
        $line = "  $n. $($i.Path)"
        Say $line
        $details = @($kindText[$i.Kind])
        if ($null -ne $i.Items) { $details += (Format-Count $i.Items) }
        if ($i.NeedsAdmin) { $details += 'needs administrator' }
        Say ('     ' + ($details -join ' - '))
        if ($i.Note) { Say "     note: $($i.Note)" }
        if ($i.IdFolder) { Write-Log "     stored in $($i.IdFolder)" }
    }
    if ($leftovers.Count -gt 0) {
        Say "Leftovers of FolderLatch to clean up (no folder to move): $($leftovers.Count)" 'Cyan'
        foreach ($i in $leftovers) { Say "  - $(if ($i.Path) { $i.Path } else { $i.IdFolder }): $($i.Note)" }
    }
    if ($skipped.Count -gt 0) {
        Say "Will NOT be changed ($($skipped.Count)):" 'Yellow'
        foreach ($i in $skipped) {
            $where = if ($i.Path) { $i.Path } elseif ($i.IdFolder) { $i.IdFolder } else { $i.Store }
            Say "  - $where" 'Yellow'
            Say "     $($i.Problem)" 'Yellow'
        }
    }
}
if ($unreadable.Count -gt 0) {
    Say "Couldn't check $($unreadable.Count) folder(s) (no permission; not FolderLatch's as far as can be seen; nothing is changed there):"
    $shown = 0
    foreach ($u in $unreadable) {
        if ($shown -lt 15) { Say "  - $u" } else { Write-Log "  - $u" }
        $shown++
    }
    if ($unreadable.Count -gt 15) { Say "  ... and $($unreadable.Count - 15) more (see the log)" }
}

# ------------------------------------------------------------------------------------------------ settings and start-up entry

$settingsFiles = Get-SettingsFiles
$runValue = Get-RunKeyValue

# ------------------------------------------------------------------------------------------------ ask once

$doRestore = $false
$doSettings = $false
$whatIf = [bool]$WhatIfPreference
$restorable = @($toRestore | Where-Object { -not $_.NeedsAdmin -or $IsAdmin })

Say ''
if ($restorable.Count -gt 0 -or $leftovers.Count -gt 0) {
    Say 'Putting back moves each folder to its old path as a normal folder and removes FolderLatch''s blocks, links and'
    Say 'storage folders. Your files are not changed. Afterwards FolderLatch''s settings and its start-up entry are removed'
    Say '(a copy of the settings is kept in your TEMP folder), unless something was left behind.'
    if ($whatIf) {
        $doRestore = $true
    } else {
        $question = "Put all $($restorable.Count) folder(s) back?"
        if ($restorable.Count -eq 0) { $question = 'Clean up FolderLatch''s leftovers?' }
        $doRestore = Get-Answer $question
    }
    if (-not $doRestore) { Say 'Nothing was changed.' }
} elseif ($toRestore.Count -eq 0 -and $skipped.Count -eq 0 -and ($settingsFiles.Count -gt 0 -or $runValue)) {
    if ($whatIf) { $doSettings = $true }
    else { $doSettings = Get-Answer 'Remove FolderLatch''s settings and start-up entry, so nothing of it is left?' }
}

# ------------------------------------------------------------------------------------------------ put back

$results = New-Object System.Collections.Generic.List[object]
$progressItems = [Action[long]] { param($count) Write-Progress -Activity 'Updating permissions' -Status "$count items done" }

function Invoke-OwnStore($Store) {
    # Administrator only: make this account the owner of the store (the store itself, never what is in it).
    if ($IsAdmin -and $FL::GetOwner($Store) -ne $MySid) {
        if ($FL::SetOwner($Store, $MySid)) { Write-Log "owner set: $Store" }
    }
}

function Restore-V1($Item) {
    $p = $Item.Path
    # Administrator only: make this account the owner of the folder itself (not of anything inside).
    if ($IsAdmin -and $FL::GetOwner($p) -ne $MySid) {
        if ($FL::SetOwner($p, $MySid)) { Write-Log "owner set: $p" }
    }
    Say "  Removing the 1.0 block (Windows updates every item inside; minutes for a big folder)..."
    $r = $FL::ResetRemovingOldLock($p, $progressItems)
    Write-Progress -Activity 'Updating permissions' -Completed
    if (($FL::GetAttributes($p) -band 6) -eq 6) { [void]$FL::ClearHiddenSystem($p) }   # Hidden + System: what the 1.0 lock set
    Write-Log "  tree reset: $($r[0]) items, $($r[1]) failed"
    if ($r[1] -gt 0) {
        throw "$($r[1]) item(s) inside could not be updated (they may belong to another account). See docs/RECOVERY.md section 4."
    }
}

function Restore-V2($Item) {
    $store = $Item.Store; $idFolder = $Item.IdFolder; $oldPath = $Item.Path

    $at = Get-AtOldPath $oldPath $idFolder
    $emptyListed = $Item.EmptyAtPath -and $at -eq 'RealFolder' -and (Test-EmptyFolder $oldPath)
    if ($at -ne 'Nothing' -and $at -ne 'OurJunction' -and -not $emptyListed) {
        $Item.Status = 'Skipped'
        $Item.Problem = "something else is now at its old path. Your folder is left where it is: $idFolder"
        return
    }

    if ($IsAdmin) {
        Invoke-OwnStore $store
        if ($FL::GetOwner($idFolder) -ne $MySid) { if ($FL::SetOwner($idFolder, $MySid)) { Write-Log "owner set: $idFolder" } }
        if ($Item.Record -and $Item.Record.Ok -and $Item.Record.FileIds.Count -gt 0) {
            $o = $FL::SetTargetOwners($idFolder, [string[]]$Item.Record.FileIds, $MySid)
            Write-Log "  owners of blocked files: $($o[0]) changed, $($o[1]) skipped, $($o[2]) failed"
        }
    }

    # 1. the blocks on single files and subfolders (by file ID, only inside the folder)
    if ($Item.Record -and $Item.Record.Ok -and $Item.Record.FileIds.Count -gt 0) {
        $r = $FL::LiftTargets($idFolder, [string[]]$Item.Record.FileIds)
        Write-Log "  blocked files: $($r[0]) unblocked, $($r[1]) unchanged, $($r[2]) gone, $($r[3]) outside, $($r[4]) failed"
        if ($r[4] -gt 0) { throw "$($r[4]) blocked file(s) inside could not be unblocked; the folder stays where it is: $idFolder" }
    }

    # 2. the store's block (so the folder can be moved out) and the 1.0 block of a half-converted folder
    if ($FL::HasV2Deny($store, 1)) { [void]$FL::SetV2Deny($store, 1, $false) }
    $Item.StoreInfo.DenyLifted = $false
    if ($Item.Kind -eq 'Migrating') {
        Say '  Removing the 1.0 block (Windows updates every item inside; minutes for a big folder)...'
        $t = $FL::ResetRemovingOldLock($idFolder, $progressItems)
        Write-Progress -Activity 'Updating permissions' -Completed
        Write-Log "  tree reset: $($t[0]) items, $($t[1]) failed"
        if ($t[1] -gt 0) { throw "$($t[1]) item(s) inside could not be updated; the folder stays where it is: $idFolder" }
    }

    # 3. the folder's own block. Hidden is the folder's own attribute (FolderLatch 2.0 never sets it) and stays; only Hidden +
    # System BOTH set come from a 1.0 lock (a conversion that stopped half-way) and are cleared. Read-only is never touched.
    [void]$FL::SetV2Deny($idFolder, 1, $false)
    if (($FL::GetAttributes($idFolder) -band 6) -eq 6) { [void]$FL::ClearHiddenSystem($idFolder) }
    if ($Item.Kind -ne 'Migrating' -and $FL::HasStaleV1Inside($idFolder)) {
        Say '  A conversion from 1.0 stopped half-way; finishing the permissions inside...'
        $t = $FL::ResetRemovingOldLock($idFolder, $progressItems)
        Write-Progress -Activity 'Updating permissions' -Completed
        Write-Log "  tree reset (stale 1.0 blocks): $($t[0]) items, $($t[1]) failed"
        if ($t[1] -gt 0) { throw "$($t[1]) item(s) inside could not be updated; the folder stays where it is: $idFolder" }
    }
    if ($Item.Sweep) {
        Say '  Checking every item inside for FolderLatch blocks (the list of blocked files is lost)...'
        $s = $FL::SweepV2Denies($idFolder, $progressItems)
        Write-Progress -Activity 'Updating permissions' -Completed
        Write-Log "  sweep: $($s[0]) items, $($s[1]) blocks removed, $($s[2]) failed"
        if ($s[2] -gt 0) { throw "$($s[2]) item(s) inside could not be checked; the folder stays where it is: $idFolder" }
    }

    # 4. FolderLatch's links to the folder: the one at the old path, and extra ones in the same parent folder
    $parent = Get-Parent $oldPath
    foreach ($e in $FL::List($parent)) {
        if ($e.Substring(0, 1) -ne 'J') { continue }
        $link = $FL::Join($parent, $e.Substring(2))
        if ([FolderLatchRecovery.Native]::SamePath($link, $oldPath)) { continue }
        $target = $null
        try { $target = $FL::GetJunctionTarget($link) } catch { }
        if ($target -and [FolderLatchRecovery.Native]::SamePath($target, $idFolder)) {
            $FL::RemoveJunction($link, $idFolder); Write-Log "  extra link removed: $link"
        }
    }
    $removedLink = $false
    $at = Get-AtOldPath $oldPath $idFolder
    if ($at -eq 'OurJunction') {
        $FL::RemoveJunction($oldPath, $idFolder); $removedLink = $true
    } elseif ($at -eq 'RealFolder' -and $emptyListed) {
        # The EMPTY folder listed before the question: checked again right now; RemoveDirectory fails if anything is inside.
        if (-not (Test-EmptyFolder $oldPath) -or -not $FL::RemoveEmptyFolder($oldPath)) {
            throw "something was put into the empty folder at its old path meanwhile; it is left alone. Your folder is unblocked and stays in: $idFolder"
        }
        Write-Log "  empty folder at the old path removed: $oldPath"
    } elseif ($at -ne 'Nothing') {
        throw "something else is now at its old path. Your folder is unblocked and stays in: $idFolder"
    }

    # 5. move the folder back (same drive: a rename; never overwrites)
    try {
        $FL::MoveFolder($idFolder, $oldPath)
    } catch {
        $why = Get-ErrorText $_
        if ($removedLink) { try { $FL::CreateJunction($oldPath, $idFolder) } catch { } }
        throw "could not move it back ($why). Close programs and Explorer windows that use it, then run the script again. It is unblocked and stays in: $idFolder"
    }

    # 6. FolderLatch's own notes
    [void]$FL::DeleteOneFile($FL::Join($store, "$($Item.Id).origin"))
    [void]$FL::DeleteOneFile($FL::Join($store, "$($Item.Id).denies"))
}

function Clear-Leftover($Item) {
    $store = $Item.Store
    if ($IsAdmin) { Invoke-OwnStore $store }
    if ($FL::HasV2Deny($store, 1)) { [void]$FL::SetV2Deny($store, 1, $false) }
    $Item.StoreInfo.DenyLifted = $false
    if ($Item.Path -and $FL::IsRealFolder($Item.Path)) {
        if ($Item.Record -and $Item.Record.Ok -and $Item.Record.FileIds.Count -gt 0) {
            $r = $FL::LiftTargets($Item.Path, [string[]]$Item.Record.FileIds)
            Write-Log "  blocked files: $($r[0]) unblocked, $($r[1]) unchanged, $($r[2]) gone, $($r[3]) outside, $($r[4]) failed"
            if ($r[4] -gt 0) { throw "$($r[4]) blocked file(s) could not be unblocked" }
        }
        if (-not $FL::HasV1Deny($Item.Path)) { [void]$FL::SetV2Deny($Item.Path, 1, $false) }
    }
    if ($FL::IsRealFolder($Item.IdFolder)) {
        [void]$FL::SetV2Deny($Item.IdFolder, 1, $false)
        if (-not $FL::RemoveEmptyFolder($Item.IdFolder)) { throw "FolderLatch's storage still holds files of this folder: $($Item.IdFolder). Move them back by hand." }
    }
    [void]$FL::DeleteOneFile($FL::Join($store, "$($Item.Id).origin"))
    [void]$FL::DeleteOneFile($FL::Join($store, "$($Item.Id).denies"))
}

function Close-Store($Store) {
    # Removes the store if nothing is left in it; otherwise puts its block back.
    if (-not $FL::IsRealFolder($Store.Path)) { return }
    $left = @()
    try { $left = @($FL::List($Store.Path)) } catch { return }
    if ($left.Count -eq 0) {
        [void]$FL::ClearHiddenSystem($Store.Path)
        if ($FL::RemoveEmptyFolder($Store.Path)) { Write-Log "storage removed: $($Store.Path)"; return }
    }
    if (-not $FL::HasV2Deny($Store.Path, 1)) { [void]$FL::SetV2Deny($Store.Path, 1, $true) }
    Write-Log "storage kept (still holds $($left.Count) item(s)): $($Store.Path)"
}

if ($doRestore -and $TestCreateBeforePutBack -and $Path -and @($Path | Where-Object { [FolderLatchRecovery.Native]::IsInside([IO.Path]::GetFullPath($TestCreateBeforePutBack), [IO.Path]::GetFullPath($_)) }).Count -gt 0) {
    [IO.File]::WriteAllText($TestCreateBeforePutBack, '')
}

if ($doRestore) {
    $order = @($toRestore | Where-Object { $_.Kind -eq 'V1' }) + @($toRestore | Where-Object { $_.Kind -ne 'V1' }) + $leftovers
    $n = 0
    foreach ($item in $order) {
        $n++
        $label = if ($item.Path) { $item.Path } else { $item.IdFolder }
        if ($item.NeedsAdmin -and -not $IsAdmin) {
            $item.Status = 'NeedsAdmin'
            continue
        }
        if (-not $PSCmdlet.ShouldProcess($label, $(if ($item.Kind -eq 'Leftover') { 'Clean up FolderLatch leftovers' } else { 'Put back as a normal folder' }))) {
            $item.Status = 'WhatIf'
            if ($whatIf) { Say "  -WhatIf: would $(if ($item.Kind -eq 'Leftover') { 'clean up' } else { 'put back' }): $label" }
            continue
        }
        Say "[$n/$($order.Count)] $label"
        Write-Log "  kind $($item.Kind), store $($item.Store), id $($item.Id)"
        try {
            switch ($item.Kind) {
                'V1' { Restore-V1 $item }
                'Leftover' { Clear-Leftover $item }
                default { Restore-V2 $item }
            }
            if ($item.Status -eq 'Found') {
                $item.Status = 'Done'
                if ($item.Kind -ne 'Leftover' -and $FL::IsRealFolder($item.Path)) {
                    $c = $FL::CountItems($item.Path)
                    $item.Items = $c[0]
                    Say "  done ($($c[0]) item(s))" 'Green'
                } else {
                    Say '  done' 'Green'
                }
            } else {
                Say "  skipped: $($item.Problem)" 'Yellow'
            }
        } catch {
            $item.Status = 'Failed'
            $item.Problem = Get-ErrorText $_
            Say "  not done: $($item.Problem)" 'Red'
        }
    }
    if (-not $whatIf) {
        foreach ($store in $stores) {
            if ($store.NeedsAdmin -and -not $IsAdmin) { continue }
            try { Close-Store $store } catch { Say "Could not tidy up $($store.Path): $(Get-ErrorText $_)" 'Yellow' }
        }
    }
}

# Folders found inside folders that were just put back (a latched folder inside another one) need another run.
$nested = 0
if ($doRestore -and -not $whatIf) {
    foreach ($item in @($toRestore | Where-Object { $_.Status -eq 'Done' -and $_.Path })) {
        try { $nested += @($FL::Scan($item.Path, [bool]$IsAdmin) | Where-Object { $_[0] -ne 'unreadable' }).Count } catch { }
    }
}

# ------------------------------------------------------------------------------------------------ settings clean-up

$leftBehind = @($items | Where-Object { $_.Kind -ne 'Leftover' -and $_.Status -ne 'Done' }).Count + @($leftovers | Where-Object { $_.Status -ne 'Done' }).Count + $nested
if ($doRestore -and $leftBehind -eq 0) { $doSettings = $true }
$settingsRemoved = $false
$backupDir = $null
if ($doSettings -and ($settingsFiles.Count -gt 0 -or $runValue)) {
    if ($PSCmdlet.ShouldProcess('FolderLatch settings and start-up entry', 'Remove (a copy of the settings goes to TEMP)')) {
        try {
            if ($settingsFiles.Count -gt 0) {
                $backupDir = Join-Path $env:TEMP ('FolderLatch-settings-backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
                [void](New-Item -ItemType Directory -Path $backupDir -Force)
                $k = 0
                $list = @()
                foreach ($f in $settingsFiles) {
                    $k++
                    $copy = Join-Path $backupDir ("$k-" + (Split-Path -Leaf $f))
                    Copy-Item -LiteralPath $f -Destination $copy -Force
                    $list += "$k-$(Split-Path -Leaf $f)  <-  $f"
                }
                [System.IO.File]::WriteAllLines((Join-Path $backupDir 'where-from.txt'), [string[]]$list, $script:Utf8Bom)
                foreach ($f in $settingsFiles) { Remove-Item -LiteralPath $f -Force; Write-Log "settings removed: $f" }
                $appData = if ($TestSettingsFolder) { $TestSettingsFolder } elseif ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'FolderLatch' } else { $null }
                if ($appData -and (Test-Path -LiteralPath $appData -PathType Container) -and @(Get-ChildItem -LiteralPath $appData -Force).Count -eq 0) {
                    Remove-Item -LiteralPath $appData -Force
                }
            }
            if ($runValue -and -not $TestSkipRunKey) {
                Remove-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'FolderLatch' -ErrorAction Stop
                Write-Log "start-up entry removed: $runValue"
            }
            $settingsRemoved = $true
        } catch {
            Say "Could not remove FolderLatch's settings: $(Get-ErrorText $_)" 'Yellow'
        }
    }
}

# ------------------------------------------------------------------------------------------------ summary

Say ''
Say 'Summary' 'Cyan'
$done = @($toRestore | Where-Object { $_.Status -eq 'Done' })
$failed = @($toRestore | Where-Object { $_.Status -eq 'Failed' -or $_.Status -eq 'Skipped' })
$adminLeft = @($items | Where-Object { $_.NeedsAdmin -and -not $IsAdmin })
if ($whatIf) {
    Say "  -WhatIf: nothing was changed. $($toRestore.Count) folder(s) would be put back."
} elseif (-not $doRestore -and -not $doSettings) {
    Say "  Nothing was changed. Found: $($toRestore.Count) folder(s) to put back, $($skipped.Count) to leave as they are."
} else {
    Say "  Put back: $($done.Count) folder(s)" $(if ($done.Count -gt 0) { 'Green' } else { '' })
    foreach ($i in $done) { Say "    $($i.Path)  ($(Format-Count $i.Items))" }
    $leftDone = @($leftovers | Where-Object { $_.Status -eq 'Done' })
    if ($leftDone.Count -gt 0) { Say "  Leftovers cleaned up: $($leftDone.Count)" }
    if ($failed.Count -gt 0) {
        Say "  Not done: $($failed.Count)" 'Red'
        foreach ($i in $failed) { Say "    $($i.Path): $($i.Problem)" 'Red' }
    }
}
$leftAsIs = @($skipped | Where-Object { -not $_.NeedsAdmin })
if ($leftAsIs.Count -gt 0) {
    Say "  Left as they are: $($leftAsIs.Count) (see above; move them by hand, docs/RECOVERY.md)" 'Yellow'
    foreach ($i in $leftAsIs) {
        $where = if ($i.IdFolder) { $i.IdFolder } else { $i.Store }
        Say "    $where" 'Yellow'
    }
}
if ($adminLeft.Count -gt 0) {
    Say "  $($adminLeft.Count) folder(s) belong to another (or a deleted) Windows account. Run this script again as administrator:" 'Yellow'
    Say '    Start, type PowerShell, right-click Windows PowerShell, "Run as administrator", then run the same command.' 'Yellow'
}
if ($nested -gt 0) { Say "  $nested more hidden folder(s) were found inside folders that were just put back. Run the script again." 'Yellow' }
if ($settingsRemoved) {
    Say '  FolderLatch''s settings and start-up entry were removed. FolderLatch is no longer set up.' 'Green'
    if ($backupDir) { Say "  A copy of the settings is in: $backupDir" }
    Say '  If FolderLatch is still installed and you start it, it runs Setup as on a new PC.'
} elseif (($settingsFiles.Count -gt 0) -and -not $whatIf -and ($doRestore -or $doSettings)) {
    Say '  FolderLatch''s settings were kept because something was left behind. If FolderLatch is still installed, the folders'
    Say '  put back show "Needs attention" there after the code: remove them in Settings, or delete its settings file to start fresh.'
}
if ($script:LogPath) { Say "  Log: $($script:LogPath)" }

if (-not $TestAnswer -and -not $whatIf -and [Environment]::UserInteractive -and $Host.Name -eq 'ConsoleHost') {
    [void](Read-Host 'Press Enter to close')
}

if ($adminLeft.Count -gt 0) { exit 3 }
if ($whatIf) { exit 0 }
if (($doRestore -and $leftBehind -gt 0) -or (-not $doRestore -and ($toRestore.Count -gt 0 -or $skipped.Count -gt 0))) { exit 1 }
exit 0
