namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>
    /// RECOVERY 2.2 + 2.3 A done by hand on a LOCKED folder while FolderLatch is not running: remove the store, id-folder and
    /// target denies (as the RECOVERY lines do, by path), move the id folder back, delete the record and the origin file.
    /// With <paramref name="skipBlocks"/> only the move (the denies and the record stay: a careless restore).
    /// </summary>
    private static void PutBackByHand(string folder, bool skipBlocks)
    {
        var store = Disk.StoreOf(folder);
        var id = Disk.IdFolders[folder];
        Env.Guard(id);
        Env.Icacls(store, "/remove:d *S-1-1-0");
        if (!skipBlocks)
        {
            Env.Icacls(id, "/remove:d *S-1-1-0");
            foreach (var line in File.ReadAllLines(id + ".denies").Where(l => l.StartsWith("T ", StringComparison.Ordinal)))
            {
                Env.Icacls(line[37..], "/remove:d *S-1-1-0");
            }
        }

        Directory.Move(id, folder);
        if (!skipBlocks)
        {
            File.Delete(id + ".denies");
            File.Delete(id + ".origin");
        }
    }

    private static int RecordedTargets(string folder)
    {
        var record = Disk.IdFolders[folder] + ".denies";
        return File.Exists(record) ? File.ReadAllLines(record).Count(l => l.StartsWith("T ", StringComparison.Ordinal)) : 0;
    }

    /// <summary>
    /// 12. A folder put back by hand (docs/RECOVERY.md 2.3 A) while FolderLatch still lists it (TESTING J8): honest state,
    /// Lock all sets it up again, Remove forgets it and cleans up, a partly put back folder is refused, Remove of every folder.
    /// </summary>
    private static void S12PutBack()
    {
        const string sc = "12-putback";
        var main = FreshSetup();
        foreach (var f in App.Folders)
        {
            Disk.State(f); // remember the id folders
        }

        LockAllUi(main);

        // a. Photos put back exactly as RECOVERY 2.2 + 2.3 A says, app not running
        App.Kill();
        PutBackByHand(App.Photos, skipBlocks: false);
        main = Restart();
        Thread.Sleep(800);
        var hdr = App.Header(main);
        // 2.0.2: before the code only Locked/Unlocked: a folder put back by hand is reachable at its path, so Unlocked.
        Check(sc, "put back by hand → Unlocked before the code, no names", "'Unlocked. …' (no 'needs attention')",
            hdr.StartsWith("Unlocked.", StringComparison.Ordinal) && !hdr.Contains("attention") && Leaks(Win.AllTexts(main)).Count == 0,
            hdr, string.Join("; ", Leaks(Win.AllTexts(main))));
        App.EnterCodeFromMain(main);
        var row = App.Row(main, "Private-Photos") ?? "";
        Check(sc, "put back by hand: row text and Lock button", "'A normal folder again (put back by hand)...' and a Lock button",
            row.Contains("A normal folder again") && App.RowButton(main, "Private-Photos", "Lock this folder") is { } lockB && Win.IsWindowVisible(lockB),
            row, $"{Disk.State(App.Photos)}; {Disk.StatusText()}");

        // b. Lock all sets it up again (re-adopt + lock)
        Win.Click(Win.Child(main, "Lock &all"));
        var lockMs = TimeTo(() => Disk.AllState("Locked"), 60_000);
        var lockBoxes = App.DismissBoxes(500);
        Disk.State(App.Photos);
        Check(sc, "Lock all → the put-back folder is set up again and locked", "all Locked, Photos Adopted, no error box",
            lockMs >= 0 && Disk.SettingsStatus().GetValueOrDefault(App.Photos) == "Adopted" && lockBoxes.Count == 0,
            Disk.States(), $"{lockMs} ms; {Disk.StatusText()}; boxes {string.Join(" / ", lockBoxes)}");
        Unlock(main, "Private-Photos");
        var photosOk = WaitFor(() => Disk.State(App.Photos) == "Unlocked", 10_000) && CountOk(App.Photos);
        Check(sc, "re-adopted folder unlocks with every file", "Photos Unlocked, counts match", photosOk, CountText(App.Photos));
        Disk.State(App.Photos);

        // c. Docs (locked, with recorded targets) partly put back, Photos (unlocked) put back carelessly with the record left
        App.Kill();
        var docsTargets = RecordedTargets(App.Docs);
        var docsId = Disk.IdFolders[App.Docs];
        Env.Icacls(Disk.StoreOf(App.Docs), "/remove:d *S-1-1-0");
        Env.Icacls(docsId, "/remove:d *S-1-1-0");
        Directory.CreateDirectory(App.Docs);
        var docsItems = Directory.GetFileSystemEntries(docsId);
        var first = docsItems.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).First();
        Directory.Move(first, Path.Combine(App.Docs, Path.GetFileName(first)));
        Env.Rmdir(App.Photos); // the junction only
        Directory.Move(Disk.IdFolders[App.Photos], App.Photos);
        main = Restart();
        App.EnterCodeFromMain(main);
        var docsRow = App.Row(main, "Private-Docs") ?? "";
        Check(sc, "partly put back → conflict, nothing touched", "Docs row 'Something else is now at this path'",
            docsRow.Contains("Something else is now at this path"), docsRow, $"moved {Path.GetFileName(first)} of {docsItems.Length}; {docsTargets} recorded targets");

        var sf = App.OpenSettings(main);
        var docsRemove = Win.Children(Win.Children(sf).FirstOrDefault(c => Win.AccName(c).StartsWith("Private-Docs,"))).FirstOrDefault(c => Win.AccName(c) == "Remove from FolderLatch");
        Win.Click(docsRemove);
        var refused = App.WaitBox() ?? (IntPtr.Zero, "(no message)");
        if (refused.Box != IntPtr.Zero)
        {
            Win.ClickDialogButton(refused.Box, 2);
        }

        // 2.0.2: what is still in the store is locked again silently (the id folder unlistable); the folder at the path is untouched.
        Check(sc, "Remove of a partly put back folder refused", "'...finish that first (docs/RECOVERY.md)', files where they were, the rest in the store locked again",
            refused.Text.Contains("finish that first") && Directory.Exists(docsId) && !Disk.Listable(docsId)
            && Directory.GetFileSystemEntries(App.Docs).Length == 1,
            refused.Text, Disk.State(App.Docs));

        // d. Remove the carelessly put back Photos: forgotten, record/origin gone, no deny left, all files
        Flows.RemoveRow(sf, "Private-Photos");
        var boxes = Flows.Accept(sf, "Save", 3000);
        Win.WaitGone(sf, 10_000);
        Thread.Sleep(500);
        var scan = Disk.DenyScan(App.Photos);
        Check(sc, "Remove of a put-back folder succeeds", "no message, Photos real folder with all files, no deny, not in settings, no origin/record",
            boxes.Count == 0 && Disk.State(App.Photos) == "RealFolder" && CountOk(App.Photos) && scan.WithDeny == 0
            && !Disk.SettingsStatus().ContainsKey(App.Photos) && !File.Exists(Disk.IdFolders[App.Photos] + ".origin"),
            $"boxes {string.Join(" / ", boxes)}; {Disk.State(App.Photos)}; {CountText(App.Photos)}; denies {scan.WithDeny}; {Disk.StatusText()}");

        // e. Docs put back the rest by hand (record and target denies still there, empty id folder left), then remove
        //    every folder: Docs forgotten with its target denies lifted, Big released, settings deleted, app exits.
        App.Kill(); // RECOVERY: exit FolderLatch first, then 2.2 again for the id folder (the app locked it again)
        Env.Icacls(Disk.StoreOf(App.Docs), "/remove:d *S-1-1-0");
        Env.Icacls(docsId, "/remove:d *S-1-1-0");
        Check(sc, "the rest in the store had all files", "id folder holds the others",
            Directory.GetFileSystemEntries(docsId).Length == docsItems.Length - 1, $"{Directory.GetFileSystemEntries(docsId).Length} of {docsItems.Length - 1}");
        foreach (var item in Directory.GetFileSystemEntries(docsId))
        {
            Directory.Move(item, Path.Combine(App.Docs, Path.GetFileName(item)));
        }

        main = Restart();
        App.EnterCodeFromMain(main);

        docsRow = App.Row(main, "Private-Docs") ?? "";
        var docsDenyBefore = Disk.DenyScan(App.Docs).WithDeny;
        Check(sc, "rest moved back, empty storage folder left → put back", "Docs row 'A normal folder again'",
            docsRow.Contains("A normal folder again"), docsRow, $"{docsDenyBefore} object(s) with a deny before Remove");
        sf = App.OpenSettings(main);
        Flows.RemoveRow(sf, "Private-Docs");
        Flows.RemoveRow(sf, "Private-Big");
        Win.Click(Win.Child(sf, "Save"));
        var confirm = App.WaitBox() ?? throw new Exception("no remove-all confirmation");
        Win.ClickDialogButton(confirm.Box, 6);
        var info = App.WaitBox(20_000);
        if (info is { } i)
        {
            Win.ClickDialogButton(i.Box, 2);
        }

        var exited = App.WaitExit(15_000);
        var docsScan = Disk.DenyScan(App.Docs);
        Check(sc, "remove every folder incl. a put-back one", "final message, app exits, Docs and Big real folders with all files, no deny in Docs, no store, no settings",
            info?.Text.Contains("no longer latches any folder") == true && exited
            && Disk.State(App.Docs) == "RealFolder" && CountOk(App.Docs) && docsScan.WithDeny == 0
            && Disk.State(App.Big) == "RealFolder" && CountOk(App.Big)
            && !Disk.Exists(Disk.StoreOf(App.Docs)) && !Disk.Exists(Disk.StoreOf(App.Big)) && !File.Exists(App.Settings),
            $"{info?.Text ?? "(no message)"}; exited {exited}; {CountText(App.Docs)}; Docs denies {docsScan.WithDeny} {string.Join(",", docsScan.Examples)}; {CountText(App.Big)}; H store {Disk.Exists(Disk.StoreOf(App.Docs))}; E store {Disk.Exists(Disk.StoreOf(App.Big))}");
        App.Kill();

        var (code, output) = Env.Pwsh("Get-TestEnvState.ps1");
        Check(sc, "environment clean after removing everything", "all Unlocked, no stores", code == 0 && !output.Contains("Absent") && !output.Contains("Locked-v1"), Env.Tail(output, 400));
    }
}
