// Recovery test harness: makes real FolderLatch states with the Debug Core, for tools/recovery/Test-RecoverFolderLatch.ps1.
//
// Usage (every path must be inside a folder that holds the marker file ".folderlatch-bench"; anything else is refused):
//   RecoveryTestHarness unlocked  <folder>                 adopt (v2 unlocked: junction at the path); prints the id folder
//   RecoveryTestHarness locked    <folder> [relative ...]  adopt + lock; the relative paths are "shortcut targets" that get
//                                                          their own recorded deny; prints the id folder
//   RecoveryTestHarness v1        <folder>                 the FolderLatch 1.0 lock (Latch.Lock)
//   RecoveryTestHarness migrating <folder>                 1.0 lock, then migration step M1 (mid-conversion); prints the id folder
//   RecoveryTestHarness migrating-before-move <folder>     1.0 lock, store + origin written, folder not moved yet
//   RecoveryTestHarness state     <folder> <id>            JunctionLatch.GetState
//   RecoveryTestHarness damage-record <folder> <id>        overwrite <id>.denies with garbage (store deny lifted and put back)
//   RecoveryTestHarness tear-record   <folder> <id>        append a target line cut inside a multi-byte character, no line end
//                                                          (store deny lifted and put back)
//   RecoveryTestHarness relink        <folder> <id>        make the junction at the path again (a locked folder whose lock or
//                                                          unlock was cut off: v2 kind "unlocked", record and denies still there)
//   RecoveryTestHarness drop-origin   <folder> <id>        delete <id>.origin (store deny lifted and put back)
//   RecoveryTestHarness write-origin  <folder> <id>        write <id>.origin again (UTF-8, no BOM, CR LF)
//   RecoveryTestHarness hardlink-deny <folder> <id> <relative> <outside>
//                                                          what 2.0.0/2.0.1 left: the file <relative> gets a second name
//                                                          <outside> (its ID then opens under that name), is recorded and
//                                                          denied
//
// It never reads shortcuts, Recent files or jump lists: the scanner is a fake that returns the given paths.
using System.Security.AccessControl;
using System.Security.Principal;
using FolderLatch.Core;

internal static class Program
{
    private const string Marker = ".folderlatch-bench";

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("usage: see Program.cs");
                return 2;
            }

            var path = Path.GetFullPath(args[1]).TrimEnd('\\');
            RequireBench(path);
            switch (args[0])
            {
                case "unlocked":
                {
                    var folder = AdoptedFolder.CreateNew(path);
                    JunctionLatch.Adopt(folder);
                    Console.WriteLine(folder.IdFolder);
                    return 0;
                }

                case "locked":
                {
                    var folder = AdoptedFolder.CreateNew(path);
                    JunctionLatch.Adopt(folder);
                    var report = JunctionLatch.Lock(folder, new ListScanner(args.Skip(2).ToArray()));
                    if (JunctionLatch.GetState(folder) != LatchState.Locked || report.Errors > 0)
                    {
                        Console.Error.WriteLine("lock did not finish: " + JunctionLatch.GetState(folder));
                        return 1;
                    }

                    Console.WriteLine(folder.IdFolder);
                    return 0;
                }

                case "v1":
                    Latch.Lock(path);
                    return 0;

                case "migrating":
                {
                    Latch.Lock(path);
                    var folder = AdoptedFolder.CreateNew(path);
                    JunctionLatch.AdoptLocked(folder);
                    Console.WriteLine(folder.IdFolder);
                    return 0;
                }

                case "migrating-before-move":
                {
                    // 1.0 lock, then migration M1 cut off after the origin file (A1 + A3) and before the rename.
                    Latch.Lock(path);
                    var folder = AdoptedFolder.CreateNew(path);
                    Directory.CreateDirectory(folder.Store);
                    File.SetAttributes(folder.Store, File.GetAttributes(folder.Store) | FileAttributes.Hidden | FileAttributes.System);
                    File.WriteAllText(folder.OriginPath, folder.Path + "\r\n");
                    SetStoreDeny(folder.Store, add: true);
                    Console.WriteLine(folder.IdFolder);
                    return 0;
                }

                case "state":
                    Console.WriteLine(JunctionLatch.GetState(new AdoptedFolder(path, args[2])));
                    return 0;

                case "damage-record":
                {
                    var folder = new AdoptedFolder(path, args[2]);
                    WithStoreOpen(folder.Store, () => File.WriteAllBytes(folder.RecordPath, [0xFF, 0xFE, 0x00, 0x41, 0x0A, 0x54, 0x20, 0x3F]));
                    return 0;
                }

                case "tear-record":
                {
                    var folder = new AdoptedFolder(path, args[2]);
                    var torn = new List<byte>(System.Text.Encoding.ASCII.GetBytes("T F " + new string('0', 31) + "1 " + path + @"\"));
                    torn.AddRange([0xE5, 0x86]); // the first two bytes of a three-byte UTF-8 character
                    WithStoreOpen(folder.Store, () =>
                    {
                        using var stream = new FileStream(folder.RecordPath, FileMode.Append, FileAccess.Write);
                        stream.Write(torn.ToArray());
                    });
                    return 0;
                }

                case "relink":
                {
                    var folder = new AdoptedFolder(path, args[2]);
                    Junction.Create(folder.Path, folder.IdFolder);
                    return 0;
                }

                case "drop-origin":
                {
                    var folder = new AdoptedFolder(path, args[2]);
                    WithStoreOpen(folder.Store, () => File.Delete(folder.OriginPath));
                    return 0;
                }

                case "write-origin":
                {
                    var folder = new AdoptedFolder(path, args[2]);
                    WithStoreOpen(folder.Store, () => File.WriteAllText(folder.OriginPath, folder.Path + "\r\n"));
                    return 0;
                }

                case "hardlink-deny":
                {
                    // What 2.0.0/2.0.1 left: a recorded, denied file target with a second name outside the folder. The inside
                    // name is made again after the outside one, so the file ID opens under the OUTSIDE name.
                    var folder = new AdoptedFolder(path, args[2]);
                    var inside = Path.Combine(folder.IdFolder, args[3]);
                    var outside = Path.GetFullPath(args[4]);
                    RequireBench(outside);
                    Link(outside, inside);
                    File.Delete(inside);
                    Link(inside, outside);
                    using (var handle = FileIds.OpenForMetadata(outside))
                    {
                        var id = FileIds.GetFileId(handle);
                        WithStoreOpen(folder.Store, () =>
                            DenyRecord.AppendTargets(folder.RecordPath, FileIds.GetVolumeGuidPath(outside), [new RecordedTarget(id, false, inside)]));
                    }

                    SetDeny(outside, 0x21, add: true); // the v2 file deny: ReadData | ExecuteFile
                    return 0;
                }

                default:
                    Console.Error.WriteLine("unknown command " + args[0]);
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }

    private static void RequireBench(string path)
    {
        for (var dir = Path.GetDirectoryName(path); dir is not null; dir = Path.GetDirectoryName(dir))
        {
            if (File.Exists(Path.Combine(dir, Marker)))
            {
                return;
            }
        }

        throw new InvalidOperationException("Refused: not inside a folder marked " + Marker);
    }

    /// <summary>Lifts the store's Deny Everyone ReadData, runs <paramref name="action"/>, puts the deny back (first ACE).</summary>
    private static void WithStoreOpen(string store, Action action)
    {
        SetStoreDeny(store, add: false);
        try
        {
            action();
        }
        finally
        {
            SetStoreDeny(store, add: true);
        }
    }

    private static void SetStoreDeny(string store, bool add) => SetDeny(store, 1, add);

    /// <summary>Adds (first ACE) or removes an explicit, non-inherited Deny Everyone with exactly <paramref name="mask"/>.</summary>
    private static void SetDeny(string path, int mask, bool add)
    {
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var raw = new RawSecurityDescriptor(FileIds.GetSecurity(path), 0);
        var acl = raw.DiscretionaryAcl ?? new RawAcl(GenericAcl.AclRevision, 1);
        for (var i = acl.Count - 1; i >= 0; i--)
        {
            if (acl[i] is CommonAce { AceQualifier: AceQualifier.AccessDenied, AceFlags: AceFlags.None } ace
                && ace.AccessMask == mask && ace.SecurityIdentifier.Equals(everyone))
            {
                acl.RemoveAce(i);
            }
        }

        if (add)
        {
            acl.InsertAce(0, new CommonAce(AceFlags.None, AceQualifier.AccessDenied, mask, everyone, false, null));
        }

        raw.DiscretionaryAcl = acl;
        var bytes = new byte[raw.BinaryLength];
        raw.GetBinaryForm(bytes, 0);
        FileIds.SetSecurity(path, bytes);
    }

    private static void Link(string newName, string existing)
    {
        if (!CreateHardLinkW(newName, existing, IntPtr.Zero))
        {
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "Could not link " + newName);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
#pragma warning disable SYSLIB1054 // test aid
    private static extern bool CreateHardLinkW(string newName, string existing, IntPtr security);
#pragma warning restore SYSLIB1054

    /// <summary>A fake shortcut scanner: "finds" the given relative paths inside each real folder root.</summary>
    private sealed class ListScanner(string[] relativePaths) : IShortcutScanner
    {
        public IReadOnlyList<ShortcutTarget> FindTargets(IReadOnlyList<string> realFolderRoots, CancellationToken cancellationToken = default)
        {
            var result = new List<ShortcutTarget>();
            foreach (var root in realFolderRoots)
            {
                foreach (var relative in relativePaths)
                {
                    var full = Path.Combine(root, relative);
                    if (!Path.Exists(full))
                    {
                        throw new FileNotFoundException("Target not found: " + full);
                    }

                    using var handle = FileIds.OpenForMetadata(full);
                    result.Add(new ShortcutTarget(FileIds.GetVolumeGuidPath(full), FileIds.GetFileId(handle),
                        FileIds.GetFinalPath(handle), FileIds.IsDirectory(handle)));
                }
            }

            return result;
        }
    }
}
