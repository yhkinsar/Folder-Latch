using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>2. Lock / unlock from the window, code prompt delays, Lock all, shortcut, --lock, auto-lock, lock on start, session events.</summary>
    private static void S2LockUnlock()
    {
        const string sc = "2-lock-unlock";
        var main = FreshSetup();

        // Lock all
        var sw = Stopwatch.StartNew();
        var locked = LockAllUi(main);
        Check(sc, "Lock all (window)", "all three Locked on disk", locked, Disk.States(), $"{sw.ElapsedMilliseconds} ms until all locked on disk");
        WaitFor(() => App.Header(main).StartsWith("Locked."), 3000);
        var h = App.Header(main);
        Check(sc, "header after Lock all", "Locked. Enter your code to see your folders.", h == "Locked. Enter your code to see your folders.", h);
        Check(sc, "Lock all disabled when all locked", "button disabled", !Win.IsWindowEnabled(Win.Child(main, "Lock &all")!.Value), "enabled=" + Win.IsWindowEnabled(Win.Child(main, "Lock &all")!.Value));

        // Wrong codes and delays
        Win.Click(Win.Child(main, "&Unlock…"));
        var prompt = Win.WaitTop(x => x != main && Win.Title(x).StartsWith("Unlock ")) ?? throw new Exception("no prompt");
        string PromptText() => string.Join(" | ", Win.AllTexts(prompt).Where(t => t.Contains("code", StringComparison.OrdinalIgnoreCase) && (t.Contains("Wrong") || t.Contains("Too many"))));
        var msgs = new List<string>();
        for (var i = 1; i <= 3; i++)
        {
            App.EnterCode(prompt, "wrong" + i, "Unlock");
            Thread.Sleep(400);
            msgs.Add(PromptText());
        }

        Check(sc, "wrong codes 1-2", "'Wrong code.'", msgs[0].Contains("Wrong code.") && msgs[1].Contains("Wrong code."), msgs[0] + " / " + msgs[1]);
        Check(sc, "3rd wrong code → 30 s delay", "Too many wrong codes ... 30 s", msgs[2].Contains("30 s"), msgs[2]);
        var ok = Win.Child(prompt, "Unlock");
        Check(sc, "Unlock button disabled during delay", "disabled", ok is { } okb && !Win.IsWindowEnabled(okb), ok is null ? "not found" : "enabled=" + Win.IsWindowEnabled(ok.Value));
        Thread.Sleep(31_000);
        App.EnterCode(prompt, "wrong4", "Unlock");
        Thread.Sleep(400);
        var m4 = PromptText();
        Check(sc, "4th wrong code → delay doubles", "... 60 s", m4.Contains("60 s"), m4);
        Thread.Sleep(61_000);
        App.EnterCode(prompt, App.Code, "Unlock");
        var gone = Win.WaitGone(prompt);
        Thread.Sleep(500);
        var rows = App.Rows(main);
        Check(sc, "right code after delay → folder list", "3 rows, all Locked", gone && rows.Count == 3 && rows.All(r => r.EndsWith(", Locked")), string.Join(" / ", rows));

        // Unlock one row; busy text
        var seen = new List<string>();
        Win.Click(App.RowButton(main, "Private-Docs", "Unlock"), 0);
        var t0 = Stopwatch.StartNew();
        while (t0.ElapsedMilliseconds < 2500)
        {
            var r = App.Row(main, "Private-Docs") ?? "";
            if (seen.Count == 0 || seen[^1] != r)
            {
                seen.Add(r);
            }

            if (Disk.State(App.Docs) == "Unlocked" && r.Contains("Unlocked"))
            {
                break;
            }

            Thread.Sleep(10);
        }

        var unlockMs = t0.ElapsedMilliseconds;
        Check(sc, "row Unlock unlocks only that folder", "Docs Unlocked, others Locked",
            Disk.State(App.Docs) == "Unlocked" && Disk.State(App.Big) == "Locked" && Disk.State(App.Photos) == "Locked", Disk.States(), $"{unlockMs} ms; row texts seen: {string.Join(" → ", seen)}");
        Check(sc, "row status while/after unlocking", "Unlocking… (if slow) then Unlocked", seen.Any(s => s.EndsWith(", Unlocked") || s.Contains("Locks in")), string.Join(" → ", seen));
        Check(sc, "unlocked folder readable by its path", "letter1.txt readable", Disk.CanRead(Path.Combine(App.Docs, @"Letters\letter1.txt")), Disk.ReadError(Path.Combine(App.Docs, @"Letters\letter1.txt")));
        Check(sc, "Open button only on unlocked rows", "Docs has Open, Big has none",
            App.RowButton(main, "Private-Docs", "Open in File Explorer") is not null && App.RowButton(main, "Private-Big", "Open in File Explorer") is null, "");

        // Lock the row again → list closes (last unlocked)
        Win.Click(App.RowButton(main, "Private-Docs", "Lock this folder"));
        var relocked = WaitFor(() => Disk.State(App.Docs) == "Locked", 5000);
        WaitFor(() => App.Rows(main).Count == 0, 3000);
        Check(sc, "row Lock locks it; list closes when the last unlocked folder locks", "Docs Locked, list hidden",
            relocked && App.Rows(main).Count == 0, Disk.States() + "; rows=" + App.Rows(main).Count);

        // --lock from a second process while the app runs
        Unlock(main, "Private-Photos");
        Unlock(main, "Private-Docs");
        WaitFor(() => Disk.State(App.Photos) == "Unlocked" && Disk.State(App.Docs) == "Unlocked", 5000);
        using (var p = App.Start("--lock"))
        {
            var exited = p.WaitForExit(30_000);
            var code = exited ? p.ExitCode : -1;
            Check(sc, "--lock while the app runs", "exit 0, all Locked", exited && code == 0 && Disk.AllState("Locked"), $"exit {code}; {Disk.States()}");
        }

        var uiMs = TimeTo(() => App.Header(main).StartsWith("Locked.") || App.Rows(main).Count == 0, 5000);
        Check(sc, "app notices the --lock (watcher)", "window back to Locked without action", uiMs >= 0, App.Header(main) + $"; rows {App.Rows(main).Count}", $"{uiMs} ms");

        // Settings: auto-lock 1 min, Start with Windows ON (exercises the Run key and its restore)
        var sf = App.OpenSettings(main);
        Flows.SetAutoLock(sf, 1);
        Flows.SetToggle(sf, "Start with Windows (in the tray)", true);
        var boxes = Flows.Accept(sf, "Save", 2000);
        Win.WaitGone(sf, 5000);
        WaitFor(() => Disk.RunKey() != "(absent)", 5000);
        var rk = Disk.RunKey();
        Check(sc, "Settings: Start with Windows on writes the Run value", $"\"{App.Exe}\" --tray", rk == $"\"{App.Exe}\" --tray", rk, string.Join(" / ", boxes));
        WaitFor(() => File.ReadAllText(App.Settings).Contains("\"AutoLockMinutes\": 1"), 3000);
        Check(sc, "Settings saved (auto-lock 1)", "AutoLockMinutes 1 in the file", File.ReadAllText(App.Settings).Contains("\"AutoLockMinutes\": 1"), "");

        // Auto-lock, counted per folder
        Unlock(main, "Private-Photos");
        WaitFor(() => Disk.State(App.Photos) == "Unlocked", 5000);
        var photosAt = Stopwatch.StartNew();
        Thread.Sleep(300);
        var rowText = App.Row(main, "Private-Photos") ?? "";
        Check(sc, "row shows the auto-lock countdown", "Locks in 1 min", rowText.Contains("Locks in 1 min"), rowText);
        Thread.Sleep(30_000);
        Unlock(main, "Private-Docs");
        WaitFor(() => Disk.State(App.Docs) == "Unlocked", 5000);
        var photosLockedAt = TimeTo(() => Disk.State(App.Photos) == "Locked", 45_000, 200);
        var photosTotal = photosAt.ElapsedMilliseconds;
        Check(sc, "auto-lock after 1 min (first folder)", "Photos locks ~60 s after its unlock, Docs still unlocked",
            photosLockedAt >= 0 && photosTotal is > 55_000 and < 70_000 && Disk.State(App.Docs) == "Unlocked", $"{Disk.States()}", $"Photos locked {photosTotal / 1000.0:F1} s after unlock");
        var docsLocked = WaitFor(() => Disk.State(App.Docs) == "Locked", 40_000, 200);
        Check(sc, "auto-lock counted per folder (second folder)", "Docs locks ~30 s later", docsLocked, Disk.States(), $"{photosAt.ElapsedMilliseconds / 1000.0:F1} s after Photos unlock");
        var log = App.UiLogText();
        Check(sc, "auto-lock balloon", "'A folder was locked automatically.' (no name)", log.Contains("A folder was locked automatically."), Env.Tail(log, 300));

        // Session lock (WM_WTSSESSION_CHANGE to the SystemEvents window; the real session is not touched)
        // The last auto-lock closes the list a moment after the disk shows Locked: wait for that before unlocking again.
        WaitFor(() => App.Rows(main).Count == 0, 3000);
        EnsureUnlocked(main, "Private-Big");
        var bw = Win.TopWindows(false).FirstOrDefault(x => Win.ClassOf(x).StartsWith(".NET-BroadcastEventWindow", StringComparison.Ordinal));
        Check(sc, "SystemEvents window found", "found", bw != IntPtr.Zero, Win.ClassOf(bw));
        Win.PostMessage(bw, Win.WM_WTSSESSION_CHANGE, 7 /*WTS_SESSION_LOCK*/, 0);
        var lockMs = TimeTo(() => Disk.AllState("Locked"), 5000);
        WaitFor(() => App.Rows(main).Count == 0, 3000); // 2.0.3: the list closes once the lock has finished
        Check(sc, "Windows lock (simulated) locks all", "all Locked, list hidden", lockMs >= 0 && App.Rows(main).Count == 0, Disk.States(), $"{lockMs} ms");
        Win.PostMessage(bw, Win.WM_WTSSESSION_CHANGE, 8 /*WTS_SESSION_UNLOCK*/, 0);

        // Session ending (WM_QUERYENDSESSION to the SystemEvents window): locks, app keeps running
        EnsureUnlocked(main, "Private-Big");
        Win.SendMessageTimeoutN(bw, Win.WM_QUERYENDSESSION, 0, 0, 2, 10_000, out _);
        var endOk = Disk.AllState("Locked");
        Check(sc, "sign-out/shutdown starting (simulated SessionEnding) locks synchronously", "all Locked when the message returns", endOk, Disk.States());
        Thread.Sleep(500);
        EnsureUnlocked(main, "Private-Big");
        Check(sc, "after a cancelled shutdown the app keeps working", "unlock works again", Disk.State(App.Big) == "Unlocked", Disk.States());

        // Lock on start: unlocked + app killed (crash) → start with "lock on start" → locked
        App.Kill();
        EditSettings(s => s["LockOnStart"] = true);
        main = Restart();
        var losMs = TimeTo(() => Disk.AllState("Locked"), 10_000);
        Check(sc, "lock on start", "folder left unlocked by a crash is locked at start", losMs >= 0, Disk.States(), $"{losMs} ms after launch");

        // Shortcut: Ctrl+Alt+L is held by another app on this PC → warning; then Ctrl+Alt+Shift+F9 works
        App.Kill();
        EditSettings(s => { s["HotkeyEnabled"] = true; s["LockHotkey"] = "Ctrl+Alt+L"; });
        File.Delete(App.UiLog);
        main = Restart();
        Thread.Sleep(800);
        var texts = Win.AllTexts(main);
        var taken = texts.FirstOrDefault(t => t.Contains("used by another app")) ?? "";
        Check(sc, "shortcut taken at start → red warning in the window", "'The lock shortcut Ctrl+Alt+L is used by another app...'", taken.Contains("Ctrl+Alt+L"), taken);
        Check(sc, "shortcut taken at start → tray message", "balloon '... already used by another app'", App.UiLogText().Contains("already used by another app"), Env.Tail(App.UiLogText(), 300));

        App.Kill();
        EditSettings(s => { s["HotkeyEnabled"] = true; s["LockHotkey"] = "Ctrl+Alt+Shift+F9"; });
        main = Restart();
        Thread.Sleep(800);
        var hk = Win.AllTexts(main).FirstOrDefault(t => t.Contains("Press ")) ?? "";
        Check(sc, "free shortcut registered", "Press Ctrl+Alt+Shift+F9 in any app ...", hk.Contains("Ctrl+Alt+Shift+F9"), hk);
        EnsureUnlocked(main, "Private-Photos");
        File.Delete(App.UiLog);
        foreach (var w in Win.TopWindows(false))
        {
            Win.PostMessage(w, Win.WM_HOTKEY, 0x4C41, 0);
        }

        var hkMs = TimeTo(() => Disk.AllState("Locked"), 5000);
        Check(sc, "lock shortcut (WM_HOTKEY) locks all", "all Locked + balloon 'All folders locked.'", hkMs >= 0 && WaitFor(() => App.UiLogText().Contains("All folders locked."), 3000),
            Disk.States(), $"{hkMs} ms; log: {Env.Tail(App.UiLogText(), 200)}");

        // UI stays responsive while a big folder is locked/unlocked (v2: ms)
        EnsureUnlocked(main, "Private-Big");
        Win.Click(Win.Child(main, "Lock &all"), 0);
        long worst = 0;
        var probe = Stopwatch.StartNew();
        while (probe.ElapsedMilliseconds < 2000)
        {
            Win.Responds(main, 5000, out var ms);
            worst = Math.Max(worst, ms);
            Thread.Sleep(20);
        }

        Check(sc, "window responsive during Lock all", "WM_NULL answered < 300 ms", worst < 300 && Disk.AllState("Locked"), $"worst {worst} ms; {Disk.States()}");

        // Exit through the session-ended path (WM_ENDSESSION): lock, no UI
        EnsureUnlocked(main, "Private-Docs");
        bw = Win.TopWindows(false).FirstOrDefault(x => Win.ClassOf(x).StartsWith(".NET-BroadcastEventWindow", StringComparison.Ordinal));
        Win.SendMessageTimeoutN(bw, Win.WM_ENDSESSION, 1, 0, 2, 10_000, out _);
        Check(sc, "session ended (simulated) locks all", "all Locked", WaitFor(() => Disk.AllState("Locked"), 3000), Disk.States());
        App.Kill();

        // Run key restore path (tools/testenv/Restore-RunKey.ps1)
        var before = Disk.RunKey();
        var (rc, outp) = Env.Pwsh("Restore-RunKey.ps1");
        Check(sc, "Restore-RunKey.ps1 restores 'did not exist'", "value removed", before != "(absent)" && rc == 0 && Disk.RunKey() == "(absent)", $"before '{before}', exit {rc}, now {Disk.RunKey()}", Env.Tail(outp, 200));
    }

    /// <summary>Makes sure the list is shown (code) and the folder is unlocked.</summary>
    private static void EnsureUnlocked(IntPtr main, string name)
    {
        var path = App.Folders.First(f => Path.GetFileName(f) == name);
        if (Disk.State(path) == "Unlocked")
        {
            return;
        }

        if (App.Rows(main).Count == 0)
        {
            if (Win.Child(main, "&Unlock…") is null)
            {
                main = App.ShowMain();
            }

            App.EnterCodeFromMain(main);
        }

        Win.Click(App.RowButton(main, name, "Unlock") ?? throw new Exception("no Unlock for " + name + ": " + string.Join(" / ", App.Rows(main))));
        if (!WaitFor(() => Disk.State(path) == "Unlocked", 8000))
        {
            throw new Exception("could not unlock " + name + ": " + Disk.States() + " boxes: " + string.Join(" / ", App.DismissBoxes()));
        }
    }

    /// <summary>Edits the v3 settings file (app not running).</summary>
    private static void EditSettings(Action<JsonObject> change)
    {
        if (App.Running)
        {
            throw new Exception("edit settings only while the app is not running");
        }

        var node = JsonNode.Parse(File.ReadAllText(App.Settings))!.AsObject();
        change(node);
        File.WriteAllText(App.Settings, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}
