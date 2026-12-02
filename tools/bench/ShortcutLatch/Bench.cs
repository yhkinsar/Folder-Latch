using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using static Cli;

namespace ShortcutLatch;

/// <summary>Throw-away tree bench: timings, disk writes, protection checks, shell delete, interrupt/repair.</summary>
internal static class Bench
{
    private sealed record TestLink(string Kind, string Source, string ExpectedReal, bool IsDir, bool Embedded);

    private static char drive;
    private static int items;
    private static string csv = "";
    private static int currentTargets;

    public static int Run(string root, int target, string csvPath, string[] opts)
    {
        drive = char.ToUpperInvariant(root[0]);
        csv = csvPath;
        var targetsList = opts.Contains("--targets")
            ? opts[Array.IndexOf(opts, "--targets") + 1].Split(',').Select(int.Parse).ToArray()
            : [10, 100, 1000];
        var keep = opts.Contains("--keep");
        if (!File.Exists(csv))
        {
            File.WriteAllText(csv, "utc,drive,items,targets,phase,step,wall_ms,disk_write_mb,disk_writes,disk_read_mb,disk_reads,note\n");
        }

        var tree = Path.Combine(root, "tree");
        var work = Path.Combine(root, "work");
        Directory.CreateDirectory(work);
        if (Directory.Exists(tree) || File.Exists(Path.Combine(root, "latched.txt")))
        {
            throw new InvalidOperationException("tree exists; run cleanup first");
        }

        var l1 = Math.Max(7, (int)Math.Round(target / 1101.0));
        items = l1 * 1101;
        Console.WriteLine($"Bench root {root}, {items:N0} items ({l1} x 1,101), drive {drive}:");

        var m = Measure(() => BuildTree(tree, l1));
        Row("setup", "create-tree", m);
        Latched l = null!;
        m = Measure(() => l = Latch1.Adopt(tree));
        SaveLatched(root, l);
        Row("setup", "adopt (store+rename+junction)", m, "real=" + l.Id);

        var iter = 0;
        foreach (var n in targetsList)
        {
            RunTargets(l, root, work, n, l1, iter++);
        }

        if (!opts.Contains("--no-recycle"))
        {
            ShellDeleteTest(l);
        }

        if (!opts.Contains("--no-interrupt"))
        {
            InterruptTest(l, root, work, l1, iter++);
        }

        if (!keep)
        {
            currentTargets = 0;
            m = Measure(() => Cleanup(root));
            Console.WriteLine($"cleanup {m.ms:F0} ms");
        }

        return 0;
    }

    internal static void BuildTree(string tree, int l1)
    {
        Directory.CreateDirectory(tree);
        Parallel.For(0, l1, i =>
        {
            var a = Path.Combine(tree, $"L{i:D3}");
            Directory.CreateDirectory(a);
            for (var m = 0; m < 50; m++)
            {
                var b = Path.Combine(a, $"M{m:D2}");
                Directory.CreateDirectory(b);
                for (var f = 0; f < 21; f++)
                {
                    File.WriteAllText(Path.Combine(b, $"f{f:D2}.txt"), "x");
                }
            }
        });
    }

    // ---------------- One target count ----------------

    private static void RunTargets(Latched l, string root, string work, int n, int l1, int iter)
    {
        currentTargets = n;
        Console.WriteLine($"\n==== {n} shortcut targets ====");
        var src = Path.Combine(root, $"src-{n}");
        List<TestLink> links = null!;
        var m = Measure(() => links = CreateLinks(l, src, work, n, l1, iter));
        Row("setup", "create shortcuts", m, $"{links.Count} link entries");
        var hashes = Directory.GetFiles(src).ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

        // A file held open THROUGH THE JUNCTION across the lock (an app with a document open).
        var heldPath = Path.Combine(l.Folder, "L000", "M00", "f01.txt");
        using var held = new FileStream(heldPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        // Small writes go to the cache and reach the disk later (lazy writer), so each TOTAL is followed by a
        // "+5 s settle" row whose disk numbers cover the operation plus 5 s; compare with the 5 s idle baseline.
        Thread.Sleep(5000);
        Row("idle", "5 s idle baseline", Measure(() => Thread.Sleep(5000)));
        Latch1.Report rep = null!;
        var settle0 = Native.ReadDisk(drive);
        m = Measure(() => rep = Latch1.Lock(l, [src], work, Step("lock")));
        Row("lock", "TOTAL", m, rep + " | scan: " + rep.Scan);
        Thread.Sleep(5000);
        Row("lock", "TOTAL +5 s settle (disk)", (m.ms, Native.ReadDisk(drive) is { } s1 && settle0 is { } s0 ? s1 - s0 : null));
        Check("lock", "state", Latch1.GetState(l).ToString(), "Locked");
        Check("lock", "scan found all shortcut targets", rep.Targets.ToString(), n.ToString());

        var targets = Latch1.LoadRecord(l);
        ChecksLocked(l, links, targets, held, hashes);

        m = Measure(() => rep = Latch1.Lock(l, [src], work));
        Row("lock", "lock again (no-op, rescans)", m, rep.ToString());

        Thread.Sleep(5000);
        settle0 = Native.ReadDisk(drive);
        m = Measure(() => rep = Latch1.Unlock(l, Step("unlock")));
        Row("unlock", "TOTAL", m, rep.ToString());
        Thread.Sleep(5000);
        Row("unlock", "TOTAL +5 s settle (disk)", (m.ms, Native.ReadDisk(drive) is { } u1 && settle0 is { } u0 ? u1 - u0 : null));
        Check("unlock", "state", Latch1.GetState(l).ToString(), "Unlocked");
        ChecksUnlocked(l, links, targets, hashes);

        held.Dispose();
        foreach (var f in Directory.GetFiles(src))
        {
            File.Delete(f);
        }

        Directory.Delete(src);
    }

    private static List<TestLink> CreateLinks(Latched l, string src, string work, int n, int l1, int iter)
    {
        Directory.CreateDirectory(src);
        var list = new List<TestLink>();
        var k = 5 + iter; // special targets use file f05, f06, ... so each round's are fresh
        string Old(params string[] parts) => Path.Combine([l.Folder, .. parts]);
        string Real(params string[] parts) => Path.Combine([l.Real, .. parts]);

        // An app that normalises paths (GetFinalPathNameByHandle) records the REAL store path in its recent list.
        var rp = Path.Combine(src, "realpath.lnk");
        ShellLinkCom.Create(rp, Real("L006", "M00", $"f{k:D2}.txt"));
        list.Add(new TestLink("lnk-to-real-store-path", rp, Real("L006", "M00", $"f{k:D2}.txt"), false, false));

        for (var i = 0; i < n - 6; i++)
        {
            string[] rel = [$"L{i % l1:D3}", $"M{1 + (i / l1) % 49:D2}", $"f{(i / (l1 * 49)) % 21:D2}.txt"];
            var lnk = Path.Combine(src, $"p{i:D4}.lnk");
            ShellLinkCom.Create(lnk, Old(rel));
            list.Add(new TestLink("lnk-file", lnk, Real(rel), false, false));
        }

        var d = Path.Combine(src, "folder.lnk");
        ShellLinkCom.Create(d, Old("L001", "M00"));
        list.Add(new TestLink("lnk-folder", d, Real("L001", "M00"), true, false));

        var nt = Path.Combine(src, "notrack.lnk");
        ShellLinkCom.Create(nt, Old("L005", "M00", $"f{k:D2}.txt"), noTrack: true);
        list.Add(new TestLink("lnk-no-tracker(path only)", nt, Real("L005", "M00", $"f{k:D2}.txt"), false, false));

        var st = Path.Combine(src, "stale.lnk");
        ShellLinkCom.Create(st, Old("L002", "M00", $"f{k:D2}.txt"));
        File.Move(Old("L002", "M00", $"f{k:D2}.txt"), Old("L002", "M00", $"f{k:D2}-moved.txt"));
        list.Add(new TestLink("lnk-stale-path(tracker only)", st, Real("L002", "M00", $"f{k:D2}-moved.txt"), false, false));

        var tmp = Path.Combine(work, "tmp.lnk");
        ShellLinkCom.Create(tmp, Old("L003", "M00", $"f{k:D2}.txt"));
        var cd = Path.Combine(src, "bench.customDestinations-ms");
        JumpLists.WriteCustom(cd, [File.ReadAllBytes(tmp)]);
        list.Add(new TestLink("customDestinations", cd, Real("L003", "M00", $"f{k:D2}.txt"), false, true));

        ShellLinkCom.Create(tmp, Old("L004", "M00", $"f{k:D2}.txt"));
        var ad = Path.Combine(src, "bench.automaticDestinations-ms");
        JumpLists.WriteAutomatic(ad, [File.ReadAllBytes(tmp)]);
        list.Add(new TestLink("automaticDestinations", ad, Real("L004", "M00", $"f{k:D2}.txt"), false, true));
        File.Delete(tmp);
        return list;
    }

    /// <summary>What Windows would open for this test link (Resolve with link tracking, no UI, no update).</summary>
    private static string ResolveLike(TestLink t, string work)
    {
        if (!t.Embedded)
        {
            return ShellLinkCom.Resolve(t.Source) ?? "(null)";
        }

        var bytes = t.Kind == "customDestinations"
            ? JumpLists.ReadCustom(t.Source)[0].Bytes
            : JumpLists.ReadAutomatic(t.Source, work, out _)[0];
        return ShellLinkCom.Resolve(bytes) ?? "(null)";
    }

    private static void ChecksLocked(Latched l, List<TestLink> links, List<(FileId id, bool dir, string path)> targets,
        FileStream held, Dictionary<string, string> hashes)
    {
        var work = Path.Combine(Path.GetDirectoryName(l.Store)!, "work");
        Check("lock", "old path gone", $"exists={Directory.Exists(l.Folder)} file={ProbeOpen(Path.Combine(l.Folder, "L000", "M00", "f00.txt"))}", "exists=False file=not-found");
        Check("lock", "store listable?", ProbeList(l.Store), "denied");
        Check("lock", "id folder listable?", ProbeList(l.Real), "denied");

        foreach (var g in links.GroupBy(x => x.Kind))
        {
            var sample = g.Take(5).ToList();
            var results = sample.Select(t =>
            {
                var resolved = ResolveLike(t, work);
                var probe = resolved.StartsWith('(') || resolved.StartsWith("resolve-failed") || resolved.StartsWith("SKIPPED")
                    ? resolved : Probe(resolved, t.IsDir);
                var real = Probe(t.ExpectedReal, t.IsDir);
                return (resolved, probe, real);
            }).ToList();
            var blocked = results.Count(r => r.probe is "denied" or "not-found" && r.real == "denied");
            Check("lock", $"{g.Key}: shortcut target blocked", $"{blocked}/{sample.Count}", $"{sample.Count}/{sample.Count}",
                $"resolves to {Shorten(l, results[0].resolved)} -> {results[0].probe}; real path -> {results[0].real}");
        }

        var deniedAll = targets.Count(t => Probe(t.path, t.dir) == "denied");
        Check("lock", "every recorded target denied by its real path", $"{deniedAll}/{targets.Count}", $"{targets.Count}/{targets.Count}");
        Check("lock", "file with NO shortcut, exact real path (known gap)", ProbeOpen(Path.Combine(l.Real, "L000", "M00", "f00.txt")), "OPENS");
        Check("lock", "subfolder with no shortcut, exact real path (known gap)", ProbeList(Path.Combine(l.Real, "L000")), "LISTS");

        string heldResult;
        try
        {
            held.Seek(0, SeekOrigin.Begin);
            var b = held.ReadByte();
            held.Seek(0, SeekOrigin.Begin);
            held.WriteByte((byte)b);
            held.Flush();
            heldResult = "read+write OK";
        }
        catch (Exception e)
        {
            heldResult = "FAILED " + e.GetType().Name;
        }

        Check("lock", "file opened through the junction before lock", heldResult, "read+write OK");
        Check("lock", "shortcut/jump-list files unchanged by scan+resolve", Unchanged(hashes), "True");
    }

    private static void ChecksUnlocked(Latched l, List<TestLink> links, List<(FileId id, bool dir, string path)> targets,
        Dictionary<string, string> hashes)
    {
        var work = Path.Combine(Path.GetDirectoryName(l.Store)!, "work");
        Check("unlock", "old path back", ProbeOpen(Path.Combine(l.Folder, "L000", "M00", "f00.txt")), "OPENS");
        foreach (var g in links.GroupBy(x => x.Kind))
        {
            var sample = g.Take(5).ToList();
            var ok = sample.Count(t => ResolveLike(t, work) is var r && !r.StartsWith('(') && Probe(r, t.IsDir).StartsWith("LISTS") | Probe(r, t.IsDir) == "OPENS");
            Check("unlock", $"{g.Key}: shortcut opens again", $"{ok}/{sample.Count}", $"{sample.Count}/{sample.Count}");
        }

        using var hint = Native.Open(l.Real, Native.FILE_READ_ATTRIBUTES);
        var left = 0;
        foreach (var t in targets)
        {
            using var h = Native.OpenByFileId(hint, t.id, Native.READ_CONTROL);
            if (Native.HasAnyReadDeny(Native.GetDacl(h)))
            {
                left++;
            }
        }

        Check("unlock", "FolderLatch ACEs left on shortcut targets", left.ToString(), "0");
        Check("unlock", "id-folder deny left", Native.HasAnyReadDeny(Native.GetDacl(l.Real)).ToString(), "False");
        Check("unlock", "deny record removed", File.Exists(l.RecordPath).ToString(), "False");
        Check("unlock", "shortcut/jump-list files unchanged", Unchanged(hashes), "True");
    }

    private static string Unchanged(Dictionary<string, string> hashes) =>
        hashes.All(kv => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(kv.Key))) == kv.Value).ToString();

    private static string Shorten(Latched l, string p) =>
        p.Replace(l.Real, "<real>", StringComparison.OrdinalIgnoreCase).Replace(l.Folder, "<old>", StringComparison.OrdinalIgnoreCase);

    // ---------------- Shell delete of the junction (Recycle Bin and permanent) ----------------

    private static void ShellDeleteTest(Latched l)
    {
        currentTargets = 0;
        Console.WriteLine("\n==== Shell delete of the junction while unlocked ====");
        foreach (var recycle in new[] { true, false })
        {
            var name = recycle ? "shell delete to Recycle Bin (FOF_ALLOWUNDO|FOFX_RECYCLEONDELETE)" : "shell permanent delete (no ALLOWUNDO)";
            Check("shell-delete", name + ": start state", Latch1.GetState(l).ToString(), "Unlocked");
            var before = CountFiles(l.Real);
            ShellDelete sd = null!;
            string err = "";
            try
            {
                sd = ShellDelete.Run(l.Folder, recycle);
            }
            catch (Exception e)
            {
                err = $"{e.GetType().Name} 0x{e.HResult:X8}";
            }

            var after = CountFiles(l.Real);
            var recycled = sd?.RecycledAs;
            var recycledKind = recycled is null || !Directory.Exists(recycled) ? "none"
                : Native.JunctionTarget(recycled) is { } jt ? (Latch1.SamePath(jt, l.Real) ? "junction->real" : "junction->" + jt)
                : "REAL DIRECTORY";
            Check("shell-delete", name + ": real files survive", $"{after}/{before}", $"{before}/{before}",
                $"hr=0x{sd?.DeleteHr:X8} aborted={sd?.Aborted} err={err} old path exists={Directory.Exists(l.Folder)} recycled as {recycled ?? "-"} ({recycledKind}); deep file={ProbeOpen(Path.Combine(l.Real, "L000", "M00", "f00.txt"))}");

            // Restore: remove the recycled link (link only) and its $I record, then recreate the junction.
            if (recycled is not null && Directory.Exists(recycled) && !Guard.IsForbidden(recycled))
            {
                if (recycledKind == "junction->real")
                {
                    Native.RemoveDirectoryOrThrow(recycled);
                    var info = Path.Combine(Path.GetDirectoryName(recycled)!, "$I" + Path.GetFileName(recycled)[2..]);
                    if (File.Exists(info))
                    {
                        File.Delete(info);
                    }

                    Console.WriteLine($"  restore: removed recycled junction {recycled} and {info}");
                }
                else if (recycledKind == "REAL DIRECTORY" && !Directory.Exists(l.Real))
                {
                    Directory.Move(recycled, l.Real);
                    Console.WriteLine($"  restore: moved contents back from {recycled}");
                }
            }

            if (!Directory.Exists(l.Folder))
            {
                Native.CreateJunction(l.Folder, l.Real);
            }

            Check("shell-delete", name + ": after restore", Latch1.GetState(l).ToString(), "Unlocked");
        }
    }

    private static int CountFiles(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count();
        }
        catch (Exception)
        {
            return -1;
        }
    }

    // ---------------- Interrupted lock / unlock ----------------

    private static void InterruptTest(Latched l, string root, string work, int l1, int iter)
    {
        currentTargets = 10;
        Console.WriteLine("\n==== Interrupted lock/unlock (child process exits after step N), then repair ====");
        var src = Path.Combine(root, "src-int");
        CreateLinks(l, src, work, 10, l1, iter);
        var targets = Latch1.Scan(l, [src], work, new ScanStats());

        string[] lockPoints = ["lock:scan", "lock:record", "lock:deny:3", "lock:junction"];
        string[] unlockPoints = ["unlock:iddeny", "unlock:deny:3", "unlock:record"];
        foreach (var point in lockPoints.Concat(unlockPoints))
        {
            foreach (var repairBy in new[] { "lock", "unlock" })
            {
                var isLock = point.StartsWith("lock", StringComparison.Ordinal);
                if (isLock)
                {
                    Latch1.Unlock(l);
                }
                else
                {
                    Latch1.Lock(l, [src], work);
                }

                var code = RunChild(isLock ? ["lock", root, src] : ["unlock", root], point);
                var stateKilled = Latch1.GetState(l);
                var deniedKilled = CountDenied(l, targets);
                var visible = Directory.Exists(l.Folder);

                var rep = repairBy == "lock" ? Latch1.Lock(l, [src], work) : Latch1.Unlock(l);
                var stateRepaired = Latch1.GetState(l);
                var deniedRepaired = CountDenied(l, targets);
                var expect = repairBy == "lock" ? $"Locked {targets.Count}/{targets.Count}" : $"Unlocked 0/{targets.Count}";

                // Always finish clean: unlock and verify nothing is left.
                Latch1.Unlock(l);
                var clean = Latch1.GetState(l) == LatchState.Unlocked && CountDenied(l, targets) == 0;
                Check("interrupt", $"exit after {point}, repair by {repairBy}", $"{stateRepaired} {deniedRepaired}/{targets.Count}", expect,
                    $"child exit={code}; after cut-off: state={stateKilled} folder visible={visible} targets denied={deniedKilled}/{targets.Count}; repair: {rep}; clean after final unlock={clean}");
            }
        }

        foreach (var f in Directory.GetFiles(src))
        {
            File.Delete(f);
        }

        Directory.Delete(src);
    }

    private static int CountDenied(Latched l, List<Target> targets)
    {
        using var hint = Native.Open(l.Real, Native.FILE_READ_ATTRIBUTES);
        return targets.Count(t =>
        {
            using var h = Native.OpenByFileId(hint, t.Id, Native.READ_CONTROL);
            return Native.HasDeny(Native.GetDacl(h), t.IsDir ? Latch1.DirMask : Latch1.FileMask);
        });
    }

    private static int RunChild(string[] args, string exitAt)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["SL_EXIT_AT"] = exitAt;
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode;
    }

    // ---------------- Measuring and output ----------------

    private static Latch1.StepRunner Step(string phase) => (name, body) =>
    {
        var m = Measure(body);
        Row(phase, name, m);
    };

    private static (double ms, DiskCounters? disk) Measure(Action a)
    {
        var d0 = Native.ReadDisk(drive);
        var sw = Stopwatch.StartNew();
        a();
        sw.Stop();
        var d1 = Native.ReadDisk(drive);
        return (sw.Elapsed.TotalMilliseconds, d0 is { } x && d1 is { } y ? y - x : null);
    }

    private static void Row(string phase, string step, (double ms, DiskCounters? disk) m, string note = "")
    {
        var d = m.disk;
        var line = string.Join(',', DateTime.UtcNow.ToString("s"), drive, items, currentTargets, phase, Csv(step), m.ms.ToString("F2"),
            d is { } a ? (a.BytesWritten / 1048576.0).ToString("F2") : "", d?.Writes.ToString() ?? "",
            d is { } b ? (b.BytesRead / 1048576.0).ToString("F2") : "", d?.Reads.ToString() ?? "", Csv(note));
        File.AppendAllText(csv, line + "\n");
        Console.WriteLine($"{phase,-8} {step,-30} {m.ms,10:F2} ms  " +
                          (d is { } z ? $"W {z.BytesWritten / 1048576.0,6:F2} MB ({z.Writes} ops)  R {z.BytesRead / 1048576.0,6:F2} MB ({z.Reads} ops)" : "disk n/a") +
                          (note.Length > 0 ? "  " + note : ""));
    }

    private static void Check(string phase, string what, string got, string expected, string detail = "")
    {
        var ok = got == expected ? "PASS" : "DIFF";
        var note = $"{ok} got={got} expected={expected}" + (detail.Length > 0 ? " | " + detail : "");
        File.AppendAllText(csv, string.Join(',', DateTime.UtcNow.ToString("s"), drive, items, currentTargets, "check:" + phase, Csv(what), "", "", "", "", "", Csv(note)) + "\n");
        Console.WriteLine($"  [{ok}] {phase}: {what}: {got}" + (ok == "PASS" ? "" : $" (expected {expected})") + (detail.Length > 0 ? "  -- " + detail : ""));
    }

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
