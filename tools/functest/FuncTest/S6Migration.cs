using System.Diagnostics;

namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>
    /// 6. Migration: folders locked by v1.0 → v2 start. Never visible during conversion; Private-Big converts in the
    /// background ("Updating…"); unlock waits; a restart mid-conversion resumes; at the end Adopted, no old deny anywhere.
    /// With big=true the environment is rebuilt with 552,000 items in Private-Big (G:\1 size) first, and rebuilt at 50k after.
    /// </summary>
    private static void S6Migration(bool big)
    {
        var sc = big ? "6-migration-552k" : "6-migration";
        if (big)
        {
            App.Kill();
            App.AssertNoForeign();
            Log.Info("rebuilding the environment with 552,000 items (long)");
            var rm = Env.Pwsh("Remove-TestEnv.ps1");
            var sw0 = Stopwatch.StartNew();
            var mk = Env.Pwsh("New-TestEnv.ps1", $"-BigItems 552000 -V2Exe \"{Env.DebugExe}\"", 4 * 3_600_000);
            Check(sc, "environment with 552,000 items", "created", mk.Code == 0, $"exit {mk.Code}", $"{sw0.Elapsed.TotalMinutes:F1} min; {Env.Tail(mk.Output, 200)}");
            if (mk.Code != 0)
            {
                return;
            }
        }

        Env.Reset();
        var swV1 = Stopwatch.StartNew();
        var v1 = Env.Pwsh("Lock-TestEnvV1.ps1", "", 3_600_000);
        var v1Time = swV1.Elapsed;
        var v1State = App.Folders.Select(f => Disk.Denies(f)).ToList();
        Check(sc, "v1.0 lock of the three folders", "inherited Deny Everyone on each (Locked-v1)", v1.Code == 0 && v1State.All(d => d.Contains("ContainerInherit")),
            string.Join(" / ", v1State), $"v1.0 lock took {v1Time.TotalSeconds:F0} s; {Env.Tail(v1.Output, 200)}");
        File.Copy(Path.Combine(App.ERoot, "app-v1", "folderlatch.settings.json"), Path.Combine(App.ExeDir, "folderlatch.settings.json"), true);

        // Visibility watch: an old path that exists AND can be listed, at any moment
        var visible = new List<string>();
        var stopWatch = false;
        var watcher = new Thread(() =>
        {
            while (!Volatile.Read(ref stopWatch))
            {
                foreach (var f in App.Folders)
                {
                    if (Disk.Exists(f) && Disk.Listable(f) && Disk.SettingsStatus().GetValueOrDefault(f) != "Adopted")
                    {
                        lock (visible)
                        {
                            visible.Add($"{DateTime.Now:HH:mm:ss.fff} {Path.GetFileName(f)} status {Disk.SettingsStatus().GetValueOrDefault(f)}");
                        }
                    }
                }

                Thread.Sleep(5);
            }
        }) { IsBackground = true };
        watcher.Start();

        var sw = Stopwatch.StartNew();
        App.Launch();
        var main = App.WaitMain(30_000);
        var v1Gone = WaitFor(() => !File.Exists(Path.Combine(App.ExeDir, "folderlatch.settings.json")) && File.Exists(App.Settings), 15_000);
        Check(sc, "settings migrated", "folderlatch2.settings.json written, v1 copy deleted", v1Gone, $"v3 {File.Exists(App.Settings)}; status {Disk.StatusText()}");
        // 2.0.2: the conversion shows only on the folder's row after the code; before the code just Locked.
        var converting = WaitFor(() => Disk.SettingsStatus().GetValueOrDefault(App.Big) == "Migrating", 15_000);
        Thread.Sleep(500);
        var hdr = App.Header(main);
        Check(sc, "status window while converting (no code)", "'Locked. Enter your code to see your folders.', nothing about updating, no names",
            converting && hdr == "Locked. Enter your code to see your folders." && Leaks(Win.AllTexts(main)).Count == 0, hdr);
        Check(sc, "tooltip while converting", "'FolderLatch (locked)', never 'updating'",
            !App.UiLogText().Contains("updating") && App.UiLogText().Contains("FolderLatch (locked)"), Env.Tail(App.UiLogText(), 200));
        var st = Disk.SettingsStatus();
        Check(sc, "Private-Big Migrating, folders hidden", "Big=Migrating; all three old paths absent",
            st.GetValueOrDefault(App.Big) == "Migrating" && App.Folders.All(f => !Disk.Exists(f)), Disk.StatusText() + "; " + Disk.States());

        // Restart in the middle of M2: kill, start again → resumes
        Thread.Sleep(2000);
        var progress = App.Header(main);
        App.Kill();
        var killedAt = sw.Elapsed;
        var statusAtKill = Disk.StatusText();
        main = Restart();
        var resumed = WaitFor(() => App.Header(main).StartsWith("Locked.", StringComparison.Ordinal), 15_000);
        Check(sc, "restart mid-conversion resumes", "Big still Migrating and hidden, window Locked (the row after the code says Updating…)",
            resumed && Disk.SettingsStatus().GetValueOrDefault(App.Big) == "Migrating" && !Disk.Exists(App.Big),
            $"killed at {killedAt.TotalSeconds:F0} s ({progress}); status {statusAtKill}; after restart {Disk.StatusText()}");

        // UI responsive during M2
        long worst = 0;
        var probe = Stopwatch.StartNew();
        while (probe.ElapsedMilliseconds < 5000)
        {
            Win.Responds(main, 10_000, out var ms);
            worst = Math.Max(worst, ms);
            Thread.Sleep(50);
        }

        Check(sc, "window responsive during conversion", "WM_NULL answered < 300 ms", worst < 300, $"worst {worst} ms over 5 s");

        // Row text after the code, Remove refused while updating, unlock waits: only while M2 still runs
        var unlockRequested = false;
        bool Converting() => Disk.SettingsStatus().GetValueOrDefault(App.Big) == "Migrating";
        if (!Converting())
        {
            var why = $"conversion already finished {sw.Elapsed.TotalSeconds:F0} s after the first start (covered by s6big)";
            Results.Skip(sc, "row while converting (after the code)", "'Updating… N items'", why);
            Results.Skip(sc, "Remove refused while converting", "'is being updated'", why);
            Results.Skip(sc, "unlock during conversion waits", "'unlocks when done'", why);
            goto finished;
        }

        App.EnterCodeFromMain(main);
        var row = App.Row(main, "Private-Big") ?? "";
        if (!Converting() && !row.Contains("Updating…"))
        {
            // 50,000 items convert in seconds: it may finish while the code is entered.
            var why = $"conversion finished while the code was entered, {sw.Elapsed.TotalSeconds:F0} s after the first start (covered by s6big)";
            Results.Skip(sc, "row while converting (after the code)", "'Updating… N items'", why + "; row: " + row);
            Results.Skip(sc, "Remove refused while converting", "'is being updated'", why);
            Results.Skip(sc, "unlock during conversion waits", "'unlocks when done'", why);
            goto finished;
        }

        Check(sc, "row while converting (after the code)", "'Updating… N items'", row.Contains("Updating…") && !row.Contains("did not finish"), row);
        var sf = App.OpenSettings(main);
        var rem = Win.Children(Win.Children(sf).FirstOrDefault(c => Win.AccName(c).StartsWith("Private-Big,"))).FirstOrDefault(c => Win.AccName(c) == "Remove from FolderLatch");
        Win.Click(rem);
        var box = App.WaitBox();
        if (box is { } b0)
        {
            Win.ClickDialogButton(b0.Box, 2);
        }

        Win.Click(Win.Child(sf, "Cancel"));
        Win.WaitGone(sf);
        Check(sc, "Remove refused while converting", "'“Private-Big” is being updated...'", box?.Text.Contains("is being updated") == true, box?.Text ?? "(none)");

        // Unlock waits for the conversion
        main = App.ShowMain();
        if (App.Rows(main).Count == 0)
        {
            App.EnterCodeFromMain(main);
        }

        var unlockBtn = App.RowButton(main, "Private-Big", "Unlock");
        if (unlockBtn is not null)
        {
            Win.Click(unlockBtn);
            unlockRequested = true;
            Thread.Sleep(800);
        }

        var waitRow = App.Row(main, "Private-Big") ?? "";
        Check(sc, "unlock during conversion waits", "row 'Updating… · unlocks when done', folder still hidden",
            unlockBtn is not null && waitRow.Contains("unlocks when done") && !Disk.Exists(App.Big), waitRow);

    finished:
        // Wait for M2 to finish (Status Adopted) and the deferred unlock
        var limit = big ? 3 * 3_600_000 : 1_800_000;
        var restartAt = sw.Elapsed;
        string? failedNote = null;
        var done = WaitFor(() =>
        {
            if (Disk.SettingsStatus().GetValueOrDefault(App.Big) == "Adopted")
            {
                return true;
            }

            var r = App.Main() is { } mw ? App.Row(mw, "Private-Big") ?? "" : "";
            if (r.Contains("did not finish")) // 2.0.2: on the row after the code only, no tray message
            {
                failedNote = r + " / " + Env.Tail(App.UiLogText(), 200);
                return true;
            }

            return false;
        }, limit, 1000) && failedNote is null;
        var m2 = sw.Elapsed;
        var afterRestart = m2 - restartAt;
        var unlockedAfter = failedNote is null && (!unlockRequested || WaitFor(() => Disk.State(App.Big) == "Unlocked", 30_000));
        Check(sc, "conversion finishes; the waiting unlock runs", "Big Adopted, then Unlocked",
            done && unlockedAfter, $"{Disk.StatusText()}; Big {Disk.State(App.Big)}{(failedNote is null ? "" : "; FAILED: " + failedNote)}",
            $"total from first start {m2.TotalSeconds:F0} s (incl. kill+restart at {killedAt.TotalSeconds:F0} s; second run {afterRestart.TotalSeconds:F0} s); v1.0 lock took {v1Time.TotalSeconds:F0} s");
        Volatile.Write(ref stopWatch, true);
        watcher.Join();
        if (failedNote is not null)
        {
            App.Kill();
            return;
        }

        Check(sc, "folders never visible during conversion", "no old path listable before the unlock", visible.Count == 0,
            visible.Count == 0 ? "never visible" : $"{visible.Count} sightings, first {visible.First()}");

        // Old deny gone: sample right away, then full scan of every folder (unlocked)
        main = App.ShowMain();
        main = EnsureAllUnlocked(main);
        var sample = App.Folders.SelectMany(f => new[] { f, Path.Combine(f, "Readme-Private.txt") }).Select(p => (p, d: Disk.Denies(p))).Where(x => x.d.Length > 0).ToList();
        Check(sc, "sample: no deny on folder roots and known files", "none", sample.Count == 0, sample.Count == 0 ? "none" : string.Join("; ", sample.Select(x => x.p + " " + x.d)));
        foreach (var f in App.Folders)
        {
            var swScan = Stopwatch.StartNew();
            var (n, bad, ex) = Disk.DenyScan(f);
            Check(sc, "full scan: no deny entry anywhere in " + Path.GetFileName(f), "0 objects with a Deny Everyone entry", bad == 0,
                $"{n} objects checked, {bad} with deny", (ex.Count > 0 ? string.Join("; ", ex) + "; " : "") + $"{swScan.Elapsed.TotalSeconds:F0} s");
        }

        var attrs = App.Folders.Select(f => Disk.Attr(Disk.IdFolders.GetValueOrDefault(f) ?? f)).ToList();
        Check(sc, "converted folders: no Hidden/System left", "id folders not Hidden/System", attrs.All(a => a is { } x && !x.HasFlag(FileAttributes.Hidden) && !x.HasFlag(FileAttributes.System)),
            string.Join(" / ", attrs));
        Check(sc, "converted folders: all files", "counts as created", App.Folders.All(CountOk), string.Join("; ", App.Folders.Select(CountText)));
        LockAllUi(main);
        Check(sc, "converted folders lock the v2 way", "all Locked (absent + store)", Disk.AllState("Locked"), Disk.States());
        App.Kill();

        if (big)
        {
            Log.Info("rebuilding the standard 50k environment");
            Env.Pwsh("Remove-TestEnv.ps1");
            var mk = Env.Pwsh("New-TestEnv.ps1", $"-V2Exe \"{Env.DebugExe}\"", 3_600_000);
            Check(sc, "standard 50k environment rebuilt", "created", mk.Code == 0, $"exit {mk.Code}");
        }
    }
}
