// JumpListCheck: does the ShortcutLatch prototype's jump-list reader handle REAL Windows-written jump lists?
//
// Uses a throw-away AppUserModelID ("FolderLatch.Bench.JumpListTest") and a throw-away folder; Windows itself writes
// the automatic (SHAddToRecentDocs + SHARD_APPIDINFO) and custom (ICustomDestinationList) jump lists. Reads ONLY the
// jump-list pair that is NEW in both AutomaticDestinations and CustomDestinations (same AppID-hash stem) and NEW
// Recent\*.lnk files named after the test files ("FLJLTest*").
// Every other file in Recent / AutomaticDestinations / CustomDestinations is listed by NAME (plus size + time) only.
// Results: docs/benchmarks/2026-12-02/jumplist-check.md.
//
//   JumpListCheck hash                        CRC-64 guess of the AppID hash (WRONG: does not match the real name)
//   JumpListCheck snap <out.tsv>              name/size/mtime listing of the three folders
//   JumpListCheck diff <before.tsv> <after.tsv>
//   JumpListCheck create <root>               test files + junction, then Windows writes both jump lists
//   JumpListCheck create2 <root>              variant: process explicit AppID + SHARD_PATHW
//   JumpListCheck assoc                       SHChangeNotify(SHCNE_ASSOCCHANGED)
//   JumpListCheck unexplorer <root> <appid>   RemoveDestination of the test items under another AppID
//                                             (CAUTION: creates an empty jump-list file for an AppID that has none)
//   JumpListCheck read <root> <before.tsv>    reads the test-AppID files with JumpLists.cs / Links.cs, reports per entry
//   JumpListCheck cleanup <root> <before.tsv> removes the lists, leftover files, test Recent links, the scratch folder
//
// CAUTION: every NEW Recent link Windows creates evicts one of the owner's oldest Recent links (the folder stays at its
// cap). Re-running with the SAME test file names only updates the existing links.
// <root> must be scratchpad\jlcheck or E:\flbench-jlcheck (Windows does not record %TEMP% items in Recent / jump lists).
// Never touches drive G: (Guard); never resolves a link whose paths are outside <root>.
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace ShortcutLatch;

internal static class Program
{
    public const string AppId = "FolderLatch.Bench.JumpListTest";
    public const string Prefix = "FLJLTest";

    private static string Recent => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Recent");
    private static string AutoDir => Path.Combine(Recent, "AutomaticDestinations");
    private static string CustomDir => Path.Combine(Recent, "CustomDestinations");

    [STAThread]
    private static int Main(string[] a)
    {
        try
        {
            switch (a.FirstOrDefault())
            {
                case "hash": Hash(); return 0;
                case "snap": Snap(a[1]); return 0;
                case "diff": foreach (var l in Diff(a[1], a[2])) Console.WriteLine(l); return 0;
                case "create": Create(a[1]); return 0;
                case "assoc": Shell.AssocChanged(); return 0;
                case "create2": Create2(a[1]); return 0;
                case "unexplorer": UnExplorer(a[1], a[2]); return 0;
                case "read": return Read(a[1], a[2]);
                case "cleanup": return Cleanup(a[1], a[2]);
                default: Console.WriteLine("usage: hash | snap <out> | diff <a> <b> | create <root> | read <root> <before> | cleanup <root> <before>"); return 2;
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("ERROR: " + e);
            return 1;
        }
    }

    // ---------------- AppID hash (file name of the jump lists) ----------------

    /// <summary>CRC-64 (Jones polynomial, reflected), init ~0, no final xor, over the upper-cased AppID in UTF-16LE.</summary>
    public static string AppIdHash(string appId)
    {
        const ulong poly = 0x95AC9329AC4BC9B5UL;
        var crc = ulong.MaxValue;
        foreach (var b in Encoding.Unicode.GetBytes(appId.ToUpperInvariant()))
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ poly : crc >> 1;
            }
        }

        return crc.ToString("x16");
    }

    private static void Hash()
    {
        // Explorer's well-known jump-list file is f01b4d95cf55d32a.automaticDestinations-ms (name only; not opened).
        var ex = AppIdHash("Microsoft.Windows.Explorer");
        Console.WriteLine($"Microsoft.Windows.Explorer -> {ex} ({(ex == "f01b4d95cf55d32a" ? "matches known name" : "MISMATCH")})");
        Console.WriteLine($"{AppId} -> {AppIdHash(AppId)}");
    }

    private static string stem = "";
    private static string AutoFile => Path.Combine(AutoDir, stem + ".automaticDestinations-ms");
    private static string CustomFile => Path.Combine(CustomDir, stem + ".customDestinations-ms");

    /// <summary>
    /// The test AppID's file-name stem: the one stem that is NEW in both AutomaticDestinations and CustomDestinations
    /// since the before-listing (both files are named after the same AppID hash). Saved in &lt;root&gt;\stem.txt.
    /// </summary>
    private static void FindStem(string root, string before)
    {
        var saved = Path.Combine(root, "stem.txt");
        if (File.Exists(saved))
        {
            stem = File.ReadAllText(saved).Trim();
            return;
        }

        var news = Diff(before, SnapTo(Path.Combine(root, "stem-now.tsv"))).Where(l => l.StartsWith("NEW", StringComparison.Ordinal)).Select(l => l[8..]).ToList();
        var a = news.Where(n => n.StartsWith("auto\\", StringComparison.Ordinal) && n.EndsWith(".automaticDestinations-ms", StringComparison.OrdinalIgnoreCase))
            .Select(n => n[5..^25]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var c = news.Where(n => n.StartsWith("custom\\", StringComparison.Ordinal) && n.EndsWith(".customDestinations-ms", StringComparison.OrdinalIgnoreCase))
            .Select(n => n[7..^22]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var both = a.Intersect(c, StringComparer.OrdinalIgnoreCase).ToList();
        Console.WriteLine($"new auto stems: [{string.Join(",", a)}]; new custom stems: [{string.Join(",", c)}]; in both: [{string.Join(",", both)}]");
        if (both.Count != 1)
        {
            throw new InvalidOperationException("cannot attribute exactly one new jump-list pair to the test AppID; reading nothing");
        }

        stem = both[0];
        File.WriteAllText(saved, stem);
        Console.WriteLine($"test AppID stem: {stem} (CRC-64 guess {AppIdHash(AppId)})");
    }

    // ---------------- Name listings ----------------

    private static void Snap(string outFile)
    {
        var lines = new List<string>();
        void Add(string dir, string pattern, string tag)
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles(pattern))
            {
                lines.Add($"{tag}\t{f.Name}\t{f.Length}\t{f.LastWriteTimeUtc.Ticks}");
            }
        }

        Add(AutoDir, "*", "auto");
        Add(CustomDir, "*", "custom");
        Add(Recent, "*.lnk", "recent");
        File.WriteAllLines(outFile, lines);
        Console.WriteLine($"{lines.Count} names -> {outFile}");
    }

    private static Dictionary<string, string> Load(string f) =>
        File.ReadAllLines(f).Select(l => l.Split('\t')).ToDictionary(p => p[0] + "\\" + p[1], p => p[2] + "/" + p[3], StringComparer.OrdinalIgnoreCase);

    public static List<string> Diff(string before, string after)
    {
        var b = Load(before);
        var c = Load(after);
        var r = new List<string>();
        foreach (var (k, v) in c)
        {
            if (!b.TryGetValue(k, out var old))
            {
                r.Add("NEW     " + k);
            }
            else if (old != v)
            {
                r.Add("CHANGED " + k);
            }
        }

        r.AddRange(b.Keys.Where(k => !c.ContainsKey(k)).Select(k => "GONE    " + k));
        return r;
    }

    // ---------------- Test tree ----------------

    private static (string store, string visible, string[] files, string folderViaJunction) Layout(string root)
    {
        root = Path.GetFullPath(root);
        // Windows does not record items under %TEMP% in Recent / automatic jump lists, so the real run uses E:\flbench-jlcheck.
        if (!root.Contains(@"\scratchpad\jlcheck", StringComparison.OrdinalIgnoreCase)
            && !root.Equals(@"E:\flbench-jlcheck", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(@"root must be scratchpad\jlcheck or E:\flbench-jlcheck: " + root);
        }

        Guard.ThrowIfForbidden(root);
        var store = Path.Combine(root, "store");
        var visible = Path.Combine(root, "Visible"); // junction -> store (the adopted layout)
        var files = new[]
        {
            Path.Combine(store, Prefix + "-alpha.txt"),                                // real path
            Path.Combine(store, Prefix + "-beta.txt"),                                 // real path
            Path.Combine(visible, Prefix + "-folder", Prefix + "-gamma.txt"),          // through the junction
        };
        return (store, visible, files, Path.Combine(visible, Prefix + "-folder"));
    }

    private static string Real(string root, string p)
    {
        var (store, visible, _, _) = Layout(root);
        return p.StartsWith(visible + "\\", StringComparison.OrdinalIgnoreCase) ? store + p[visible.Length..] : p;
    }

    private static void Create(string root)
    {
        var (store, visible, files, folder) = Layout(root);
        Directory.CreateDirectory(Path.Combine(store, Prefix + "-folder"));
        if (!Directory.Exists(visible))
        {
            Native.CreateJunction(visible, store);
        }

        foreach (var f in files)
        {
            File.WriteAllText(Real(root, f), "FolderLatch jump-list test file " + Path.GetFileName(f));
        }

        // Automatic destinations: SHAddToRecentDocs(SHARD_APPIDINFO) for three files and one folder.
        foreach (var p in files.Append(folder))
        {
            Shell.AddToRecent(p, AppId);
            Console.WriteLine("SHAddToRecentDocs(SHARD_APPIDINFO) " + p);
        }

        // SHAddToRecentDocs finishes its work on a background thread of this process: stay alive for it.
        Thread.Sleep(8000);

        // Custom destinations: one custom category (alpha real path, gamma via junction) + one user task (beta via junction).
        Shell.CommitCustomList(AppId,
            [(Prefix + " alpha", files[0]), (Prefix + " gamma", files[2])],
            [(Prefix + " beta task", Path.Combine(visible, Prefix + "-beta.txt"))]);
        Console.WriteLine("ICustomDestinationList committed");
    }

    /// <summary>Variant: the process's explicit AppID (SetCurrentProcessExplicitAppUserModelID) + SHARD_PATHW.</summary>
    private static void Create2(string root)
    {
        var (_, _, files, folder) = Layout(root);
        Shell.SetProcessAppId(AppId);
        foreach (var p in files.Append(folder))
        {
            Shell.AddToRecentPath(p);
            Console.WriteLine("SHAddToRecentDocs(SHARD_PATHW) " + p);
        }

        Thread.Sleep(8000);
    }

    /// <summary>
    /// SHAddToRecentDocs also put the test items in another, pre-existing automatic list (5f7b5f1e01b83767, Explorer's
    /// Quick Access). Remove just those items with IApplicationDestinations.RemoveDestination under the given AppID;
    /// nothing of that list is read.
    /// </summary>
    private static void UnExplorer(string root, string appId)
    {
        var (store, visible, files, folder) = Layout(root);
        var paths = files.Concat([folder, store, visible]).SelectMany(p => new[] { p, Real(root, p) }).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            try { Shell.RemoveDestination(appId, p); Console.WriteLine("RemoveDestination OK " + p); }
            catch (Exception e) { Console.WriteLine($"RemoveDestination {p}: 0x{e.HResult:X8}"); }
        }
    }

    // ---------------- Read ----------------

    private static int Read(string root, string before)
    {
        var (store, visible, files, folder) = Layout(root);
        FindStem(root, before);
        var ids = new Dictionary<string, (Guid obj, Guid bv, Guid bo)?>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in files.Append(folder).Select(p => Real(root, p)))
        {
            using var h = Native.Open(p, Native.FILE_READ_ATTRIBUTES);
            ids[p] = Native.GetObjectId(h, create: false, out var err);
            Console.WriteLine($"target {p}: object ID {(ids[p] is { } o ? o.obj.ToString() : "none (err " + err + ")")}");
        }

        var newNames = Diff(before, SnapTo(Path.Combine(root, "read-now.tsv")))
            .Where(l => !l.StartsWith("GONE", StringComparison.Ordinal)).Select(l => l[8..]).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var bad = 0;
        Console.WriteLine();
        Console.WriteLine("== automaticDestinations-ms: " + Path.GetFileName(AutoFile));
        if (!File.Exists(AutoFile) || !newNames.Contains("auto\\" + Path.GetFileName(AutoFile)))
        {
            Console.WriteLine("  not present / not new -> not read");
            bad++;
        }
        else
        {
            for (var round = 0; round < 3; round++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var streams = JumpLists.ReadAutomatic(AutoFile, Path.Combine(root, "copy"), out var how);
                Console.WriteLine($"  read #{round + 1}: {streams.Count} link streams via {how} in {sw.Elapsed.TotalMilliseconds:F1} ms");
                if (round == 0)
                {
                    foreach (var s in streams)
                    {
                        bad += Report(root, LinkParser.Parse(s), s.Length, ids);
                    }
                }
            }

            DestList.Dump(AutoFile, ids, root);
        }

        Console.WriteLine();
        Console.WriteLine("== customDestinations-ms: " + Path.GetFileName(CustomFile));
        if (!File.Exists(CustomFile) || !newNames.Contains("custom\\" + Path.GetFileName(CustomFile)))
        {
            Console.WriteLine("  not present / not new -> not read");
            bad++;
        }
        else
        {
            Console.WriteLine($"  size {new FileInfo(CustomFile).Length} bytes");
            var links = JumpLists.ReadCustom(CustomFile);
            Console.WriteLine($"  {links.Count} links found by header signature");
            foreach (var l in links)
            {
                bad += Report(root, l, l.Length, ids);
            }

            CustomLayout(CustomFile);
        }

        Console.WriteLine();
        Console.WriteLine("== Recent .lnk created for the test files");
        foreach (var n in newNames.Where(n => n.StartsWith("recent\\" + Prefix, StringComparison.OrdinalIgnoreCase)))
        {
            var p = Path.Combine(Recent, n[7..]);
            Console.WriteLine("  " + n[7..]);
            var b = File.ReadAllBytes(p);
            bad += Report(root, LinkParser.Parse(b), b.Length, ids);
            var (raw, tracker) = ShellLinkCom.Read(p);
            Console.WriteLine($"    IShellLinkW raw path: {raw}; CopyDataBlock tracker: {(tracker is null ? "none" : tracker.Length + " bytes")}");
        }

        Console.WriteLine();
        Console.WriteLine(bad == 0 ? "RESULT: all entries parsed" : $"RESULT: {bad} problem(s)");
        return bad == 0 ? 0 : 3;
    }

    private static string SnapTo(string f)
    {
        Snap(f);
        return f;
    }

    private static int Report(string root, LinkData? l, int size, Dictionary<string, (Guid obj, Guid bv, Guid bo)?> ids)
    {
        if (l is null)
        {
            Console.WriteLine($"    PARSE FAILED ({size} bytes)");
            return 1;
        }

        var full = Path.GetFullPath(root);
        Console.WriteLine($"    link {l.Length}/{size} bytes; LinkInfo: {l.LinkInfoPath ?? "-"}; IDList: {l.IdListPath ?? "-"}; Env: {l.EnvPath ?? "-"}");
        var path = l.LinkInfoPath ?? l.IdListPath;
        var inRoot = path is not null && l.Paths().All(p => p.StartsWith(full, StringComparison.OrdinalIgnoreCase));
        if (l.DroidObject is null)
        {
            Console.WriteLine("    tracker block: NONE");
        }
        else
        {
            var target = path is null ? null : Real(root, path);
            var expect = target is not null && ids.TryGetValue(target, out var id) ? id : null;
            var match = expect is { } e ? (e.obj == l.DroidObject ? "MATCH" : "DIFFERENT") + $" (file {e.obj})" : "no object ID on target";
            Console.WriteLine($"    tracker: machine {l.Machine}, droid obj {l.DroidObject}, birth obj {l.BirthObject} -> {match}");
        }

        if (inRoot)
        {
            var r = ShellLinkCom.Resolve(l.Bytes);
            Console.WriteLine($"    Resolve(NO_UI|NOUPDATE): {r}");
        }
        else
        {
            Console.WriteLine("    not resolved (path outside the scratch folder)");
        }

        return path is null ? 1 : 0;
    }

    /// <summary>Header + framing of the custom list (for the record; the reader only scans for link headers).</summary>
    private static void CustomLayout(string path)
    {
        var b = File.ReadAllBytes(path);
        Console.WriteLine($"  header: version {BitConverter.ToUInt32(b, 0)}, categories {BitConverter.ToUInt32(b, 4)}, " +
            $"footer {(b.Length >= 4 ? BitConverter.ToUInt32(b, b.Length - 4).ToString("X8") : "-")}");
        var clsid = new Guid("00021401-0000-0000-C000-000000000046").ToByteArray();
        var n = 0;
        for (var i = 0; (i = b.AsSpan(i).IndexOf(clsid) is var j and >= 0 ? i + j : -1) >= 0; i += 16)
        {
            n++;
        }

        Console.WriteLine($"  CLSID_ShellLink markers: {n}");
    }

    // ---------------- Cleanup ----------------

    private static int Cleanup(string root, string before)
    {
        var (store, visible, files, folder) = Layout(root);
        FindStem(root, before);
        try { Shell.RemoveAllDestinations(AppId); Console.WriteLine("IApplicationDestinations.RemoveAllDestinations OK"); }
        catch (Exception e) { Console.WriteLine("RemoveAllDestinations: " + e.Message); }
        try { Shell.DeleteCustomList(AppId); Console.WriteLine("ICustomDestinationList.DeleteList OK"); }
        catch (Exception e) { Console.WriteLine("DeleteList: " + e.Message); }
        Thread.Sleep(1500);

        foreach (var f in new[] { AutoFile, CustomFile })
        {
            if (File.Exists(f))
            {
                File.Delete(f);
                Console.WriteLine("deleted leftover " + Path.GetFileName(f));
            }
            else
            {
                Console.WriteLine("gone: " + Path.GetFileName(f));
            }
        }

        var now = SnapTo(Path.Combine(Path.GetTempPath(), "jlcheck-cleanup-" + Environment.ProcessId + ".tsv"));
        foreach (var n in Diff(before, now).Where(l => l.StartsWith("NEW", StringComparison.Ordinal)).Select(l => l[8..]))
        {
            // FLJLTest* plus "store.lnk": Windows also adds the parent folder of each recorded file (only if NEW since before).
            if (n.StartsWith("recent\\" + Prefix, StringComparison.OrdinalIgnoreCase) || n.Equals("recent\\store.lnk", StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(Path.Combine(Recent, n[7..]));
                Console.WriteLine("deleted Recent\\" + n[7..]);
            }
        }

        File.Delete(now);
        if (Native.JunctionTarget(visible) is not null)
        {
            Native.RemoveDirectoryOrThrow(visible); // the junction itself, never through it
            Console.WriteLine("removed junction " + visible);
        }

        if (Directory.Exists(visible))
        {
            throw new InvalidOperationException("Visible still exists and is not a junction; not deleting anything else");
        }

        Directory.Delete(Path.GetFullPath(root), recursive: true);
        Console.WriteLine("removed " + Path.GetFullPath(root));
        return 0;
    }
}

/// <summary>DestList stream of an automaticDestinations-ms (header + entries; Windows 10/11 = version 3 or 4).</summary>
internal static class DestList
{
    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int StgOpenStorageEx(string name, uint mode, uint fmt, uint attrs, IntPtr opts, IntPtr sd,
        ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object stg);

    public static void Dump(string path, Dictionary<string, (Guid obj, Guid bv, Guid bo)?> ids, string root)
    {
        Guard.ThrowIfForbidden(path);
        var iid = typeof(IStorage).GUID;
        var hr = StgOpenStorageEx(path, 0x40 | 0x10000 /* READ|DENY_NONE|TRANSACTED */, 4, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out var o);
        Marshal.ThrowExceptionForHR(hr);
        var stg = (IStorage)o;
        byte[] b;
        var names = new List<string>();
        try
        {
            stg.EnumElements(0, IntPtr.Zero, 0, out var e);
            var one = new STATSTG[1];
            while (e.Next(1, one, out var got) == 0 && got == 1)
            {
                names.Add(one[0].pwcsName);
            }

            Marshal.ReleaseComObject(e);
            stg.OpenStream("DestList", IntPtr.Zero, 0x10, 0, out var s);
            s.Stat(out var st, 1);
            b = new byte[st.cbSize];
            s.Read(b, b.Length, IntPtr.Zero);
            Marshal.ReleaseComObject(s);
        }
        finally
        {
            Marshal.ReleaseComObject(stg);
        }

        Console.WriteLine($"  storage elements: {string.Join(", ", names)}");
        if (b.Length < 32)
        {
            Console.WriteLine($"  DestList: {b.Length} bytes (no header: empty list)");
            return;
        }

        var ver = BitConverter.ToUInt32(b, 0);
        Console.WriteLine($"  DestList: {b.Length} bytes, version {ver}, entries {BitConverter.ToUInt32(b, 4)}, pinned {BitConverter.ToUInt32(b, 8)}");
        var p = 32;
        while (p + 130 <= b.Length)
        {
            var dobj = new Guid(b.AsSpan(p + 24, 16));
            var bobj = new Guid(b.AsSpan(p + 56, 16));
            var host = Encoding.ASCII.GetString(b, p + 72, 16).TrimEnd('\0');
            int entry, lenOff;
            if (ver >= 3)
            {
                entry = BitConverter.ToInt32(b, p + 88);
                lenOff = 128;
            }
            else
            {
                entry = (int)BitConverter.ToInt64(b, p + 88);
                lenOff = 112;
            }

            int len = BitConverter.ToUInt16(b, p + lenOff);
            var s = Encoding.Unicode.GetString(b, p + lenOff + 2, len * 2);
            var target = s.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) ? s : null;
            string match = "n/a";
            foreach (var (k, v) in ids)
            {
                if (v is { } id && id.obj == dobj)
                {
                    match = "MATCH " + Path.GetFileName(k);
                }
            }

            Console.WriteLine($"    entry stream {entry:x}: path {s}; host {host}; droid obj {dobj}; birth obj {bobj}; object-ID {match}");
            p += lenOff + 2 + len * 2 + (ver >= 3 ? 4 : 0);
        }
    }
}
