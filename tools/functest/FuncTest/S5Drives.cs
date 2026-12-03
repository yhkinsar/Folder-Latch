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
        var away = App.HRoot + ".away";
        try
        {
            Directory.Move(App.HRoot, away);
        }
        catch (Exception ex)
        {
            Check(sc, "rename H: test root away", "renamed", false, "NOT RUN: " + ex.Message);
            return;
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
