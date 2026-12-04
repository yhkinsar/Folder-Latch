using System.Diagnostics;

namespace FuncTest;

internal static partial class Scenarios
{
    private static double CpuMs()
    {
        if (App.Proc is not { HasExited: false } p)
        {
            return -1;
        }

        p.Refresh();
        return p.TotalProcessorTime.TotalMilliseconds;
    }

    /// <summary>4. Changes made outside the app: junction deleted / recreated, real folder at the path, ACEs removed, store moved.</summary>
    private static void S4Outside()
    {
        const string sc = "4-outside";
        var main = FreshSetup();
        foreach (var f in App.Folders)
        {
            Disk.State(f);
        }

        // a. Junction deleted while unlocked (like the Recycle Bin / rmdir) → repaired toward Locked
        Env.Rmdir(App.Photos);
        var ms = TimeTo(() => Disk.State(App.Photos) == "Locked", 10_000, 10);
        Check(sc, "junction deleted while unlocked → locked by repair", "Photos Locked (watcher, no action)", ms >= 0, Disk.State(App.Photos), $"{ms} ms after rmdir");

        // b. Junction recreated by hand while locked → removed again (repair). Wait until the repair above has finished
        //    (record "state locked"), else the new change lands inside the running repair.
        WaitFor(() => CleanState(App.Photos) == "Locked", 10_000);
        Thread.Sleep(1000);
        Env.Mklink(App.Photos, Disk.IdFolders[App.Photos]);
        ms = TimeTo(() => Disk.State(App.Photos) == "Locked", 10_000, 10);
        Check(sc, "junction recreated by hand while locked → removed", "Photos Locked again", ms >= 0, Disk.State(App.Photos), $"{ms} ms after mklink");

        // Everything locked for the rest
        if (!Disk.AllState("Locked") && !LockAllUi(main))
        {
            Check(sc, "Lock all", "Locked", false, Disk.States());
        }

        // c. A real folder at the old path → Conflict, nothing touched. Before the code it shows only Locked (2.0.2);
        // "needs attention" and the fix show after the code.
        Directory.CreateDirectory(App.Docs);
        File.WriteAllText(Path.Combine(App.Docs, "someone-else.txt"), "not FolderLatch's");
        Thread.Sleep(1500);
        var hdr = App.Header(main);
        Check(sc, "real folder at a locked path → still Locked before the code (no names)", "Locked. Enter your code to see your folders.",
            hdr == "Locked. Enter your code to see your folders." && Leaks(Win.AllTexts(main)).Count == 0, hdr, string.Join("; ", Leaks(Win.AllTexts(main))));
        App.EnterCodeFromMain(main);
        var row = App.Row(main, "Private-Docs") ?? "";
        Check(sc, "after the code: conflict row text", "Something else is now at this path...", row.Contains("Something else is now at this path"), row);
        Thread.Sleep(2000);
        Check(sc, "conflict: the other folder is left alone", "someone-else.txt still there, id folder still denied",
            File.Exists(Path.Combine(App.Docs, "someone-else.txt")) && Disk.HasReadDeny(Disk.IdFolders[App.Docs]), Disk.State(App.Docs));
        Win.Click(Win.Child(main, "&Hide list"));
        File.Delete(Path.Combine(App.Docs, "someone-else.txt"));
        Directory.Delete(App.Docs);
        ms = TimeTo(() => App.Header(main).StartsWith("Locked."), 5000);
        Check(sc, "conflict solved → Locked again", "header Locked.", ms >= 0 && Disk.State(App.Docs) == "Locked", App.Header(main) + "; " + Disk.State(App.Docs), $"{ms} ms");

        // d. Store deny removed with icacls → watcher → repaired
        var storeE = Disk.StoreOf(App.Big);
        var o = Env.Icacls(storeE, "/remove:d *S-1-1-0");
        ms = TimeTo(() => !Disk.Listable(storeE), 10_000, 10);
        Check(sc, "store deny removed by icacls → put back", "store unlistable again", ms >= 0 && Disk.AllState("Locked"), Disk.States(), $"{ms} ms; {o.Trim()}");

        // e. Id-folder deny removed (not watchable: grandchild of an unlistable store) → seen when the window is shown/activated
        var idBig = Disk.IdFolders[App.Big];
        Env.Icacls(idBig, "/remove:d *S-1-1-0");
        Thread.Sleep(2000);
        var unseen = Disk.Denies(idBig);
        Win.CloseLikeX(main);
        Thread.Sleep(500);
        main = App.ShowMain();
        ms = TimeTo(() => Disk.HasReadDeny(idBig), 5000, 10);
        Check(sc, "id-folder deny removed by icacls → repaired at the next window show", "deny back after showing the window (not before: documented blind spot)",
            ms >= 0, $"2 s after icacls: '{unseen}'; after show: '{Disk.Denies(idBig)}'", $"{ms} ms after show");

        // f. Store moved away and back (locked folders)
        var moved = Path.Combine(App.ERoot, "moved-store");
        Directory.Move(storeE, moved);
        WaitFor(() => App.Header(main).Length > 0, 1000);
        Thread.Sleep(1500);
        var whileMoved = Disk.States();
        var hdrMoved = App.Header(main);
        Directory.Move(moved, storeE);
        ms = TimeTo(() => Disk.AllState("Locked"), 10_000, 20);
        Thread.Sleep(1500);
        Check(sc, "store moved away and back (locked)", "folders stay hidden; Locked again after the move back; no leak",
            ms >= 0 && !Disk.Exists(App.Big) && Leaks([hdrMoved]).Count == 0, $"while moved: {whileMoved} / header '{hdrMoved}'; after: {Disk.States()}", $"{ms} ms");

        // g. Store moved while a folder is unlocked (junction target gone), then back
        EnsureUnlocked(main, "Private-Photos");
        Directory.Move(storeE, moved);
        Thread.Sleep(2000);
        var dangling = Disk.State(App.Photos);
        var rowsMoved = string.Join(" / ", App.Rows(main));
        Directory.Move(moved, storeE);
        Thread.Sleep(2500);
        var back = Disk.States();
        Check(sc, "store moved while unlocked, then back", "no crash, no data lost; ends Locked or Unlocked (never half)",
            App.Running && App.Folders.All(f => Disk.State(f) is "Locked" or "Unlocked"), $"while moved: Photos={dangling}, rows: {rowsMoved}; after: {back}");

        // No repair loop / CPU spin: after the last event, 10 s of quiet
        Win.CloseLikeX(main);
        Thread.Sleep(3000);
        var recs = App.Folders.Where(Disk.IdFolders.ContainsKey).Select(f => Disk.IdFolders[f] + ".denies").Where(File.Exists).ToList();
        var recTimes = recs.ToDictionary(r => r, File.GetLastWriteTimeUtc);
        var cpu0 = CpuMs();
        Thread.Sleep(10_000);
        var cpu = CpuMs() - cpu0;
        var recChanged = recs.Count(r => File.GetLastWriteTimeUtc(r) != recTimes[r]);
        Check(sc, "no repair loop, no CPU spin after outside changes", "< 100 ms CPU in 10 s, no record writes", cpu < 100 && recChanged == 0, $"{cpu:F0} ms CPU in 10 s; {recChanged} records written");

        // Nothing lost
        main = App.ShowMain();
        App.EnterCodeFromMain(main);
        foreach (var f in App.Folders.Where(f => Disk.State(f) == "Locked"))
        {
            Win.Click(App.RowButton(main, Path.GetFileName(f), "Unlock"));
        }

        WaitFor(() => Disk.AllState("Unlocked"), 10_000);
        var counts = App.Folders.Select(f => (f, c: Disk.Count(f))).ToList();
        Check(sc, "nothing lost after all outside changes", "Big 47745/2269, Photos 302/5, Docs 45/4 files/folders",
            counts[0].c.Files == 47745 && counts[0].c.Dirs == 2269 && counts[1].c.Files == 302 && counts[2].c.Files == 45,
            string.Join("; ", counts.Select(x => $"{Path.GetFileName(x.f)} {x.c.Files}/{x.c.Dirs} err {x.c.Errors}")));
        App.Kill();
    }
}
