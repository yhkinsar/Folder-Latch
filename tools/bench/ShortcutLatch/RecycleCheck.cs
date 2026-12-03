using System.Security.Principal;
using System.Text;
using static ShortcutLatch.ShellOp;

namespace ShortcutLatch;

/// <summary>
/// Check 1: what the Recycle Bin does to an adopted folder whose junction was deleted to the bin while unlocked.
/// Throw-away trees only. Never empties the whole bin (SHEmptyRecycleBin is not used) and only ever touches the bin items
/// this run created (each is recorded by path, must still be a junction to our own real folder, and its $I file is the
/// matching one).
/// </summary>
internal static class RecycleCheck
{
    private const uint Quiet = FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI;
    private const string F = "L000";

    /// <summary>One throw-away adopted tree plus the bin items made from it.</summary>
    internal sealed class Fixture : IDisposable
    {
        public string Dir = "", Work = "";
        public Latched L = null!;
        public int FilesBefore;
        public readonly List<(string r, string i)> Bin = [];

        public static Fixture Create(string root, string name, int l1)
        {
            var f = new Fixture { Dir = Path.Combine(root, name) };
            f.Work = Path.Combine(f.Dir, "work");
            Directory.CreateDirectory(f.Work);
            var tree = Path.Combine(f.Dir, "tree");
            Bench.BuildTree(tree, l1);
            f.L = Latch1.Adopt(tree);
            f.FilesBefore = CountFiles(f.L.Real);
            return f;
        }

        public string Leaf(params string[] p) => Path.Combine([L.Folder, F, "M00", .. p]);

        /// <summary>Shell delete of the junction to the Recycle Bin (what Explorer's Delete does). Returns the $R and $I paths.</summary>
        public (string r, string i) DeleteToBin()
        {
            var sd = ShellDelete.Run(L.Folder, recycle: true);
            var r = sd.RecycledAs ?? throw new InvalidOperationException("no recycled path, hr=0x" + sd.DeleteHr.ToString("X8"));
            if (Guard.IsForbidden(r) || !r.Contains(@"\$RECYCLE.BIN\", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("unexpected bin path " + r);
            }

            var i = Path.Combine(Path.GetDirectoryName(r)!, "$I" + Path.GetFileName(r)[2..]);
            Bin.Add((r, i));
            if (Native.JunctionTarget(r) is not { } t || !Latch1.SamePath(t, L.Real))
            {
                throw new InvalidOperationException("recycled item is not our junction: " + r);
            }

            return (r, i);
        }

        /// <summary>Removes one of OUR bin items (the junction link only, plus its $I file).</summary>
        public void DropBinItem((string r, string i) item)
        {
            if (!Bin.Contains(item))
            {
                throw new InvalidOperationException("not a bin item of this run: " + item.r);
            }

            if (Directory.Exists(item.r) && Native.JunctionTarget(item.r) is { } t && Latch1.SamePath(t, L.Real))
            {
                Native.RemoveDirectoryOrThrow(item.r);
            }

            if (File.Exists(item.i))
            {
                File.Delete(item.i);
            }
        }

        public void Dispose()
        {
            foreach (var b in Bin)
            {
                try
                {
                    DropBinItem(b);
                }
                catch (Exception e)
                {
                    Console.WriteLine("  cleanup bin item: " + e.Message);
                }
            }

            // Stray junctions next to the tree (e.g. "tree (2)"): the link only, and only if it points into our store.
            foreach (var d in Directory.EnumerateDirectories(Dir))
            {
                if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint) && !Latch1.SamePath(d, L.Folder)
                    && Native.JunctionTarget(d) is { } t && Latch1.SamePath(t, L.Real))
                {
                    Native.RemoveDirectoryOrThrow(d);
                }
            }

            try
            {
                if (Directory.Exists(L.Real))
                {
                    Latch1.Release(L);
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("  release failed (" + e.Message + "); clearing denies and deleting");
                try
                {
                    Native.SetDeny(L.Real, Latch1.DirMask, add: false);
                }
                catch (Exception)
                {
                }
            }

            var store = Latch1.StoreOf(L.Folder);
            if (Directory.Exists(store))
            {
                Native.SetDeny(store, Latch1.DirMask, add: false);
                new DirectoryInfo(store).Attributes = FileAttributes.Directory;
                if (!Directory.EnumerateFileSystemEntries(store).Any())
                {
                    Directory.Delete(store);
                }
            }

            DeleteTree(Dir);
        }
    }

    /// <summary>Deletes a throw-away directory, refusing to delete through any reparse point inside it.</summary>
    internal static void DeleteTree(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }

        foreach (var d in Directory.EnumerateDirectories(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException("reparse point inside " + dir + ": " + d + " (not deleting through it)");
            }
        }

        Directory.Delete(dir, recursive: true);
    }

    internal static int CountFiles(string dir)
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

    private static (long ver, long size, string path) ParseI(string i)
    {
        var b = File.ReadAllBytes(i);
        var ver = BitConverter.ToInt64(b, 0);
        var size = BitConverter.ToInt64(b, 8);
        string path;
        if (ver == 2)
        {
            var n = BitConverter.ToInt32(b, 24);
            path = Encoding.Unicode.GetString(b, 28, Math.Max(0, (n - 1) * 2));
        }
        else
        {
            path = Encoding.Unicode.GetString(b, 24, b.Length - 24).TrimEnd('\0');
        }

        return (ver, size, path);
    }

    private static string StoreIntact(Fixture f) =>
        $"real exists={Directory.Exists(f.L.Real)} store deny={Native.HasDeny(Native.GetDacl(Latch1.StoreOf(f.L.Folder)), Latch1.DirMask)} " +
        $"files={CountFiles(f.L.Real)}/{f.FilesBefore}";

    private static string Opens(Fixture f) => Cli.ProbeOpen(f.Leaf("f00.txt"));

    public static int Run(string root, int target, string csv, bool verbs)
    {
        Rep.Init(csv);
        var drive = char.ToUpperInvariant(root[0]);
        var l1 = Math.Max(2, (int)Math.Round(target / 1101.0));
        var binDir = $@"{drive}:\$RECYCLE.BIN\{WindowsIdentity.GetCurrent().User!.Value}";
        var snap = SnapNames(binDir);
        Console.WriteLine($"Recycle checks on {drive}: root {root}, {l1 * 1101:N0} items per tree; bin dir had {snap.Count} entries before.");
        var tag = $"{drive}:";

        try
        {
            Case1a(root, l1, tag);
            Case1bi(root, l1, tag);
            Case1bii(root, l1, tag, "A: no rename flag", Quiet);
            Case1bii(root, l1, tag, "B: FOF_RENAMEONCOLLISION", Quiet | FOF_RENAMEONCOLLISION);
            Case1c(root, l1, tag);
            if (verbs)
            {
                CaseVerbs(root, l1, tag);
            }
        }
        finally
        {
            var after = SnapNames(binDir);
            var added = after.Except(snap).ToList();
            var removed = snap.Except(after).ToList();
            Rep.Check(tag + " bin", "bin directory identical to before the run (no leftovers, nothing of the owner's removed)",
                $"added={added.Count} removed={removed.Count}", "added=0 removed=0", string.Join(" ", added.Concat(removed.Select(x => "-" + x))));
        }

        return 0;
    }

    // 1a: permanently delete ONE bin item (the junction) without ALLOWUNDO.
    private static void Case1a(string root, int l1, string tag)
    {
        var c = tag + " 1a";
        using var f = Fixture.Create(root, "c1a", l1);
        var (r, i) = f.DeleteToBin();
        Rep.Check(c, "after delete to bin: state (app view)", Latch1.GetState(f.L).ToString(), "PartialHidden");
        var (ver, size, orig) = ParseI(i);
        Rep.Check(c, "$I original path", orig, f.L.Folder, $"version={ver} size-field={size}");
        Rep.Check(c, "$R is a junction to the real folder; real files intact", $"{CountFiles(f.L.Real)}", f.FilesBefore.ToString());

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var del = ShellOp.Delete(r, Quiet); // no FOF_ALLOWUNDO: permanent
        sw.Stop();
        Rep.Info(c, "IFileOperation DeleteItem($R) without ALLOWUNDO", del + $" ({sw.ElapsedMilliseconds} ms)");
        Rep.Check(c, "$R gone", Directory.Exists(r).ToString(), "False");
        Rep.Info(c, "$I after deleting $R", "exists=" + File.Exists(i) + " (the shell's Empty/Delete would remove it; we remove it ourselves)");
        Rep.Check(c, "every real file survives", CountFiles(f.L.Real).ToString(), f.FilesBefore.ToString(), StoreIntact(f));
        Rep.Check(c, "store intact (id folder + store deny present)", StoreIntact(f).Contains("real exists=True store deny=True") ? "yes" : "no", "yes");
        Rep.Check(c, "state afterwards (app view)", Latch1.GetState(f.L).ToString(), "PartialHidden", "junction missing, no id deny");
        Rep.Check(c, "old path opens?", Opens(f), "not-found");
        f.DropBinItem((r, i)); // removes $I if the shell left it
        Latch1.Unlock(f.L);
        Rep.Check(c, "after a normal Unlock: state", Latch1.GetState(f.L).ToString(), "Unlocked");
        Rep.Check(c, "after Unlock: old path opens, files intact", Opens(f) + " " + CountFiles(f.L.Folder), "OPENS " + f.FilesBefore);
    }

    // 1b(i): restore the bin item while FolderLatch has NOT recreated the junction.
    private static void Case1bi(string root, int l1, string tag)
    {
        var c = tag + " 1b(i)";
        using var f = Fixture.Create(root, "c1bi", l1);
        var (r, i) = f.DeleteToBin();
        Rep.Check(c, "before restore: state", Latch1.GetState(f.L).ToString(), "PartialHidden");
        var mv = ShellOp.Move(r, Path.GetDirectoryName(f.L.Folder)!, Path.GetFileName(f.L.Folder), Quiet);
        Rep.Info(c, "restore = MoveItem($R -> original path)", mv.ToString());
        Rep.Check(c, "$R gone from the bin", Directory.Exists(r).ToString(), "False");
        Rep.Info(c, "$I after the move", "exists=" + File.Exists(i) + " (real Restore deletes it; we remove it)");
        Rep.Check(c, "junction back at the old path pointing at the store",
            (Native.JunctionTarget(f.L.Folder) is { } t && Latch1.SamePath(t, f.L.Real)).ToString(), "True");
        Rep.Check(c, "state afterwards", Latch1.GetState(f.L).ToString(), "Unlocked");
        Rep.Check(c, "folder opens, all files visible through it", Opens(f) + " " + CountFiles(f.L.Folder), "OPENS " + f.FilesBefore);
        Rep.Check(c, "real files intact", CountFiles(f.L.Real).ToString(), f.FilesBefore.ToString(), StoreIntact(f));
        if (File.Exists(i))
        {
            File.Delete(i);
        }
    }

    // 1b(ii): FolderLatch recreated the junction (Unlock repairs it) BEFORE the bin item is restored: name clash.
    private static void Case1bii(string root, int l1, string tag, string variant, uint flags)
    {
        var c = tag + " 1b(ii) " + variant;
        using var f = Fixture.Create(root, "c1bii" + (flags & FOF_RENAMEONCOLLISION), l1);
        var (r, i) = f.DeleteToBin();
        Latch1.Unlock(f.L); // what the app's repair does: recreate the junction
        Rep.Check(c, "before restore: state (junction recreated by FolderLatch)", Latch1.GetState(f.L).ToString(), "Unlocked");
        var mv = ShellOp.Move(r, Path.GetDirectoryName(f.L.Folder)!, Path.GetFileName(f.L.Folder), flags);
        Rep.Info(c, "restore = MoveItem($R -> original path) flags 0x" + flags.ToString("X"), mv.ToString());
        var entries = Directory.EnumerateDirectories(f.Dir).Select(d =>
            Path.GetFileName(d) + (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint) ? "[junction]" : "")).Order();
        Rep.Info(c, "folders next to the tree", string.Join(" ", entries));
        Rep.Info(c, "$R still in the bin / $I", $"R exists={Directory.Exists(r)} I exists={File.Exists(i)}");
        Rep.Info(c, "junction at the old path now", Native.JunctionTarget(f.L.Folder) is { } t ? (Latch1.SamePath(t, f.L.Real) ? "-> real (unchanged)" : "-> " + t) : "not a junction / absent");
        Rep.Check(c, "real files intact", CountFiles(f.L.Real).ToString(), f.FilesBefore.ToString(), StoreIntact(f));
        Rep.Check(c, "files visible through the old path", CountFiles(f.L.Folder).ToString(), f.FilesBefore.ToString());
        Rep.Info(c, "state afterwards", Latch1.GetState(f.L).ToString());
    }

    // 1c: what the app sees and which normal action repairs it; also restore into a LOCKED state.
    private static void Case1c(string root, int l1, string tag)
    {
        var c = tag + " 1c";
        using (var f = Fixture.Create(root, "c1c1", l1))
        {
            var (r, i) = f.DeleteToBin();
            var (j, conflict, idDeny, rec) = Latch1.Probe(f.L);
            Rep.Check(c, "after delete to bin: state", Latch1.GetState(f.L).ToString(), "PartialHidden", $"junction={j} conflict={conflict} idDeny={idDeny} recorded={rec}");
            Latch1.Unlock(f.L);
            Rep.Check(c, "Unlock repairs: state", Latch1.GetState(f.L).ToString(), "Unlocked");
            Rep.Check(c, "Unlock repairs: opens, files intact", Opens(f) + " " + CountFiles(f.L.Folder), "OPENS " + f.FilesBefore);
            f.DropBinItem((r, i));
        }

        using (var f = Fixture.Create(root, "c1c2", l1))
        {
            var (r, i) = f.DeleteToBin();
            var rep = Latch1.Lock(f.L, [], f.Work);
            Rep.Check(c, "Lock from PartialHidden: state", Latch1.GetState(f.L).ToString(), "Locked", rep.ToString());
            Rep.Check(c, "Locked: old path gone, id folder denied", Opens(f) + " " + Cli.ProbeList(f.L.Real), "not-found denied");
            Latch1.Unlock(f.L);
            Rep.Check(c, "then Unlock: state", Latch1.GetState(f.L).ToString(), "Unlocked");
            f.DropBinItem((r, i));
        }

        // Restore of the bin item while the folder is LOCKED (no name clash: the old path is empty).
        using (var f = Fixture.Create(root, "c1c3", l1))
        {
            var (r, i) = f.DeleteToBin();
            Latch1.Lock(f.L, [], f.Work);
            var mv = ShellOp.Move(r, Path.GetDirectoryName(f.L.Folder)!, Path.GetFileName(f.L.Folder), Quiet);
            Rep.Info(c, "restore into a LOCKED state", mv.ToString());
            Rep.Check(c, "state after restoring into Locked", Latch1.GetState(f.L).ToString(), "Inconsistent", "junction back + id-folder deny");
            Rep.Info(c, "what a user sees at the old path", "list=" + Cli.ProbeList(f.L.Folder) + " open=" + Opens(f));
            Latch1.Lock(f.L, [], f.Work);
            Rep.Check(c, "Lock repairs it: state", Latch1.GetState(f.L).ToString(), "Locked");
            Latch1.Unlock(f.L);
            Rep.Check(c, "Unlock: state", Latch1.GetState(f.L).ToString(), "Unlocked");
            Rep.Check(c, "files intact", CountFiles(f.L.Real).ToString(), f.FilesBefore.ToString());
            if (File.Exists(i))
            {
                File.Delete(i);
            }
        }
    }

    // Same questions through the bin item's own context-menu verbs (what Explorer's Restore / Delete do), UI suppressed.
    private static void CaseVerbs(string root, int l1, string tag)
    {
        var c = tag + " verb";

        // delete ONE bin item permanently (the "Delete" verb of that item; never the whole bin)
        using (var f = Fixture.Create(root, "cv1", l1))
        {
            var (r, i) = f.DeleteToBin();
            var res = ShellVerb.Invoke(r, "delete", answerYes: true);
            Rep.Info(c, "1a 'delete' verb on the junction item", res + $" | R exists={Directory.Exists(r)} I exists={File.Exists(i)}");
            Rep.Check(c, "1a 'delete' verb: every real file survives", CountFiles(f.L.Real).ToString(), f.FilesBefore.ToString(), StoreIntact(f));
            Rep.Info(c, "1a state afterwards", Latch1.GetState(f.L).ToString());
            f.DropBinItem((r, i));
        }

        // restore, junction NOT recreated
        using (var f = Fixture.Create(root, "cv2", l1))
        {
            var (r, i) = f.DeleteToBin();
            var res = ShellVerb.Invoke(r, "undelete");
            Rep.Info(c, "1b(i) 'undelete' verb, no junction at the old path", res + $" | R exists={Directory.Exists(r)} I exists={File.Exists(i)}");
            Thread.Sleep(3000);
            Rep.Info(c, "1b(i) 3 s later", $"I exists={File.Exists(i)}");
            Rep.Check(c, "1b(i) verb: junction back at the old path", (Native.JunctionTarget(f.L.Folder) is { } t && Latch1.SamePath(t, f.L.Real)).ToString(), "True");
            Rep.Check(c, "1b(i) verb: state / opens / files", $"{Latch1.GetState(f.L)} {Opens(f)} {CountFiles(f.L.Folder)}", $"Unlocked OPENS {f.FilesBefore}");
            f.DropBinItem((r, i));
        }

        // restore, junction recreated first: name clash
        using (var f = Fixture.Create(root, "cv3", l1))
        {
            var (r, i) = f.DeleteToBin();
            Latch1.Unlock(f.L);
            var tR = Directory.GetCreationTimeUtc(r).Ticks;
            var tFolder = Directory.GetCreationTimeUtc(f.L.Folder).Ticks;
            var res = ShellVerb.Invoke(r, "undelete");
            var tAfter = Directory.GetCreationTimeUtc(f.L.Folder).Ticks;
            Rep.Info(c, "1b(ii) verb: junction at the old path replaced by the bin item?",
                $"creation time before: bin item {new DateTime(tR, DateTimeKind.Utc):HH:mm:ss.fff}, recreated junction {new DateTime(tFolder, DateTimeKind.Utc):HH:mm:ss.fff}; after: {new DateTime(tAfter, DateTimeKind.Utc):HH:mm:ss.fff} -> " +
                (tAfter == tR ? "REPLACED by the bin item" : tAfter == tFolder ? "recreated junction kept (bin item discarded)" : "other"));
            Rep.Info(c, "1b(ii) 'undelete' verb with a junction already at the old path", res + $" | R exists={Directory.Exists(r)} I exists={File.Exists(i)}");
            var entries = Directory.EnumerateDirectories(f.Dir).Select(d =>
                Path.GetFileName(d) + (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint) ? "[junction]" : "")).Order();
            Rep.Info(c, "1b(ii) verb: folders next to the tree", string.Join(" ", entries));
            Rep.Check(c, "1b(ii) verb: real files intact", CountFiles(f.L.Real).ToString(), f.FilesBefore.ToString(), StoreIntact(f));
            Rep.Info(c, "1b(ii) verb: state afterwards", Latch1.GetState(f.L).ToString());
            f.DropBinItem((r, i));
        }
    }
}
