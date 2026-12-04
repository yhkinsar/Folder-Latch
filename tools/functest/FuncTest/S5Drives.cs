using System.Diagnostics;

namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>5. Folders on two drives together; a folder whose parent is renamed away is skipped and shown as not found; it comes back.</summary>
    private static void S5Drives()
    {
        const string sc = "5-drives";
        var main = FreshSetup();
        var sw = Stopwatch.StartNew();
        var ok = LockAllUi(main);
        Check(sc, "Lock all with folders on E: and H:", "all three Locked", ok, Disk.States(), $"{sw.ElapsedMilliseconds} ms");

        // H root renamed away → Private-Docs missing
        // A shell or indexer process may hold the root for a moment after the lock's change notification (the folder
        // vanished): retry for a few seconds and record it. If it still fails, find out whether the test copy is the holder
        // (the rename works once it has ended) or something else is.
        var away = App.HRoot + ".away";
        var moveSw = Stopwatch.StartNew();
        string? firstError = null;
        var tries = 0;
        while (true)
        {
            try
            {
                tries++;
                Directory.Move(App.HRoot, away);
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                firstError ??= ex.Message;
                if (moveSw.ElapsedMilliseconds < 5000)
                {
                    Thread.Sleep(200);
                    continue;
                }

                App.Kill();
                string holder;
                try
                {
                    Directory.Move(App.HRoot, away);
                    Directory.Move(away, App.HRoot);
                    holder = "the rename worked once the test copy had ended: FolderLatch held something in the root";
                }
                catch (Exception again) when (again is IOException or UnauthorizedAccessException)
                {
                    holder = "the rename still failed with FolderLatch ended: another process holds the root (" + again.Message + ")";
                }

                Check(sc, "rename H: test root away", "renamed", false, $"NOT RUN after {tries} tries in {moveSw.ElapsedMilliseconds} ms: {firstError}; {holder}");
                return;
            }
        }

        if (tries > 1)
        {
            Log.Info($"rename H: test root away: worked after {tries} tries ({moveSw.ElapsedMilliseconds} ms); first error: {firstError}");
        }

        try
        {
            Thread.Sleep(1000);
            Win.CloseLikeX(main);
            Thread.Sleep(300);
            main = App.ShowMain();
            Thread.Sleep(800);
            var hdr = App.Header(main);
            Check(sc, "missing folder: overall state without the code", "Locked (others locked), no names", hdr.StartsWith("Locked.") && Leaks([hdr]).Count == 0, hdr);
            App.EnterCodeFromMain(main);
            var row = App.Row(main, "Private-Docs") ?? "";
            Check(sc, "missing folder row after the code", "Not found. Is the drive connected?, no Unlock button",
                row.Contains("Not found") && App.RowButton(main, "Private-Docs", "Unlock") is null, row);

            // Unlock the two others, then Lock all while one is missing
            foreach (var n in new[] { "Private-Big", "Private-Photos" })
            {
                Win.Click(App.RowButton(main, n, "Unlock"));
            }

            WaitFor(() => Disk.State(App.Big) == "Unlocked" && Disk.State(App.Photos) == "Unlocked", 8000);
            Win.Click(Win.Child(main, "Lock &all"));
            var locked = WaitFor(() => Disk.State(App.Big) == "Locked" && Disk.State(App.Photos) == "Locked", 8000);
            var boxes = App.DismissBoxes(1500);
            Check(sc, "Lock all with one folder missing locks the others, no error", "Big+Photos Locked, no message", locked && boxes.Count == 0,
                $"Big={Disk.State(App.Big)} Photos={Disk.State(App.Photos)}; boxes: {string.Join(" / ", boxes)}");

            // --lock with one missing: exit 0
            using (var p = App.Start("--lock"))
            {
                p.WaitForExit(30_000);
                Check(sc, "--lock with one folder missing", "exit 0 (missing skipped)", p.ExitCode == 0, "exit " + p.ExitCode);
            }

            // All missing on H, locked only on E → header with no E folders? (keep: just check no crash)
            Check(sc, "app still running with a missing folder", "running", App.Running, "");
        }
        finally
        {
            Directory.Move(away, App.HRoot);
        }

        Thread.Sleep(1000);
        Win.CloseLikeX(main);
        Thread.Sleep(300);
        main = App.ShowMain();
        var backMs = TimeTo(() => Disk.State(App.Docs) == "Locked", 5000);
        App.EnterCodeFromMain(main);
        var rowBack = App.Row(main, "Private-Docs") ?? "";
        Check(sc, "folder comes back when its parent returns", "Private-Docs, Locked (and can be unlocked)", rowBack.EndsWith(", Locked") && backMs >= 0, rowBack);
        Win.Click(App.RowButton(main, "Private-Docs", "Unlock"));
        var unl = WaitFor(() => Disk.State(App.Docs) == "Unlocked", 8000);
        Check(sc, "returned folder unlocks", "Unlocked, files readable", unl && Disk.CanRead(Path.Combine(App.Docs, "Readme-Private.txt")), Disk.State(App.Docs));
        App.Kill();
    }
}
