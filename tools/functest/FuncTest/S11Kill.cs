namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>A folder's state on disk is clean: Locked with "state locked" last, or Unlocked with no record left.</summary>
    private static string CleanState(string folder)
    {
        var s = Disk.State(folder);
        if (!Disk.IdFolders.TryGetValue(folder, out var id))
        {
            return s;
        }

        var rec = id + ".denies";
        string? last = null;
        try
        {
            last = File.Exists(rec) ? File.ReadAllLines(rec).LastOrDefault(l => l.StartsWith("state") || l.StartsWith("scan")) : null;
        }
        catch (Exception ex)
        {
            last = ex.GetType().Name;
        }

        return s switch
        {
            "Locked" when last == "state locked" => "Locked",
            "Unlocked" when last is null => "Unlocked",
            _ => $"{s} (record: {last ?? "none"})",
        };
    }

    /// <summary>11. Kill the app (own process only) during lock, unlock and adopt; restart → repaired, nothing lost.</summary>
    private static void S11Kill()
    {
        const string sc = "11-kill";
        int[] delays = [0, 1, 3, 5, 10, 20, 40, 80, 150];

        // During Lock all
        var main = FreshSetup();
        foreach (var f in App.Folders)
        {
            Disk.State(f);
        }

        var lockResults = new List<string>();
        var lockOk = true;
        foreach (var d in delays)
        {
            main = EnsureAllUnlocked(main);
            Win.Click(Win.Child(main, "Lock &all"), 0);
            Thread.Sleep(d);
            App.Kill();
            var cut = string.Join(",", App.Folders.Select(CleanState));
            main = Restart();
            Thread.Sleep(2500);
            var after = App.Folders.Select(CleanState).ToList();
            var hidden = App.Folders.Where(f => !Disk.Exists(f)).ToList();
            var ok = after.All(s => s is "Locked" or "Unlocked") && hidden.All(f => CleanState(f) == "Locked");
            lockOk &= ok;
            lockResults.Add($"{d} ms: cut [{cut}] → [{string.Join(",", after)}]");
        }

        Check(sc, "kill during Lock all (9 cut points) → restart repairs", "every folder clean Locked or Unlocked; every hidden folder fully Locked",
            lockOk, string.Join(" | ", lockResults));

        // During unlock of one folder
        var unlockResults = new List<string>();
        var unlockOk = true;
        foreach (var d in delays)
        {
            if (!Disk.AllState("Locked"))
            {
                LockAllUi(main);
            }

            if (App.Rows(main).Count == 0)
            {
                App.EnterCodeFromMain(main);
            }

            Win.Click(App.RowButton(main, "Private-Big", "Unlock"), 0);
            Thread.Sleep(d);
            App.Kill();
            var cut = CleanState(App.Big);
            main = Restart();
            Thread.Sleep(2500);
            var after = CleanState(App.Big);
            var ok = after is "Locked" or "Unlocked";
            unlockOk &= ok;
            unlockResults.Add($"{d} ms: {cut} → {after}");
        }

        Check(sc, "kill during unlock (9 cut points) → restart repairs", "Big clean Locked or Unlocked (repairs go toward Locked)", unlockOk, string.Join(" | ", unlockResults));
        main = EnsureAllUnlocked(main);
        Check(sc, "nothing lost after the lock/unlock kills", "all files and folders", App.Folders.All(CountOk), string.Join("; ", App.Folders.Select(CountText)));

        // During adopt (Setup → Start): the rename of Private-Big on E: takes the longest
        var adoptResults = new List<string>();
        var adoptOk = true;
        // Cut at observed moments: settings written, an entry Pending, the E: store created, Big renamed, Photos junction.
        var cuts = new (string Name, Func<bool> At)[]
        {
            ("settings saved", () => File.Exists(App.Settings)),
            ("entry Pending", () => File.Exists(App.Settings) && SafeRead(App.Settings).Contains("Pending")),
            ("E: store created", () => Disk.Exists(Disk.StoreOf(App.Big))),
            ("Big renamed", () => !Disk.Exists(App.Big) || Disk.IsJunction(App.Big)),
            ("Big junction", () => Disk.IsJunction(App.Big)),
            ("Photos junction", () => Disk.IsJunction(App.Photos)),
        };
        foreach (var (d, at) in cuts)
        {
            Env.Reset();
            App.Launch();
            var setup = Win.WaitTitle(Flows.SetupTitle, 15_000);
            Thread.Sleep(400);
            foreach (var f in App.Folders)
            {
                Flows.AddFolder(setup, f);
            }

            Flows.SetCodes(setup, App.Code, App.Code);
            Flows.SetToggle(setup, "Start with Windows (in the tray)", false);
            Flows.SetToggle(setup, "Lock all when FolderLatch starts", false);
            Flows.SetToggle(setup, "Lock-all shortcut", false);
            Win.Click(Win.Child(setup, "Start"), 0);
            var hit = WaitFor(at, 20_000, 1);
            App.Kill();
            var cut = string.Join(",", App.Folders.Select(Disk.State)) + " status " + Disk.StatusText();
            string after;
            if (File.Exists(App.Settings))
            {
                App.Launch();
                var shown = Win.WaitTop(h => Win.Child(h, "Lock &all") is not null || Win.Title(h) == Flows.SetupTitle, 20_000);
                Thread.Sleep(3000);
                // Let the restarted copy finish the adopt it resumes (an entry still Pending): killing it again mid-rename
                // would test a second cut, and Reset could then find the folder half-way (2026-12-03, run 2.0.1-final).
                WaitFor(() => !SafeRead(App.Settings).Contains("Pending"), 30_000, 200);
                Thread.Sleep(500);
                after = (shown is { } sh && Win.Title(sh) == Flows.SetupTitle ? "Setup again (no folder saved yet): " : "") + string.Join(",", App.Folders.Select(Disk.State)) + " status " + Disk.StatusText();
                var st = Disk.SettingsStatus();
                // 2.0.2 (independent review L5): an empty folder left by a junction cut off at A5 is never "needs attention"
                // any more: the resumed adopt replaces it with the junction, or a repair locks the folder (toward Locked).
                var ok = App.Folders.All(f => (Disk.State(f) == "Unlocked" && st.GetValueOrDefault(f) == "Adopted")
                                              || (CleanState(f) == "Locked" && st.GetValueOrDefault(f) is "Adopted" or "Pending")
                                              || (Disk.State(f) == "RealFolder" && !st.ContainsKey(f))
                                              || (Disk.State(f) == "RealFolder" && st.GetValueOrDefault(f) is "NotAdopted"));
                adoptOk &= ok;
                App.Kill();
            }
            else
            {
                after = "no settings (Setup again): " + string.Join(",", App.Folders.Select(Disk.State));
                adoptOk &= App.Folders.All(f => Disk.State(f) == "RealFolder");
            }

            var counts = App.Folders.All(f => (Disk.Exists(f) && CountOk(f)) || CleanState(f) == "Locked"); // Locked: hidden in the store
            adoptOk &= counts;
            adoptResults.Add($"{d}{(hit ? "" : " (not hit)")}: cut [{cut}] → [{after}] files ok {counts}");
        }

        Check(sc, "kill during adopt (Setup Start, 6 cut moments) → restart", "each folder adopted (junction, Adopted; or cleanly Locked after a repair) or untouched; no empty folder left at a path; all files reachable",
            adoptOk, string.Join(" | ", adoptResults));
        App.Kill();
    }

    private static string SafeRead(string f)
    {
        try
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(s).ReadToEnd();
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static IntPtr EnsureAllUnlocked(IntPtr main)
    {
        if (Disk.AllState("Unlocked"))
        {
            return main;
        }

        main = App.ShowMain();
        if (App.Rows(main).Count == 0)
        {
            App.EnterCodeFromMain(main);
        }

        foreach (var f in App.Folders)
        {
            if (App.RowButton(main, Path.GetFileName(f), "Unlock") is { } b)
            {
                Win.Click(b);
            }
        }

        WaitFor(() => Disk.AllState("Unlocked"), 10_000);
        return main;
    }
}
