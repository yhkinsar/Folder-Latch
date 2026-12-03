using System.Diagnostics;
using static ShortcutLatch.RecycleCheck;

namespace ShortcutLatch;

/// <summary>
/// Check 2: three folders on two volumes (two on H: sharing one store, one on E:) locked together with ONE scan, shortcuts into all
/// three from one source dir, plus folders that are "missing" (unused drive letter, deleted parent) and one on G: (string only).
/// </summary>
internal static class MultiBench
{
    private sealed record Link(string Kind, string Folder, string Lnk, string ExpectedReal, bool IsDir);

    private const string Grp = "multi";

    public static int Run(string hRoot, string eRoot, int target, string csv, bool keep)
    {
        Rep.Init(csv);
        var l1 = Math.Max(3, (int)Math.Round(target / 1101.0));
        var items = l1 * 1101;
        var hGrp = Path.Combine(hRoot, Grp);
        var eGrp = Path.Combine(eRoot, Grp);
        var src = Path.Combine(hRoot, "src-multi");
        var work = Path.Combine(hRoot, "work-multi");
        const string c = "multi";
        Console.WriteLine($"Multi-folder lock: {items:N0} items per tree; H: {hGrp} (2 trees, one store), E: {eGrp} (1 tree), sources {src}");

        List<SetEntry> entries = [];
        try
        {
            Directory.CreateDirectory(work);
            Directory.CreateDirectory(src);
            var swb = Stopwatch.StartNew();
            Parallel.Invoke(
                () => Bench.BuildTree(Path.Combine(hGrp, "tree-a"), l1),
                () => Bench.BuildTree(Path.Combine(hGrp, "tree-b"), l1),
                () => Bench.BuildTree(Path.Combine(eGrp, "tree-c"), l1));
            Rep.Row(c, "setup", "create 3 trees", swb.Elapsed.TotalMilliseconds, $"{items:N0} items each");

            swb.Restart();
            entries.Add(new SetEntry("A", Latch1.Adopt(Path.Combine(hGrp, "tree-a"))));
            File.WriteAllLines(Path.Combine(hRoot, "multi-state.txt"), entries.Select(e => $"{e.Name}|{e.L.Folder}|{e.L.Real}"));
            entries.Add(new SetEntry("B", Latch1.Adopt(Path.Combine(hGrp, "tree-b"))));
            entries.Add(new SetEntry("C", Latch1.Adopt(Path.Combine(eGrp, "tree-c"))));
            File.WriteAllLines(Path.Combine(hRoot, "multi-state.txt"), entries.Select(e => $"{e.Name}|{e.L.Folder}|{e.L.Real}"));
            Rep.Row(c, "setup", "adopt 3 folders (2nd folder joins the existing store)", swb.Elapsed.TotalMilliseconds);

            var vol = entries.ToDictionary(e => e.Name, e => Volumes.GuidPath(e.L.Real));
            Rep.Info(c, "volumes (by volume GUID path)", string.Join("; ", vol.Select(kv => $"{kv.Key}={kv.Value}")));
            Rep.Check(c, "A and B share a volume and a store; C is on another volume",
                $"{vol["A"] == vol["B"]} {entries[0].L.Store == entries[1].L.Store} {vol["A"] != vol["C"]}", "True True True");
            Rep.Info(c, "FileId.Serial of A / C (H: reports 0)", $"{Native.GetFileId(OpenHint(entries[0].L)).Serial:X} / {Native.GetFileId(OpenHint(entries[2].L)).Serial:X}");

            // The folders the lock-all must skip. Mixed in between the real ones.
            var free = Enumerable.Range('M', 'Z' - 'M' + 1).Select(i => (char)i)
                .Where(ch => ch != 'G' && !DriveInfo.GetDrives().Any(d => char.ToUpperInvariant(d.Name[0]) == ch)).Last();
            var goneDrive = new SetEntry("gone-drive", new Latched($@"{free}:\flmissing\tree", $@"{free}:\flmissing\.latch-store\0123456789abcdef0123456789abcdef"));
            var goneParent = new SetEntry("gone-parent", new Latched(Path.Combine(hRoot, "deleted-parent", "tree"),
                Path.Combine(hRoot, "deleted-parent", Latch1.StoreName, "0123456789abcdef0123456789abcdef")));
            var onG = new SetEntry("on-G", new Latched(@"G:\flmissing\tree", @"G:\flmissing\.latch-store\0123456789abcdef0123456789abcdef"));
            List<SetEntry> all = [entries[0], goneDrive, entries[1], goneParent, onG, entries[2]];

            swb.Restart();
            var links = CreateLinks(entries, src, work, l1);
            Rep.Row(c, "setup", "create shortcuts into all 3 folders", swb.Elapsed.TotalMilliseconds, $"{links.Count} links in one source dir");
            var hashes = Directory.GetFiles(src).ToDictionary(f => f, f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));

            // Negative control: object IDs looked up on the first volume only (the old prototype behaviour) misses the E: targets.
            var st = new ScanStats();
            var single = Latch1.ScanMulti(entries.Select(e => e.L).ToList(), [src], work, st, singleVolumeLookup: true);
            var full = Latch1.ScanMulti(entries.Select(e => e.L).ToList(), [src], work, new ScanStats());
            Rep.Info(c, "scan, object IDs on the FIRST volume only (old behaviour): targets per folder A/B/C",
                string.Join("/", entries.Select(e => single[e.L].Count)) + " via objid: " + string.Join("/", entries.Select(e => single[e.L].Count(t => t.Via == "objid"))));
            Rep.Info(c, "scan, object IDs looked up per target on its own volume: targets per folder A/B/C",
                string.Join("/", entries.Select(e => full[e.L].Count)) + " via objid: " + string.Join("/", entries.Select(e => full[e.L].Count(t => t.Via == "objid"))));
            Rep.Check(c, "per-volume lookup finds every shortcut target of C (E:) that the first-volume-only lookup misses",
                $"{full[entries[2].L].Count > single[entries[2].L].Count}", "True");

            var cycles = 3;
            for (var cycle = 1; cycle <= cycles; cycle++)
            {
                var cc = $"{c} cycle {cycle}";
                Console.WriteLine($"\n==== cycle {cycle}: lock all / verify / unlock all / verify ====");
                Thread.Sleep(2000);
                var sc = Stopwatch.StartNew();
                Latch1.ScanMulti(entries.Select(e => e.L).ToList(), [src], work, new ScanStats());
                Rep.Row(cc, "scan", "scan only (3 folders, 1 pass, 2 volumes)", sc.Elapsed.TotalMilliseconds);

                var lk = LatchSet.LockAll(all, [src], work);
                Rep.Row(cc, "lock", "LOCK ALL total", lk.TotalMs, lk.ToString());
                Rep.Row(cc, "lock", "  prepare (availability checks, 6 entries)", lk.PrepareMs);
                Rep.Row(cc, "lock", "  scan", lk.ScanMs);
                Rep.Row(cc, "lock", "  record+denies+junction+id-deny, 3 folders", lk.LockMs);
                CheckSkipped(cc, lk, all, hRoot, free);
                CheckLocked(cc, entries, links, lk, work, hashes);

                var again = LatchSet.LockAll(all, [src], work);
                Rep.Row(cc, "lock", "lock all again (no-op, rescans)", again.TotalMs, again.ToString());

                var targets = entries.ToDictionary(e => e.Name, e => Latch1.LoadRecord(e.L));
                Thread.Sleep(2000);
                var ul = LatchSet.UnlockAll(all);
                Rep.Row(cc, "unlock", "UNLOCK ALL total", ul.TotalMs, $"folders={ul.PerFolder.Count} skipped={ul.Skipped.Count} failed={ul.Failed.Count} targets={ul.Targets}");
                CheckUnlocked(cc, entries, links, targets, hashes, work);
            }
        }
        finally
        {
            if (!keep)
            {
                var sw = Stopwatch.StartNew();
                Cleanup(hRoot, eRoot);
                Console.WriteLine($"cleanup {sw.ElapsedMilliseconds} ms");
            }
        }

        return 0;
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenHint(Latched l) => Native.Open(l.Real, Native.FILE_READ_ATTRIBUTES);

    private static List<Link> CreateLinks(List<SetEntry> entries, string src, string work, int l1)
    {
        var list = new List<Link>();
        foreach (var e in entries)
        {
            var l = e.L;
            string Old(params string[] p) => Path.Combine([l.Folder, .. p]);
            string Real(params string[] p) => Path.Combine([l.Real, .. p]);

            for (var i = 0; i < 12; i++)
            {
                string[] rel = [$"L{i % l1:D3}", $"M{1 + i:D2}", $"f{i % 21:D2}.txt"];
                var lnk = Path.Combine(src, $"{e.Name}-f{i:D2}.lnk");
                ShellLinkCom.Create(lnk, Old(rel));
                list.Add(new Link("lnk-file", e.Name, lnk, Real(rel), false));
            }

            var d = Path.Combine(src, $"{e.Name}-folder.lnk");
            ShellLinkCom.Create(d, Old("L001", "M00"));
            list.Add(new Link("lnk-folder", e.Name, d, Real("L001", "M00"), true));

            var rp = Path.Combine(src, $"{e.Name}-realpath.lnk");
            ShellLinkCom.Create(rp, Real("L000", "M00", "f06.txt"));
            list.Add(new Link("lnk-to-real-store-path", e.Name, rp, Real("L000", "M00", "f06.txt"), false));

            var st = Path.Combine(src, $"{e.Name}-stale.lnk"); // path stale after a rename: only the tracker (object ID) finds it
            ShellLinkCom.Create(st, Old("L002", "M00", "f05.txt"));
            File.Move(Old("L002", "M00", "f05.txt"), Old("L002", "M00", "f05-moved.txt"));
            list.Add(new Link("lnk-stale-path(tracker only)", e.Name, st, Real("L002", "M00", "f05-moved.txt"), false));
        }

        return list;
    }

    private static void CheckSkipped(string c, LatchSet.SetReport lk, List<SetEntry> all, string hRoot, char free)
    {
        Rep.Check(c, "lock all skipped exactly the 3 unavailable entries",
            string.Join(",", lk.Skipped.Select(s => s.e.Name).Order()), "gone-drive,gone-parent,on-G",
            string.Join("; ", lk.Skipped.Select(s => s.e.Name + ": " + s.reason)));
        Rep.Check(c, "the others were locked, none failed", $"{lk.PerFolder.Count} {lk.Failed.Count}", "3 0", string.Join("; ", lk.Failed));
        Rep.Check(c, "skipped paths were not created", $"{Directory.Exists($@"{free}:\flmissing")} {Directory.Exists(Path.Combine(hRoot, "deleted-parent"))}", "False False");
    }

    private static void CheckLocked(string c, List<SetEntry> entries, List<Link> links, LatchSet.SetReport lk, string work, Dictionary<string, string> hashes)
    {
        foreach (var e in entries)
        {
            var l = e.L;
            var recorded = Latch1.LoadRecord(l);
            var mine = links.Where(k => k.Folder == e.Name).ToList();
            Rep.Check(c, $"{e.Name}: state", Latch1.GetState(l).ToString(), "Locked");
            Rep.Check(c, $"{e.Name}: old path gone", $"exists={Directory.Exists(l.Folder)} file={Cli.ProbeOpen(Path.Combine(l.Folder, "L000", "M00", "f00.txt"))}", "exists=False file=not-found");
            Rep.Check(c, $"{e.Name}: store not listable / id folder not listable", Cli.ProbeList(l.Store) + " / " + Cli.ProbeList(l.Real), "denied / denied");
            Rep.Check(c, $"{e.Name}: scan found every shortcut target (15 links)", mine.Count.ToString(), lk.Found[l].Count.ToString(),
                $"via objid={lk.Found[l].Count(t => t.Via == "objid")} path={lk.Found[l].Count(t => t.Via == "path")}");

            var blocked = 0;
            string first = "";
            foreach (var k in mine)
            {
                var resolved = ShellLinkCom.Resolve(k.Lnk) ?? "(null)";
                var probe = resolved.StartsWith('(') || resolved.StartsWith("resolve-failed") || resolved.StartsWith("SKIPPED") ? resolved : Cli.Probe(resolved, k.IsDir);
                var real = Cli.Probe(k.ExpectedReal, k.IsDir);
                if (probe == "denied" && real == "denied")
                {
                    blocked++;
                }
                else if (first.Length == 0)
                {
                    first = $"{k.Kind} {Path.GetFileName(k.Lnk)}: resolves to {resolved} -> {probe}; real -> {real}";
                }
            }

            Rep.Check(c, $"{e.Name}: every shortcut's resolved target denied", $"{blocked}/{mine.Count}", $"{mine.Count}/{mine.Count}", first);
            var denied = recorded.Count(t => Cli.Probe(t.path, t.dir) == "denied");
            Rep.Check(c, $"{e.Name}: every recorded target denied by its real path", $"{denied}/{recorded.Count}", $"{recorded.Count}/{recorded.Count}");
        }

        Rep.Check(c, "shortcut files unchanged by scan + resolve",
            hashes.All(kv => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(kv.Key))) == kv.Value).ToString(), "True");
    }

    private static void CheckUnlocked(string c, List<SetEntry> entries, List<Link> links, Dictionary<string, List<(FileId id, bool dir, string path)>> targets,
        Dictionary<string, string> hashes, string work)
    {
        foreach (var e in entries)
        {
            var l = e.L;
            var mine = links.Where(k => k.Folder == e.Name).ToList();
            Rep.Check(c, $"{e.Name}: state", Latch1.GetState(l).ToString(), "Unlocked");
            Rep.Check(c, $"{e.Name}: old path opens", Cli.ProbeOpen(Path.Combine(l.Folder, "L000", "M00", "f00.txt")), "OPENS");
            var ok = mine.Count(k => ShellLinkCom.Resolve(k.Lnk) is { } r && !r.StartsWith('(') && !r.StartsWith("resolve-failed") && Cli.Probe(r, k.IsDir) is "OPENS" or "LISTS");
            Rep.Check(c, $"{e.Name}: every shortcut opens again", $"{ok}/{mine.Count}", $"{mine.Count}/{mine.Count}");

            using var hint = Native.Open(l.Real, Native.FILE_READ_ATTRIBUTES);
            var left = 0;
            foreach (var t in targets[e.Name])
            {
                using var h = Native.OpenByFileId(hint, t.id, Native.READ_CONTROL);
                if (Native.HasAnyReadDeny(Native.GetDacl(h)))
                {
                    left++;
                }
            }

            Rep.Check(c, $"{e.Name}: FolderLatch ACEs left on shortcut targets / id folder / record file",
                $"{left} {Native.HasAnyReadDeny(Native.GetDacl(l.Real))} {File.Exists(l.RecordPath)}", "0 False False");
        }

        Rep.Check(c, "shortcut files unchanged", hashes.All(kv => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(kv.Key))) == kv.Value).ToString(), "True");
    }

    /// <summary>Unlock, undo adoption (data back where it was), remove the shared stores and the throw-away trees. Never through a junction.</summary>
    public static void Cleanup(string hRoot, string eRoot)
    {
        var state = Path.Combine(hRoot, "multi-state.txt");
        if (File.Exists(state))
        {
            foreach (var line in File.ReadAllLines(state))
            {
                var p = line.Split('|');
                var l = new Latched(p[1], p[2]);
                if (!l.Folder.StartsWith(hRoot, StringComparison.OrdinalIgnoreCase) && !l.Folder.StartsWith(eRoot, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("state file points outside the bench roots: " + l.Folder);
                }

                if (Directory.Exists(l.Real))
                {
                    Latch1.Release(l);
                }
            }

            File.Delete(state);
        }

        foreach (var grp in new[] { Path.Combine(hRoot, Grp), Path.Combine(eRoot, Grp) })
        {
            var store = Path.Combine(grp, Latch1.StoreName);
            if (Directory.Exists(store))
            {
                Native.SetDeny(store, Latch1.DirMask, add: false);
                if (Directory.EnumerateFileSystemEntries(store).Any())
                {
                    throw new InvalidOperationException("store not empty after release; leaving it: " + store);
                }

                new DirectoryInfo(store).Attributes = FileAttributes.Directory;
                Directory.Delete(store);
            }

            DeleteTree(grp);
        }

        DeleteTree(Path.Combine(hRoot, "src-multi"));
        DeleteTree(Path.Combine(hRoot, "work-multi"));
        Console.WriteLine($"cleanup: removed {Path.Combine(hRoot, Grp)}, {Path.Combine(eRoot, Grp)}, src-multi, work-multi");
    }
}
