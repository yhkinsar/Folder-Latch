namespace FuncTest;

internal static partial class Scenarios
{
    private sealed record Target(string Source, string Folder, string Rel, bool IsDir)
    {
        public string OldPath => Path.Combine(Folder, Rel);

        public string RealPath => Path.Combine(Disk.IdFolders[Folder], Rel);
    }

    /// <summary>3. Shortcut protection: links (tracked), a stale renamed link, folder links, synthetic jump lists.</summary>
    private static void S3Shortcuts()
    {
        const string sc = "3-shortcuts";
        var main = FreshSetup();
        foreach (var f in App.Folders)
        {
            Disk.State(f); // learn the id folders
        }

        var recent = App.RecentTest;
        if (Directory.Exists(recent))
        {
            Directory.Delete(recent, true);
        }

        Directory.CreateDirectory(recent);
        var targets = new List<Target>();

        // Existing testenv shortcuts (tracked .lnk to files and one subfolder per folder)
        foreach (var dir in new[] { Path.Combine(App.ERoot, "Shortcuts"), Path.Combine(App.HRoot, "Shortcuts") })
        {
            foreach (var lnk in Directory.GetFiles(dir, "*.lnk"))
            {
                var resolved = Links.Resolve(lnk);
                var folder = App.Folders.FirstOrDefault(f => resolved.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)
                                                             || resolved.StartsWith(Disk.IdFolders[f] + "\\", StringComparison.OrdinalIgnoreCase));
                if (folder is null)
                {
                    Check(sc, "resolve testenv link " + Path.GetFileName(lnk), "into a latched folder", false, resolved);
                    continue;
                }

                var rel = resolved.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) ? resolved[(folder.Length + 1)..] : resolved[(Disk.IdFolders[folder].Length + 1)..];
                targets.Add(new Target(lnk, folder, rel, Directory.Exists(resolved)));
            }
        }

        // Recent-like links made through the old path (as Explorer records them)
        void MakeLink(string name, string folder, string rel)
        {
            var lnk = Path.Combine(recent, name);
            Links.Create(lnk, Path.Combine(folder, rel));
            targets.Add(new Target(lnk, folder, rel, Directory.Exists(Path.Combine(folder, rel))));
        }

        MakeLink("notes.txt.lnk", App.Big, @"Documents\notes.txt");
        MakeLink("Taxes.lnk", App.Docs, "Taxes");
        MakeLink("deep folder Beta.lnk", App.Big, @"Projects\Alpha\Beta");

        // Stale renamed link: link to img-0002, then the file is renamed inside the folder (tracker still finds it)
        var famDir = Path.Combine(App.Photos, "Family");
        Links.Create(Path.Combine(recent, "img-0002.jpg.lnk"), Path.Combine(famDir, "img-0002.jpg"));
        File.Move(Path.Combine(famDir, "img-0002.jpg"), Path.Combine(famDir, "img-0002-renamed.jpg"));
        targets.Add(new Target(Path.Combine(recent, "img-0002.jpg.lnk"), App.Photos, @"Family\img-0002-renamed.jpg", false));

        // A link that stores the REAL store path (apps that normalise paths)
        MakeLink("real-path budget.csv.lnk", App.Big, @"Documents\budget.csv");
        File.Delete(Path.Combine(recent, "real-path budget.csv.lnk"));
        targets.RemoveAt(targets.Count - 1);
        Links.Create(Path.Combine(recent, "real-path budget.csv.lnk"), Path.Combine(Disk.IdFolders[App.Big], @"Documents\budget.csv"));
        targets.Add(new Target(Path.Combine(recent, "real-path budget.csv.lnk"), App.Big, @"Documents\budget.csv", false));

        // Synthetic custom and automatic jump lists
        var tmp = Path.Combine(recent, "tmp");
        Directory.CreateDirectory(tmp);
        var j1 = Links.Create(Path.Combine(tmp, "a.lnk"), Path.Combine(App.Docs, @"Letters\letter2.txt"));
        var j2 = Links.Create(Path.Combine(tmp, "b.lnk"), Path.Combine(App.Big, @"Projects\Alpha\Beta\deep.txt"));
        var j3 = Links.Create(Path.Combine(tmp, "c.lnk"), Path.Combine(App.Photos, @"Pets\img-0003.jpg"));
        Directory.Delete(tmp, true);
        var custom = Path.Combine(recent, "5f7b5f1e01b83767.customDestinations-ms");
        var auto = Path.Combine(recent, "a7bd71699cd38d1c.automaticDestinations-ms");
        Links.WriteCustom(custom, [j1, j2]);
        Links.WriteAutomatic(auto, [j3]);
        targets.Add(new Target(custom, App.Docs, @"Letters\letter2.txt", false));
        targets.Add(new Target(custom, App.Big, @"Projects\Alpha\Beta\deep.txt", false));
        targets.Add(new Target(auto, App.Photos, @"Pets\img-0003.jpg", false));

        var sources = Directory.GetFiles(Path.Combine(App.ERoot, "Shortcuts")).Concat(Directory.GetFiles(Path.Combine(App.HRoot, "Shortcuts"))).Concat(Directory.GetFiles(recent)).ToList();
        var hashes = sources.ToDictionary(s => s, Disk.Sha);
        var times = sources.ToDictionary(s => s, File.GetLastWriteTimeUtc);
        Check(sc, "targets prepared", "≥ 20 targets, all readable while unlocked", targets.Count >= 20 && targets.All(t => t.IsDir ? Disk.Listable(t.OldPath) : Disk.CanRead(t.OldPath)),
            $"{targets.Count} targets from {sources.Count} source files");

        // Lock all
        if (!LockAllUi(main))
        {
            Check(sc, "Lock all", "Locked", false, Disk.States());
            return;
        }

        Thread.Sleep(500);
        var oldBlocked = targets.Where(t => !Disk.Exists(t.OldPath)).Count();
        Check(sc, "locked: every old path not found", $"{targets.Count}/{targets.Count} not found", oldBlocked == targets.Count, $"{oldBlocked}/{targets.Count}",
            string.Join("; ", targets.Where(t => Disk.Exists(t.OldPath)).Select(t => t.OldPath)));

        var realDenied = new List<string>();
        var realOpen = new List<string>();
        foreach (var t in targets.DistinctBy(t => t.RealPath))
        {
            var denied = t.IsDir ? !Disk.Listable(t.RealPath) : !Disk.CanRead(t.RealPath);
            (denied ? realDenied : realOpen).Add(t.Rel + (t.IsDir ? "\\" : "") + " " + (t.IsDir ? "" : Disk.ReadError(t.RealPath)));
        }

        Check(sc, "locked: every shortcut target denied by its real store path", "all denied", realOpen.Count == 0,
            $"{realDenied.Count} denied, {realOpen.Count} OPEN", realOpen.Count > 0 ? "OPEN: " + string.Join("; ", realOpen) : "");

        var resolvedOpen = new List<string>();
        foreach (var lnk in sources.Where(s => s.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)))
        {
            var r = Links.Resolve(lnk);
            if (!r.StartsWith("error") && r.Length > 0 && (Directory.Exists(r) ? Disk.Listable(r) : Disk.CanRead(r)))
            {
                resolvedOpen.Add(Path.GetFileName(lnk) + " → " + r);
            }
        }

        Check(sc, "locked: shell link resolution (tracking) never opens a target", "no link opens", resolvedOpen.Count == 0,
            resolvedOpen.Count == 0 ? "none opens" : string.Join("; ", resolvedOpen));

        // Record lines (readable by exact path, the store itself is unlistable)
        var recordTargets = App.Folders.Sum(f =>
        {
            var rec = Disk.IdFolders[f] + ".denies";
            try
            {
                return File.ReadAllLines(rec).Count(l => l.StartsWith("T ", StringComparison.Ordinal));
            }
            catch (Exception)
            {
                return 0;
            }
        });
        var lastStates = string.Join(", ", App.Folders.Select(f =>
        {
            try
            {
                return File.ReadAllLines(Disk.IdFolders[f] + ".denies").LastOrDefault(l => l.StartsWith("state") || l.StartsWith("scan")) ?? "";
            }
            catch (Exception e)
            {
                return e.GetType().Name;
            }
        }));
        Check(sc, "deny records", "≥ distinct targets recorded, each record ends 'state locked'", recordTargets >= targets.DistinctBy(t => t.RealPath).Count() && lastStates.Split(", ").All(s => s == "state locked"),
            $"{recordTargets} T lines; last states: {lastStates}");

        // Unlock all
        App.EnterCodeFromMain(main);
        foreach (var f in App.Folders)
        {
            Win.Click(App.RowButton(main, Path.GetFileName(f), "Unlock"));
        }

        WaitFor(() => Disk.AllState("Unlocked"), 10_000);
        var reopened = targets.Where(t => t.IsDir ? Disk.Listable(t.OldPath) && Disk.Listable(t.RealPath) : Disk.CanRead(t.OldPath) && Disk.CanRead(t.RealPath)).Count();
        Check(sc, "unlocked: every target opens again (old and real path)", $"{targets.Count}/{targets.Count}", reopened == targets.Count, $"{reopened}/{targets.Count}",
            string.Join("; ", targets.Where(t => !(t.IsDir ? Disk.Listable(t.OldPath) : Disk.CanRead(t.OldPath))).Select(t => t.OldPath)));
        var leftDeny = targets.Select(t => (t, d: Disk.Denies(t.RealPath))).Where(x => x.d.Length > 0).ToList();
        Check(sc, "unlocked: no deny entry left on targets", "none", leftDeny.Count == 0, leftDeny.Count == 0 ? "none" : string.Join("; ", leftDeny.Select(x => x.t.Rel + " " + x.d)));
        var resolvedFail = sources.Where(s => s.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            .Select(l => (l, r: Links.Resolve(l))).Where(x => x.r.StartsWith("error") || !(Directory.Exists(x.r) ? Disk.Listable(x.r) : Disk.CanRead(x.r))).ToList();
        Check(sc, "unlocked: every link resolves and opens", "all", resolvedFail.Count == 0, resolvedFail.Count == 0 ? "all open" : string.Join("; ", resolvedFail.Select(x => Path.GetFileName(x.l) + " → " + x.r)));
        var changed = sources.Where(s => Disk.Sha(s) != hashes[s] || File.GetLastWriteTimeUtc(s) != times[s]).ToList();
        Check(sc, "link and jump-list files unchanged (bytes and time)", "unchanged", changed.Count == 0, changed.Count == 0 ? $"{sources.Count} unchanged" : string.Join("; ", changed.Select(Path.GetFileName)));

        // Put the renamed file back (keeps the environment like New-TestEnv made it)
        File.Move(Path.Combine(famDir, "img-0002-renamed.jpg"), Path.Combine(famDir, "img-0002.jpg"));
        App.Kill();
    }
}
