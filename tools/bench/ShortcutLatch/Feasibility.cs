using System.ComponentModel;
using System.Security.Cryptography;
using static Cli;

namespace ShortcutLatch;

/// <summary>Feasibility checks a–c on a throw-away folder: prints works / doesn't with error codes.</summary>
internal static class Feasibility
{
    public static int Run(string root)
    {
        var dir = Path.Combine(root, "feas");
        if (Directory.Exists(dir))
        {
            throw new InvalidOperationException("feas folder exists; run cleanup first");
        }

        var data = Path.Combine(dir, "data");
        var via = Path.Combine(dir, "via");
        var sub = Path.Combine(data, "sub");
        Directory.CreateDirectory(sub);
        var file = Path.Combine(sub, "file.txt");
        File.WriteAllText(file, "feas");
        Native.CreateJunction(via, data);
        Console.WriteLine($"== Feasibility on {char.ToUpperInvariant(root[0])}: ({dir}) ==");

        try
        {
            A(root, dir, data, sub, file);
            var lnk = B(dir, via, data);
            C(dir, lnk);
        }
        finally
        {
            Native.SetDeny(sub, Latch1.FileMask, add: false);
            Native.RemoveDirectoryOrThrow(via);
            Directory.Delete(dir, recursive: true);
        }

        return 0;
    }

    private static void Report(string what, Func<string> f)
    {
        try
        {
            Console.WriteLine($"  WORKS   {what}: {f()}");
        }
        catch (Win32Exception e)
        {
            Console.WriteLine($"  FAILS   {what}: Win32 {e.NativeErrorCode} (0x{e.NativeErrorCode:X}) {e.Message}");
        }
        catch (Exception e)
        {
            Console.WriteLine($"  FAILS   {what}: {e.GetType().Name} 0x{e.HResult:X8} {e.Message}");
        }
    }

    private static void A(string root, string dir, string data, string sub, string file)
    {
        Console.WriteLine("(a) OpenFileById by object ID, non-elevated");
        Guid oid = Guid.Empty;
        Report("FSCTL_GET_OBJECT_ID on a new file (expect none)", () =>
        {
            using var h = Native.Open(file, Native.FILE_READ_ATTRIBUTES);
            var r = Native.GetObjectId(h, create: false, out var err);
            return r is null ? $"no object id (error {err})" : $"has {r.Value.obj}";
        });
        Report("FSCTL_CREATE_OR_GET_OBJECT_ID with FILE_READ_ATTRIBUTES handle", () =>
        {
            using var h = Native.Open(file, Native.FILE_READ_ATTRIBUTES);
            var r = Native.GetObjectId(h, create: true, out var err) ?? throw new Win32Exception(err);
            oid = r.obj;
            return $"object id {r.obj}, birth vol {r.birthVol}";
        });
        Report("OpenFileById(ObjectIdType), hint = bench root dir handle", () =>
        {
            using var hint = Native.Open(root, Native.FILE_READ_ATTRIBUTES);
            using var h = Native.OpenByObjectId(hint, oid, Native.FILE_READ_ATTRIBUTES);
            return "GetFinalPathNameByHandle = " + Native.FinalPath(h);
        });
        Report("OpenFileById(ObjectIdType), hint = volume root dir handle", () =>
        {
            using var hint = Native.Open(Path.GetPathRoot(root)!, Native.FILE_READ_ATTRIBUTES);
            using var h = Native.OpenByObjectId(hint, oid, Native.FILE_READ_ATTRIBUTES);
            return Native.FinalPath(h);
        });
        FileId fid = default;
        Report("FILE_ID_INFO + OpenFileById(ExtendedFileIdType)", () =>
        {
            using var h0 = Native.Open(file, Native.FILE_READ_ATTRIBUTES);
            fid = Native.GetFileId(h0);
            using var hint = Native.Open(root, Native.FILE_READ_ATTRIBUTES);
            using var h = Native.OpenByFileId(hint, fid, Native.READ_CONTROL | Native.WRITE_DAC);
            return $"{fid} -> {Native.FinalPath(h)} (READ_CONTROL|WRITE_DAC)";
        });

        // Parent folder denied List+Traverse (like a locked id folder, stricter): can we still reach the file by ID?
        Native.SetDeny(sub, Latch1.FileMask, add: true);
        Report("parent denied ReadData|Execute: list parent", () => ProbeList(sub));
        Report("parent denied: OpenFileById(object id) + final path", () =>
        {
            using var hint = Native.Open(root, Native.FILE_READ_ATTRIBUTES);
            using var h = Native.OpenByObjectId(hint, oid, Native.FILE_READ_ATTRIBUTES);
            return Native.FinalPath(h);
        });
        Report("parent denied: OpenFileById(file id) READ_CONTROL|WRITE_DAC, write+remove a deny on the file", () =>
        {
            using var hint = Native.Open(root, Native.FILE_READ_ATTRIBUTES);
            using var h = Native.OpenByFileId(hint, fid, Native.READ_CONTROL | Native.WRITE_DAC);
            var a = Native.SetDeny(h, Latch1.FileMask, add: true);
            var open = ProbeOpen(file);
            var b = Native.SetDeny(h, Latch1.FileMask, add: false);
            return $"added={a} open-while-denied={open} removed={b} open-after={ProbeOpen(file)}";
        });
        Native.SetDeny(sub, Latch1.FileMask, add: false);

        Report("FSCTL_CREATE_OR_GET_OBJECT_ID on a directory", () =>
        {
            using var h = Native.Open(sub, Native.FILE_READ_ATTRIBUTES);
            var r = Native.GetObjectId(h, create: true, out var err) ?? throw new Win32Exception(err);
            using var hint = Native.Open(root, Native.FILE_READ_ATTRIBUTES);
            using var h2 = Native.OpenByObjectId(hint, r.obj, Native.FILE_READ_ATTRIBUTES);
            return $"{r.obj} -> {Native.FinalPath(h2)} isDir={Native.IsDirectory(h2)}";
        });
    }

    private static string B(string dir, string via, string data)
    {
        Console.WriteLine("(b) Reading .lnk files (link made THROUGH the junction, like a user before the lock)");
        var target = Path.Combine(via, "sub", "file.txt");
        var lnk = Path.Combine(dir, "file.lnk");
        var dlnk = Path.Combine(dir, "folder.lnk");
        var nlnk = Path.Combine(dir, "notrack.lnk");
        Report("IShellLink.SetPath + IPersistFile.Save (file)", () => { ShellLinkCom.Create(lnk, target); return lnk; });
        Report("IShellLink.SetPath + IPersistFile.Save (folder)", () => { ShellLinkCom.Create(dlnk, Path.Combine(via, "sub")); return dlnk; });
        Report("IShellLink with SLDF_FORCE_NO_LINKTRACK", () => { ShellLinkCom.Create(nlnk, target, noTrack: true); return nlnk; });

        foreach (var f in new[] { lnk, dlnk, nlnk })
        {
            var name = Path.GetFileName(f);
            Report($"manual MS-SHLLINK parse {name}", () =>
            {
                var l = LinkParser.Parse(File.ReadAllBytes(f)) ?? throw new InvalidDataException("not a link");
                return $"LinkInfo='{l.LinkInfoPath}' IDList='{l.IdListPath}' tracker: machine='{l.Machine}' droid obj={l.DroidObject?.ToString() ?? "none"} birth obj={l.BirthObject?.ToString() ?? "none"} len={l.Length}";
            });
            Report($"IShellLinkW+IPersistFile.Load(STGM_READ)+GetPath(RAWPATH)+CopyDataBlock(tracker) {name}", () =>
            {
                var before = SHA256.HashData(File.ReadAllBytes(f));
                var (raw, tracker) = ShellLinkCom.Read(f);
                var manual = LinkParser.Parse(File.ReadAllBytes(f))!;
                var same = tracker is not null && manual.DroidObject is { } g && tracker.AsSpan(48, 16).SequenceEqual(g.ToByteArray());
                var unchanged = before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(f)));
                return $"raw path='{raw}' tracker block={(tracker is null ? "none" : tracker.Length + " bytes")} matches manual parse={same} link file unchanged={unchanged}";
            });
        }

        Report("tracker object id == FSCTL_GET_OBJECT_ID of the real file", () =>
        {
            var l = LinkParser.Parse(File.ReadAllBytes(lnk))!;
            using var h = Native.Open(Path.Combine(data, "sub", "file.txt"), Native.FILE_READ_ATTRIBUTES);
            var r = Native.GetObjectId(h, create: false, out var err) ?? throw new Win32Exception(err);
            return $"{r.obj == l.DroidObject} ({r.obj})";
        });
        Report("Resolve(NO_UI|NOUPDATE) leaves the .lnk unchanged", () =>
        {
            var before = SHA256.HashData(File.ReadAllBytes(lnk));
            var t0 = File.GetLastWriteTimeUtc(lnk);
            var p = ShellLinkCom.Resolve(lnk);
            return $"resolved='{p}' unchanged={before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(lnk)))} mtime same={t0 == File.GetLastWriteTimeUtc(lnk)}";
        });
        return lnk;
    }

    private static void C(string dir, string lnk)
    {
        Console.WriteLine("(c) Jump lists (SYNTHETIC files in the bench root only)");
        var bytes = File.ReadAllBytes(lnk);
        var auto = Path.Combine(dir, "feas.automaticDestinations-ms");
        var custom = Path.Combine(dir, "feas.customDestinations-ms");
        var work = Path.Combine(dir, "work");
        Report("write synthetic automaticDestinations-ms (StgCreateStorageEx, 2 link streams + DestList)", () =>
        {
            JumpLists.WriteAutomatic(auto, [bytes, bytes]);
            return new FileInfo(auto).Length + " bytes";
        });
        Report("read automaticDestinations-ms, nobody else has it open", () =>
        {
            var links = JumpLists.ReadAutomatic(auto, work, out var how);
            return $"{links.Count} streams via {how}; parsed droid={LinkParser.Parse(links[0])?.DroidObject}";
        });
        Report("read automaticDestinations-ms while another handle holds it open (FileShare.Read, writer)", () =>
        {
            using var hold = new FileStream(auto, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            var links = JumpLists.ReadAutomatic(auto, work, out var how);
            return $"{links.Count} streams via {how}";
        });
        Report("read automaticDestinations-ms while held open with FileShare.ReadWrite", () =>
        {
            using var hold = new FileStream(auto, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var links = JumpLists.ReadAutomatic(auto, work, out var how);
            return $"{links.Count} streams via {how}";
        });
        Report("read automaticDestinations-ms held open with FileShare.None (exclusive writer)", () =>
        {
            using var hold = new FileStream(auto, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            try
            {
                return JumpLists.ReadAutomatic(auto, work, out var how).Count + " via " + how;
            }
            catch (IOException e)
            {
                return $"cannot read at all while exclusively open (0x{e.HResult:X8}): product must retry later";
            }
        });
        Report("write + read synthetic customDestinations-ms (header scan)", () =>
        {
            JumpLists.WriteCustom(custom, [bytes, bytes, bytes]);
            var links = JumpLists.ReadCustom(custom);
            return $"{links.Count} links; first droid={links[0].DroidObject} path='{links[0].LinkInfoPath}'";
        });
        Report("Resolve a jump-list link from memory (IPersistStream + SHCreateMemStream, NO_UI|NOUPDATE)", () =>
            ShellLinkCom.Resolve(JumpLists.ReadCustom(custom)[0].Bytes) ?? "(null)");
        if (Directory.Exists(work))
        {
            Directory.Delete(work, recursive: true);
        }
    }
}
