using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using static ShortcutLatch.ShellOp;

namespace ShortcutLatch;

/// <summary>
/// "Can someone at the PC delete or lose a LOCKED folder's files?" for both lock designs, as the same non-elevated user.
///   T1Store  option 1 (junction swap): the store ".latch-store" (always denied ReadData) with the locked id folder inside
///   T1Id     option 1: the locked id folder inside the store
///   T0       CONTROL: the same tree, not locked (proves each action really deletes/moves when nothing blocks it)
///   T2       today's lock (FolderLatch.Core.Latch.Lock: inherited Deny Everyone ReadData|ExecuteFile + Hidden/System): the folder itself
/// Actions: a-api / a-verb (recycle: IFileOperation, context-menu "delete" verb), b-perm (Shift+Delete), c-cmd (rd /s /q), c-ps (Remove-Item),
/// d-perm / d-verb (recycle, then permanently delete only that bin item), r-move / r-undelete (recycle, then restore), e-rename (same-volume
/// shell move), e-xvol (cross-volume shell move), f-exact / g-exact (someone who knows one exact file path / one exact subfolder path). Fresh ~2,200-item tree per scenario; the real files are counted by exact path (the listing
/// may be denied). Nothing outside the two bench roots is touched; the Recycle Bin is never emptied or enumerated as a shell folder (only the
/// current user's bin directory on the scenario's volume is listed by name, before/after, and only bin items this run created are removed).
/// </summary>
internal static class DeleteTest
{
    private const uint Quiet = FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI;
    private const uint Recycle = Quiet | FOF_ALLOWUNDO | 0x00080000 /* FOFX_RECYCLEONDELETE */;
    private const int TotalFiles = 2100, TotalDirs = 102; // L000,L001 + 100 M folders (the base folder itself is not counted)

    internal enum Kind { T0, T1Store, T1Id, T2 }

    private static readonly string[] Actions =
        ["a-api", "a-verb", "b-perm", "c-cmd", "c-ps", "d-perm", "d-verb", "r-move", "r-undelete", "e-rename", "e-xvol", "f-exact", "g-exact"];

    private sealed class Ctx
    {
        public char Drive;
        public string Root = "", Other = "", BinDir = "", Csv = "";
    }

    /// <summary>One throw-away tree locked with one of the two designs.</summary>
    private sealed class Fx
    {
        public Kind K;
        public string Dir = "", Work = "", Tree = "", Target = "";
        public Latched? L;

        public string BaseOf(string target) => K == Kind.T1Store ? Path.Combine(target, L!.Id) : target;

        public static Fx Create(string root, string name, Kind k)
        {
            var f = new Fx { K = k, Dir = Path.Combine(root, name) };
            f.Work = Path.Combine(f.Dir, "work");
            f.Tree = Path.Combine(f.Dir, "tree");
            Directory.CreateDirectory(f.Work);
            Bench.BuildTree(f.Tree, 2);
            if (k == Kind.T0)
            {
                f.Target = f.Tree;
            }
            else if (k == Kind.T2)
            {
                FolderLatch.Core.Latch.Lock(f.Tree);
                f.Target = f.Tree;
            }
            else
            {
                f.L = Latch1.Adopt(f.Tree);
                Latch1.Lock(f.L, [], f.Work);
                f.Target = k == Kind.T1Store ? Latch1.StoreOf(f.L.Folder) : f.L.Real;
            }

            return f;
        }
    }

    public static int Run(string hRoot, string eRoot, string csv, string[] opts)
    {
        var only = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var i = Array.IndexOf(opts, "--only");
        if (i >= 0 && i + 1 < opts.Length)
        {
            foreach (var t in opts[i + 1].Split(','))
            {
                only.Add(t.Trim());
            }
        }

        var drives = new HashSet<char>("HE");
        i = Array.IndexOf(opts, "--drives");
        if (i >= 0 && i + 1 < opts.Length)
        {
            drives = opts[i + 1].ToUpperInvariant().Where(char.IsLetter).ToHashSet();
        }

        if (!File.Exists(csv))
        {
            File.WriteAllText(csv, "utc,drive,target,action,outcome,files_surviving,total_files,dirs_surviving,total_dirs,locations,lock_intact,still_denying,recoverable,files_after_recover,bin_dir_unchanged,note\n", Encoding.UTF8);
        }

        var kinds = only.Any(o => Enum.TryParse<Kind>(o, true, out _))
            ? Enum.GetValues<Kind>().Where(k => only.Contains(k.ToString())).ToList()
            : Enum.GetValues<Kind>().ToList();
        var acts = only.Any(Actions.Contains) ? Actions.Where(only.Contains).ToArray() : Actions;
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        foreach (var (root, other) in new[] { (hRoot, eRoot), (eRoot, hRoot) })
        {
            var drive = char.ToUpperInvariant(root[0]);
            if (!drives.Contains(drive))
            {
                continue;
            }

            var c = new Ctx { Drive = drive, Root = root, Other = other, BinDir = $@"{drive}:\$RECYCLE.BIN\{sid}", Csv = csv };
            Console.WriteLine($"\n######## drive {drive}: root {root}; other volume root {other}; bin dir {c.BinDir} ({SnapNames(c.BinDir).Count} entries before)");
            if (only.Count == 0 || only.Contains("unlocked"))
            {
                UnlockedViaJunction(c);
            }

            foreach (var k in kinds)
            {
                foreach (var a in acts)
                {
                    Scenario(c, k, a);
                }
            }
        }

        return 0;
    }

    // ------------------------------------------------------------------ the one unlocked confirmation

    private static void UnlockedViaJunction(Ctx c)
    {
        var binBefore = SnapNames(c.BinDir);
        using var f = RecycleCheck.Fixture.Create(c.Root, "dt-unlocked", 2);
        var through = f.Leaf("f00.txt");
        var real = Path.Combine(f.L.Real, "L000", "M00", "f00.txt");
        var before = RecycleCheck.CountFiles(f.L.Real);
        string res;
        try
        {
            File.Delete(through);
            res = "File.Delete(through junction) ok";
        }
        catch (Exception e)
        {
            res = "File.Delete failed: " + e.Message;
        }

        var after = RecycleCheck.CountFiles(f.L.Real);
        var ok = !File.Exists(real) && after == before - 1;
        Record(c, "option1-unlocked", "delete 1 file via junction path", $"{res}; real file gone={!File.Exists(real)}",
            after, before, -1, -1, "n/a", "n/a", "n/a", "n/a", "n/a", ok ? "expected: unlocked = ordinary folder, the delete reaches the real file" : "UNEXPECTED");
        _ = binBefore;
    }

    // ------------------------------------------------------------------ one scenario

    private static void Scenario(Ctx c, Kind kind, string act)
    {
        var name = $"dt-{kind}-{act}".ToLowerInvariant();
        var binBefore = SnapNames(c.BinDir);
        Fx? f = null;
        var bins = new List<(string r, string i)>();
        var dests = new List<string>();
        var dialogs = new List<string>();
        var notes = new List<string>();
        Console.WriteLine($"\n==== {c.Drive}: {kind} / {act}");
        try
        {
            f = Fx.Create(c.Root, name, kind);
            var baseline = CountExact(f.BaseOf(f.Target));
            if (baseline.files != TotalFiles || baseline.dirs != TotalDirs)
            {
                Record(c, kind.ToString(), act, "BASELINE BROKEN (harness problem)", baseline.files, TotalFiles, baseline.dirs, TotalDirs, "", "", "", "", "", "");
                return;
            }

            var startState = StateOf(f, f.Target);
            if (!startState.intact || (kind != Kind.T0 && !startState.listDenied))
            {
                Record(c, kind.ToString(), act, "BASELINE NOT LOCKED: " + startState.text, baseline.files, TotalFiles, baseline.dirs, TotalDirs, "", "", "", "", "", "");
                return;
            }

            string outcome;
            switch (act)
            {
                case "a-api":
                    outcome = "recycle IFileOperation: " + Describe(ShellOp.Delete(f.Target, Recycle));
                    TryFindBin(c, f, binBefore, bins);
                    break;
                case "a-verb":
                    outcome = "context-menu 'delete': " + ShellVerbFs.Invoke(f.Target, "delete", dialogs);
                    Thread.Sleep(500);
                    TryFindBin(c, f, binBefore, bins);
                    break;
                case "b-perm":
                    outcome = "permanent IFileOperation (no ALLOWUNDO): " + Describe(ShellOp.Delete(f.Target, Quiet));
                    break;
                case "c-cmd":
                    outcome = "cmd rd /s /q: " + RunProc("cmd.exe", "/c", "rd", "/s", "/q", f.Target);
                    break;
                case "c-ps":
                    outcome = "PowerShell Remove-Item -Recurse -Force: " + RunProc("powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
                        $"Remove-Item -LiteralPath '{f.Target}' -Recurse -Force -ErrorAction SilentlyContinue; $n=$Error.Count; " +
                        "$t=($Error | ForEach-Object { $_.Exception.GetType().Name } | Sort-Object -Unique) -join ','; Write-Output \"errors=$n types=$t\"; if ($n -gt 0) { exit 1 } else { exit 0 }");
                    break;
                case "d-perm":
                case "d-verb":
                case "r-move":
                case "r-undelete":
                {
                    var step1 = ShellOp.Delete(f.Target, Recycle);
                    TryFindBin(c, f, binBefore, bins);
                    if (bins.Count == 0)
                    {
                        outcome = "n/a: step 1 (recycle) did not put the item in the bin: " + Describe(step1);
                        break;
                    }

                    var (r, _) = bins[0];
                    var s1 = "recycled -> " + Path.GetFileName(r) + "; ";
                    switch (act)
                    {
                        case "d-perm":
                            outcome = s1 + "then permanent delete of the $R item (IFileOperation, no ALLOWUNDO): " + Describe(ShellOp.Delete(r, Quiet));
                            break;
                        case "d-verb":
                            outcome = s1 + "then bin item 'delete' verb: " + ShellVerb.Invoke(r, "delete", answerYes: true);
                            Thread.Sleep(500);
                            break;
                        case "r-move":
                            outcome = s1 + "then restore MoveItem($R -> original): " +
                                      Describe(ShellOp.Move(r, Path.GetDirectoryName(f.Target)!, Path.GetFileName(f.Target), Quiet));
                            break;
                        default:
                            outcome = s1 + "then bin item 'undelete' verb: " + ShellVerb.Invoke(r, "undelete");
                            Thread.Sleep(500);
                            break;
                    }

                    break;
                }

                case "e-rename":
                {
                    var d = Path.Combine(f.Dir, "moved-here");
                    Directory.CreateDirectory(d);
                    dests.Add(d);
                    outcome = "same-volume shell MoveItem: " + Describe(ShellOp.Move(f.Target, d, null!, Quiet));
                    break;
                }

                case "e-xvol":
                {
                    var d = Path.Combine(c.Other, name + "-xfer");
                    Directory.CreateDirectory(d);
                    dests.Add(d);
                    outcome = $"cross-volume ({c.Drive}: -> {char.ToUpperInvariant(c.Other[0])}:) shell MoveItem: " + Describe(ShellOp.Move(f.Target, d, null!, Quiet));
                    break;
                }

                case "f-exact":
                {
                    var one = Path.Combine(f.BaseOf(f.Target), "L000", "M00", "f00.txt");
                    try
                    {
                        File.Delete(one);
                        outcome = "someone who KNOWS one exact file path: File.Delete(<base>/L000/M00/f00.txt) ok";
                    }
                    catch (Exception e)
                    {
                        outcome = "File.Delete by exact file path failed: " + e.GetType().Name + " " + e.Message;
                    }

                    break;
                }

                case "g-exact":
                    outcome = "someone who KNOWS an exact subfolder path: cmd rd /s /q <base>/L000 (half the tree): " +
                              RunProc("cmd.exe", "/c", "rd", "/s", "/q", Path.Combine(f.BaseOf(f.Target), "L000"));
                    break;
                default:
                    throw new InvalidOperationException(act);
            }

            if (dialogs.Count > 0)
            {
                notes.Add("dialogs: " + string.Join(" | ", dialogs));
            }

            // ---- where is it now, what survived, is the lock intact
            var locs = new List<(string label, string tp)>();
            if (Directory.Exists(f.Target))
            {
                locs.Add(("orig", f.Target));
            }

            foreach (var b in bins)
            {
                if (Directory.Exists(b.r))
                {
                    locs.Add(("bin", b.r));
                }
            }

            foreach (var d in dests)
            {
                var m = Path.Combine(d, Path.GetFileName(f.Target));
                if (Directory.Exists(m))
                {
                    locs.Add(("dest", m));
                }
            }

            var bases = locs.Select(l => f.BaseOf(l.tp)).ToList();
            var (files, dirs) = CountUnion(bases);
            var per = locs.Select(l => $"{l.label}={CountExact(f.BaseOf(l.tp)).files}").ToList();
            var locText = locs.Count == 0 ? "nowhere (gone)" : string.Join(" ", locs.Select((l, ix) => $"{l.label}:{Short(c, l.tp)}({per[ix]} files)"));
            var states = locs.Select(l => (l.label, st: StateOf(f, l.tp))).ToList();
            var intact = states.Count > 0 && states.All(s => s.st.intact);
            var denying = states.Count > 0 && states.All(s => s.st.listDenied);
            if ((f.L is not null && !Directory.Exists(f.Target)) || (f.L is null && f.K == Kind.T2 && !Directory.Exists(f.Tree)))
            {
                try
                {
                    notes.Add("app view at the old location: " + (f.L is not null ? $"Latch1.GetState={Latch1.GetState(f.L)} old path exists={Directory.Exists(f.L.Folder)}" : $"Latch.GetState={FolderLatch.Core.Latch.GetState(f.Tree)}"));
                }
                catch (Exception e)
                {
                    notes.Add("app view at the old location: GetState threw " + e.GetType().Name);
                }
            }
            var stateText = string.Join(" | ", states.Select(s => s.label + ": " + s.st.text));

            // ---- can the owner still recover?
            var (recOk, recText, recFiles) = Recover(f, locs);

            // ---- clean up (unlock, delete our own bin items / dests / tree), then check the bin directory
            var cleanErr = Cleanup(c, f, bins, dests);
            if (cleanErr.Length > 0)
            {
                notes.Add("CLEANUP PROBLEM: " + cleanErr);
            }

            var binAfter = SnapNames(c.BinDir);
            var added = binAfter.Except(binBefore).ToList();
            var removed = binBefore.Except(binAfter).ToList();
            var binSame = added.Count == 0 && removed.Count == 0;
            if (!binSame)
            {
                notes.Add($"bin dir differs: added=[{string.Join(" ", added)}] removed=[{string.Join(" ", removed)}]");
            }

            notes.Add("state: " + stateText);
            notes.Add("recover: " + recText);
            Record(c, kind.ToString(), act, outcome, files, TotalFiles, dirs, TotalDirs, locText,
                kind == Kind.T0 ? "n/a (control)" : intact ? "yes" : "NO", kind == Kind.T0 ? "n/a (control)" : denying ? "yes" : "NO", kind == Kind.T0 ? "n/a (control)" : locs.Count == 0 ? "n/a (nothing left)" : recOk ? "yes" : "NO", recFiles.ToString(),
                binSame ? "yes" : "NO", string.Join(" ;; ", notes));
            f = null; // cleaned
        }
        catch (Exception e)
        {
            Console.WriteLine("  SCENARIO ERROR: " + e);
            File.AppendAllText(c.Csv, string.Join(',', DateTime.UtcNow.ToString("s"), c.Drive, kind, act, Csv("HARNESS ERROR: " + e.GetType().Name + " " + e.Message), "", "", "", "", "", "", "", "", "", "", "") + "\n", Encoding.UTF8);
            if (f is not null)
            {
                var err = Cleanup(c, f, bins, dests);
                Console.WriteLine("  cleanup after error: " + (err.Length == 0 ? "ok" : err));
            }
        }
    }

    // ------------------------------------------------------------------ counting by exact path

    private static (int files, int dirs) CountExact(string b)
    {
        int f = 0, d = 0;
        for (var l = 0; l < 2; l++)
        {
            var ld = Path.Combine(b, $"L{l:D3}");
            if (Directory.Exists(ld))
            {
                d++;
            }

            for (var m = 0; m < 50; m++)
            {
                var md = Path.Combine(ld, $"M{m:D2}");
                if (Directory.Exists(md))
                {
                    d++;
                }

                for (var k = 0; k < 21; k++)
                {
                    if (File.Exists(Path.Combine(md, $"f{k:D2}.txt")))
                    {
                        f++;
                    }
                }
            }
        }

        return (f, d);
    }

    /// <summary>Files / dirs that exist in at least one of the places (a partial copy plus the source must not count twice).</summary>
    private static (int files, int dirs) CountUnion(IReadOnlyList<string> bases)
    {
        int f = 0, d = 0;
        for (var l = 0; l < 2; l++)
        {
            if (bases.Any(b => Directory.Exists(Path.Combine(b, $"L{l:D3}"))))
            {
                d++;
            }

            for (var m = 0; m < 50; m++)
            {
                if (bases.Any(b => Directory.Exists(Path.Combine(b, $"L{l:D3}", $"M{m:D2}"))))
                {
                    d++;
                }

                for (var k = 0; k < 21; k++)
                {
                    if (bases.Any(b => File.Exists(Path.Combine(b, $"L{l:D3}", $"M{m:D2}", $"f{k:D2}.txt"))))
                    {
                        f++;
                    }
                }
            }
        }

        return (f, d);
    }

    // ------------------------------------------------------------------ lock state

    private static (bool intact, bool listDenied, string text) StateOf(Fx f, string tp)
    {
        var listDenied = Cli.ProbeList(tp) == "denied";
        switch (f.K)
        {
            case Kind.T0:
                return (true, false, $"unlocked control list={Cli.ProbeList(tp)}");
            case Kind.T2:
            {
                var st = FolderLatch.Core.Latch.GetState(tp);
                var attrs = new DirectoryInfo(tp).Attributes;
                var hs = attrs.HasFlag(FileAttributes.Hidden) && attrs.HasFlag(FileAttributes.System);
                var sample = Path.Combine(tp, "L000", "M00", "f00.txt");
                var fileDeny = File.Exists(sample) && Cli.ProbeOpen(sample) == "denied";
                return (st == FolderLatch.Core.LatchState.Locked && hs && fileDeny, listDenied,
                    $"Latch.GetState={st} hidden+system={hs} sample file open denied={fileDeny} list={Cli.ProbeList(tp)}");
            }
            case Kind.T1Id:
            {
                var d = Native.HasDeny(Native.GetDacl(tp), Latch1.DirMask);
                return (d, listDenied, $"id-folder deny={d} list={Cli.ProbeList(tp)}");
            }
            default:
            {
                var sd = Native.HasDeny(Native.GetDacl(tp), Latch1.DirMask);
                var id = Path.Combine(tp, f.L!.Id);
                var idd = Directory.Exists(id) && Native.HasDeny(Native.GetDacl(id), Latch1.DirMask);
                return (sd && idd, listDenied, $"store deny={sd} id-folder deny={idd} list(store)={Cli.ProbeList(tp)} list(id)={(Directory.Exists(id) ? Cli.ProbeList(id) : "absent")}");
            }
        }
    }

    // ------------------------------------------------------------------ recovery (what the owner would do)

    private static (bool ok, string text, int listed) Recover(Fx f, List<(string label, string tp)> locs)
    {
        var ok = true;
        var parts = new List<string>();
        var total = 0;
        foreach (var (label, tp) in locs)
        {
            var exact = CountExact(f.BaseOf(tp)).files;
            var how = "";
            try
            {
                if (f.K is Kind.T2 or Kind.T0)
                {
                    FolderLatch.Core.Latch.Unlock(tp); // the app's own unlock
                    how = f.K == Kind.T0 ? "(unlocked control)" : "FolderLatch Latch.Unlock";
                }
                else if (label == "orig" && f.K != Kind.T2 && Directory.Exists(f.L!.Real) && Latch1.SamePath(tp, f.K == Kind.T1Id ? f.L.Real : Latch1.StoreOf(f.L.Folder)))
                {
                    Latch1.Unlock(f.L); // the prototype's own unlock (id-folder deny, record, junction)
                    how = "Latch1.Unlock (junction recreated)";
                }
                else
                {
                    ManualUnlock(f, tp);
                    how = "manual attrib -s -h + icacls /remove:d *S-1-1-0 (Latch.Unlock on that path)";
                }

                var listPath = label == "orig" && f.L is not null && Directory.Exists(f.L.Folder) && Native.JunctionTarget(f.L.Folder) is not null
                    ? f.L.Folder
                    : f.BaseOf(tp);
                var listed = RecycleCheck.CountFiles(listPath);
                total += Math.Max(listed, 0);
                var good = listed == exact;
                ok &= good;
                parts.Add($"{label}: {how}: {listed} files listed (exact-path count {exact}) {(good ? "OK" : "MISMATCH")}");
            }
            catch (Exception e)
            {
                ok = false;
                parts.Add($"{label}: unlock FAILED {e.GetType().Name}: {e.Message}");
            }
        }

        return (ok, string.Join(" | ", parts), total);
    }

    /// <summary>attrib -s -h and icacls /remove:d *S-1-1-0 on the folder and, for option 1, the store/id folder pair.</summary>
    private static void ManualUnlock(Fx f, string tp)
    {
        FolderLatch.Core.Latch.Unlock(tp);
        if (f.K == Kind.T1Store)
        {
            var id = Path.Combine(tp, f.L!.Id);
            if (Directory.Exists(id))
            {
                FolderLatch.Core.Latch.Unlock(id);
            }
        }
    }

    // ------------------------------------------------------------------ cleanup

    private static string Cleanup(Ctx c, Fx f, List<(string r, string i)> bins, List<string> dests)
    {
        var err = new List<string>();
        void Try(string what, Action a)
        {
            try
            {
                a();
            }
            catch (Exception e)
            {
                err.Add($"{what}: {e.GetType().Name} {e.Message}");
            }
        }

        void UnlockBest(string p)
        {
            if (Directory.Exists(p))
            {
                try
                {
                    FolderLatch.Core.Latch.Unlock(p);
                }
                catch (Exception)
                {
                }
            }
        }

        foreach (var (r, i) in bins)
        {
            Try("bin item", () =>
            {
                if (!r.StartsWith(c.BinDir + @"\$R", StringComparison.OrdinalIgnoreCase) || !i.StartsWith(c.BinDir + @"\$I", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("not one of our bin items: " + r);
                }

                if (Directory.Exists(r))
                {
                    UnlockBest(r);
                    if (f.K == Kind.T1Store)
                    {
                        UnlockBest(Path.Combine(r, f.L!.Id));
                    }

                    RecycleCheck.DeleteTree(r);
                }

                if (File.Exists(i))
                {
                    File.Delete(i);
                }
            });
        }

        foreach (var d in dests)
        {
            Try("dest", () =>
            {
                var m = Path.Combine(d, Path.GetFileName(f.Target));
                UnlockBest(m);
                if (f.K == Kind.T1Store)
                {
                    UnlockBest(Path.Combine(m, f.L!.Id));
                }

                RecycleCheck.DeleteTree(d);
            });
        }

        Try("original", () =>
        {
            if (f.L is not null)
            {
                var store = Latch1.StoreOf(f.L.Folder);
                UnlockBest(store);
                UnlockBest(f.L.Real);
                if (Directory.Exists(f.L.Folder) && Native.JunctionTarget(f.L.Folder) is not null)
                {
                    Native.RemoveDirectoryOrThrow(f.L.Folder); // the junction link only
                }
            }
            else
            {
                UnlockBest(f.Tree);
            }

            RecycleCheck.DeleteTree(f.Dir);
        });
        if (Directory.Exists(f.Dir))
        {
            err.Add("fixture dir still exists: " + f.Dir);
        }

        return string.Join("; ", err);
    }

    // ------------------------------------------------------------------ Recycle Bin helpers (this run's own items only)

    private static HashSet<string> SnapNames(string binDir)
    {
        try
        {
            return Directory.Exists(binDir)
                ? Directory.EnumerateFileSystemEntries(binDir).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase)!
                : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Finds the $R item the shell just made for this fixture's target: a NEW $I whose recorded original path is our target.</summary>
    private static void TryFindBin(Ctx c, Fx f, HashSet<string> before, List<(string r, string i)> bins)
    {
        foreach (var n in SnapNames(c.BinDir).Except(before).Where(n => n.StartsWith("$I", StringComparison.OrdinalIgnoreCase)))
        {
            var i = Path.Combine(c.BinDir, n);
            try
            {
                var orig = ParseI(i);
                if (string.Equals(orig.TrimEnd('\\'), f.Target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    bins.Add((Path.Combine(c.BinDir, "$R" + n[2..]), i));
                }
            }
            catch (Exception)
            {
            }
        }
    }

    private static string ParseI(string i)
    {
        var b = File.ReadAllBytes(i);
        var ver = BitConverter.ToInt64(b, 0);
        if (ver == 2)
        {
            var n = BitConverter.ToInt32(b, 24);
            return Encoding.Unicode.GetString(b, 28, Math.Max(0, (n - 1) * 2));
        }

        return Encoding.Unicode.GetString(b, 24, b.Length - 24).TrimEnd('\0');
    }

    // ------------------------------------------------------------------ processes, text, csv

    private static string RunProc(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(120000))
        {
            p.Kill(entireProcessTree: true); // only the process this run started
            return "TIMEOUT (killed our own child)";
        }

        var lines = (e.Result + o.Result).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ascii = lines.Where(l => l.All(ch => ch < 128)).Select(l => l.Length > 160 ? l[..160] : l).FirstOrDefault() ?? "(non-ASCII localized message)";
        return $"exit={p.ExitCode}{(p.ExitCode == 145 ? " (ERROR_DIR_NOT_EMPTY)" : "")}, {lines.Length} output lines, {ascii}";
    }

    private static string Describe(ShellOp op)
    {
        var hr = op.Hr;
        var msg = (uint)hr switch
        {
            0x80070091 => "ERROR_DIR_NOT_EMPTY",
            0x80070005 => "E_ACCESSDENIED",
            0x80070020 => "ERROR_SHARING_VIOLATION",
            0x80070002 => "ERROR_FILE_NOT_FOUND",
            0x00270003 => "COPYENGINE_S_NOT_HANDLED?",
            0x00270008 => "COPYENGINE_S_DONT_PROCESS_CHILDREN",
            0x80270001 => "COPYENGINE_E_USER_CANCELLED",
            _ => "",
        };
        return $"hr=0x{hr:X8}{(msg.Length > 0 ? " (" + msg + ")" : "")} aborted={op.Aborted} timeout={op.TimedOut} err={op.Error ?? "-"} created={(op.Created is { } cr ? Short(null, cr) : "-")}";
    }

    private static string Short(Ctx? c, string p) => p.Length > 90 ? p[..30] + "..." + p[^55..] : p;

    private static string Csv(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"").Replace("\n", " ") + "\"" : s;

    private static void Record(Ctx c, string target, string action, string outcome, int files, int totalFiles, int dirs, int totalDirs, string locs,
        string intact, string denying, string recoverable, string afterRecover, string binSame, string note = "")
    {
        File.AppendAllText(c.Csv, string.Join(',', DateTime.UtcNow.ToString("s"), c.Drive, target, action, Csv(outcome), files, totalFiles,
            dirs, totalDirs, Csv(locs), intact, denying, recoverable, afterRecover, binSame, Csv(note)) + "\n", Encoding.UTF8);
        Console.WriteLine($"  RESULT {c.Drive}: {target}/{action}: files {files}/{totalFiles}, dirs {dirs}/{totalDirs}, lock intact={intact}, denying={denying}, recoverable={recoverable} ({afterRecover}), bin unchanged={binSame}");
        Console.WriteLine($"         {outcome}");
        if (locs.Length > 0)
        {
            Console.WriteLine($"         where: {locs}");
        }

        if (note.Length > 0)
        {
            Console.WriteLine($"         {note}");
        }
    }
}
