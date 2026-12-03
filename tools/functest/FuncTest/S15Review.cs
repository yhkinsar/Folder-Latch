using System.Diagnostics;
using System.Globalization;

namespace FuncTest;

internal static partial class Scenarios
{
    private const string ShowEventName = @"Local\FolderLatch.Show.7f3c2a91";

    /// <summary>
    /// 15. Review after 2.0 (REVIEW-PLAN A, B, C, D; docs/benchmarks/2026-12-03/review-after-2.0.md): start-up, open latency
    /// of the status window, code prompt and Settings, memory and GDI/USER objects after the trim (written to
    /// <c>review-windows-&lt;variant&gt;.csv</c>, FUNCTEST_VARIANT labels the build), then regression checks: <c>--lock</c>
    /// from a second process refreshes the running copy while its window is hidden, the code prompt does not wake up while
    /// no wrong-code delay runs, the delay still counts down and ends, and <c>taskkill</c> without <c>/f</c> locks every
    /// folder and ends the app instead of leaving it running without its hidden windows.
    /// </summary>
    private static void S15Review()
    {
        const string sc = "15-review";
        var variant = Environment.GetEnvironmentVariable("FUNCTEST_VARIANT") ?? "build";
        var inv = CultureInfo.InvariantCulture;
        var rows = new List<string> { "variant,measure,round,value,unit,note" };
        void Row(string measure, int round, double value, string unit, string note = "") =>
            rows.Add(string.Join(",", variant, measure, round, value.ToString("F1", inv), unit, note.Replace(',', ';')));
        void Mem(string measure, int round, Sample s)
        {
            Row(measure + ": private", round, s.PrivMB, "MB");
            Row(measure + ": working set", round, s.WsMB, "MB");
            Row(measure + ": GDI", round, s.Gdi, "objects");
            Row(measure + ": USER", round, s.User, "objects");
            Row(measure + ": handles", round, s.Handles, "handles");
            Row(measure + ": threads", round, s.Threads, "threads");
        }

        var clock = Stopwatch.StartNew();
        var main = FreshSetup();
        LockAllUi(main);

        // FUNCTEST_S15_ONLY=taskkill: only the taskkill check (diagnosis).
        if (Environment.GetEnvironmentVariable("FUNCTEST_S15_ONLY") == "taskkill")
        {
            TaskkillCheck(sc, main);
            return;
        }

        // ---- Start-up, 3 rounds: --tray until the UI thread pumps messages; no arguments until the status window shows.
        for (var round = 1; round <= 3; round++)
        {
            App.Kill();
            Thread.Sleep(1500);
            var sw = Stopwatch.StartNew();
            App.Launch("--tray");
            var tid = App.LastThreadId;
            var ready = WaitPumping(tid, 30_000) ? sw.ElapsedMilliseconds : -1;
            var atReady = Take(clock);
            Row("start-up --tray: tray ready", round, ready, "ms");
            Row("start-up --tray: CPU at ready", round, atReady.CpuMs, "ms");
            Row("start-up --tray: private at ready", round, atReady.PrivMB, "MB");
            Thread.Sleep(15_000);
            Mem("tray only (window never shown), 15 s after start", round, Take(clock));
            App.Kill();
            Thread.Sleep(1500);
            sw.Restart();
            App.Launch("");
            tid = App.LastThreadId;
            var shown = WaitMainShown(tid, 30_000) ? sw.ElapsedMilliseconds : -1;
            Row("start-up (no arguments): status window shown", round, shown, "ms");
        }

        // ---- Status window: open (show event, like a second start) and close (X) 5 times; memory after each trim.
        App.Kill();
        Thread.Sleep(1500);
        App.Launch("--tray");
        var mainTid = App.LastThreadId;
        WaitPumping(mainTid, 30_000);
        Thread.Sleep(10_000);
        Mem("tray only, before the first open", 0, Take(clock));
        using (var show = EventWaitHandle.OpenExisting(ShowEventName))
        {
            for (var round = 1; round <= 5; round++)
            {
                var sw = Stopwatch.StartNew();
                show.Set();
                var ms = WaitMainShown(mainTid, 10_000) ? sw.ElapsedMilliseconds : -1;
                Row("status window open", round, ms, "ms", round == 1 ? "first open" : "re-open");
                Thread.Sleep(1000);
                Mem("status window open", round, Take(clock));
                main = App.Main() ?? throw new Exception("status window not found");
                Win.CloseLikeX(main);
                Win.WaitGone(main, 5000);
                Thread.Sleep(8000); // the one-shot trim runs 5 s after the window hides
                Mem("after close + trim", round, Take(clock));
            }
        }

        // ---- Code prompt and Settings open latency (both are created on open and disposed on close).
        main = App.ShowMain();
        for (var round = 1; round <= 3; round++)
        {
            var sw = Stopwatch.StartNew();
            Win.Click(Win.Child(main, "&Unlock…"), 0);
            var prompt = Win.WaitTop(x => x != main && Win.Title(x).StartsWith("Unlock ", StringComparison.Ordinal) && Win.Responds(x, 2000, out _), 10_000)
                         ?? throw new Exception("no code prompt");
            Row("Unlock… code prompt open", round, sw.ElapsedMilliseconds, "ms");
            if (round == 1)
            {
                // Wake-ups while the prompt waits for the code (no wrong-code delay): UI thread and whole process.
                Thread.Sleep(2000);
                var a = Take(clock);
                Thread.Sleep(20_000);
                var b = Take(clock);
                var ui = b.Threads_.GetValueOrDefault(mainTid) - a.Threads_.GetValueOrDefault(mainTid);
                var all = Switches(a, b);
                var secs = b.Sec - a.Sec;
                Row("code prompt idle: UI-thread context switches", round, ui / secs, "per s", $"{ui} in {secs:F0} s");
                Row("code prompt idle: process context switches", round, all / secs, "per s", $"{all} in {secs:F0} s");
                Row("code prompt idle: CPU", round, b.CpuMs - a.CpuMs, "ms", $"in {secs:F0} s");
                Log.Info($"code prompt idle: {ui} UI-thread / {all} process context switches in {secs:F0} s, {b.CpuMs - a.CpuMs:F0} ms CPU");
            }

            Win.Click(Win.Child(prompt, "Cancel"));
            Win.WaitGone(prompt);
            Thread.Sleep(500);

            sw.Restart();
            Win.Click(Win.Child(main, "&Settings"), 0);
            var sp = Win.WaitTop(h => h != main && Win.Child(h, "Continue") is not null && Win.Responds(h, 2000, out _), 10_000) ?? throw new Exception("no settings code prompt");
            Row("Settings: code prompt open", round, sw.ElapsedMilliseconds, "ms");
            App.EnterCode(sp, App.Code, "Continue");
            sw.Restart();
            var sf = Win.WaitTop(h => h != main && Win.Child(h, "Save") is not null && Win.Responds(h, 2000, out _), 10_000) ?? throw new Exception("no settings window");
            Row("Settings open after the code", round, sw.ElapsedMilliseconds, "ms", "includes the code check (1,000 PBKDF2 iterations in the test settings)");
            Thread.Sleep(1000);
            Mem("Settings open", round, Take(clock));
            Win.Click(Win.Child(sf, "Cancel"));
            Win.WaitGone(sf);
            Thread.Sleep(500);
        }

        Win.CloseLikeX(main);
        Thread.Sleep(8000);
        Mem("after prompts and Settings, closed + trim", 0, Take(clock));
        var outDir = OutDir;
        Directory.CreateDirectory(outDir);
        File.WriteAllLines(Path.Combine(outDir, $"review-windows-{variant}.csv"), rows);

        // ---- --lock from a second process while the window is hidden: the tray (tooltip) follows without any action.
        main = App.ShowMain();
        Unlock(main, "Private-Docs");
        WaitFor(() => Disk.State(App.Docs) == "Unlocked", 5000);
        Win.CloseLikeX(main);
        Win.WaitGone(main, 5000);
        Thread.Sleep(1500);
        var logBefore = App.UiLogText().Length;
        using (var p = App.Start("--lock"))
        {
            var exited = p.WaitForExit(30_000);
            Check(sc, "--lock while the window is hidden", "exit 0, all Locked", exited && p.ExitCode == 0 && Disk.AllState("Locked"), $"exit {(exited ? p.ExitCode : -1)}; {Disk.States()}");
        }

        var trayMs = TimeTo(() => App.UiLogText()[logBefore..].Contains("(locked)", StringComparison.Ordinal), 5000);
        Check(sc, "--lock while the window is hidden: running copy's tray refreshes", "tooltip '… (locked)' within 2 s, no user action",
            trayMs is >= 0 and < 2000, Env.Tail(App.UiLogText()[logBefore..].Trim(), 200), $"{trayMs} ms after --lock exited");

        // ---- Wrong-code delay: the countdown still counts and ends (the timer runs only while the delay is active).
        main = App.ShowMain();
        Win.Click(Win.Child(main, "&Unlock…"));
        var wp = Win.WaitTop(x => x != main && Win.Title(x).StartsWith("Unlock ", StringComparison.Ordinal)) ?? throw new Exception("no prompt");
        string DelayText() => Win.AllTexts(wp).FirstOrDefault(t => t.StartsWith("Too many", StringComparison.Ordinal) || t.StartsWith("Wrong", StringComparison.Ordinal)) ?? "";
        for (var i = 1; i <= 3; i++)
        {
            App.EnterCode(wp, "wrong" + i, "Unlock");
            Thread.Sleep(400);
        }

        var t1 = DelayText();
        var d0 = Take(clock);
        Thread.Sleep(2600);
        var d1 = Take(clock);
        var t2 = DelayText();
        var uiBlocked = d1.Threads_.GetValueOrDefault(mainTid) - d0.Threads_.GetValueOrDefault(mainTid);
        Log.Info($"prompt during the wrong-code delay (code box disabled, countdown timer on): {uiBlocked} UI-thread context switches in {d1.Sec - d0.Sec:F1} s");
        static int Secs(string t) => System.Text.RegularExpressions.Regex.Match(t, @"(\d+) s") is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
        Check(sc, "wrong-code delay counts down", "seconds shown go down while the prompt is open", Secs(t1) > 0 && Secs(t2) > 0 && Secs(t2) < Secs(t1), $"'{t1}' → '{t2}'");
        var okButton = Win.Child(wp, "Unlock");
        var reEnabled = WaitFor(() => okButton is { } b && Win.IsWindowEnabled(b), 35_000, 200);
        Thread.Sleep(800);
        var t3 = DelayText();
        Check(sc, "wrong-code delay ends by itself", "Unlock enabled again and the delay text cleared after ~30 s", reEnabled && !t3.StartsWith("Too many", StringComparison.Ordinal), $"enabled={reEnabled}; text '{t3}'");
        var aa = Take(clock);
        Thread.Sleep(10_000);
        var bb = Take(clock);
        var uiAfter = bb.Threads_.GetValueOrDefault(mainTid) - aa.Threads_.GetValueOrDefault(mainTid);
        Log.Info($"code prompt after the delay ended (code box enabled, no countdown): {uiAfter} UI-thread context switches in {bb.Sec - aa.Sec:F0} s, {bb.CpuMs - aa.CpuMs:F0} ms CPU");
        App.EnterCode(wp, App.Code, "Unlock");
        Win.WaitGone(wp);
        Thread.Sleep(500);
        Win.CloseLikeX(main);
        Win.WaitGone(main, 5000);
        Thread.Sleep(500);

        TaskkillCheck(sc, main);
    }

    /// <summary>
    /// taskkill without /f (it posts WM_CLOSE to top-level windows of the process), with one folder unlocked: once with the
    /// status window hidden, once with it open (taskkill picks the windows by z-order, so the result can differ).
    /// </summary>
    private static void TaskkillCheck(string sc, IntPtr main)
    {
        foreach (var open in new[] { false, true })
        {
            if (!App.Running)
            {
                App.Launch("--tray");
                WaitPumping(App.MainThreadId, 30_000);
            }

            var uiThread = App.MainThreadId;
            main = App.ShowMain();
            Thread.Sleep(300);
            var rowsWithoutCode = App.Rows(main);
            Check(sc, $"taskkill case '{(open ? "open" : "hidden")}': window shows no folders before the code", "no rows", rowsWithoutCode.Count == 0, string.Join(" / ", rowsWithoutCode));
            if (rowsWithoutCode.Count == 0)
            {
                App.EnterCodeFromMain(main);
            }

            if (Disk.State(App.Photos) != "Unlocked")
            {
                Unlock(main, "Private-Photos");
                WaitFor(() => Disk.State(App.Photos) == "Unlocked", 5000);
            }

            if (!open)
            {
                Win.CloseLikeX(main);
                Win.WaitGone(main, 5000);
            }

            Thread.Sleep(1000);
            var before = Win.TopWindows(visibleOnly: false).Select(h => (h, Name: ShortWindowName(h), Thread: Win.GetWindowThreadProcessId(h, out uint _))).ToList();
            var pid = App.Proc!.Id;
            var code = App.RunOnDesk(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), $"/pid {pid}");
            var ended = App.WaitExit(15_000);
            var states = Disk.States();
            if (!ended)
            {
                Log.Info($"after taskkill: status window visible={Win.IsWindowVisible(main)}");
            }

            var appWindows = before.Where(w => w.Thread == uiThread || w.Name.StartsWith(".NET-Broadcast", StringComparison.Ordinal)).ToList();
            var report = string.Join(", ", appWindows.Select(w => $"{w.Name}{(Win.IsWindow(w.h) ? "" : " DESTROYED")}"));
            Log.Info($"taskkill ({(open ? "window open" : "window hidden")}): exit {code}, ended {ended}; UI thread {uiThread}; all windows (thread): " +
                     string.Join(", ", before.Select(w => $"{w.Name}({w.Thread}){(Win.IsWindow(w.h) ? "" : " DESTROYED")}")));
            var intact = !ended && appWindows.All(w => Win.IsWindow(w.h));
            Check(sc, $"taskkill /pid without /f, status window {(open ? "open" : "hidden")}",
                "either every folder locked and the app ended, or the app kept all its windows (hotkey, tray, SystemEvents); never running without them",
                (ended && Disk.AllState("Locked")) || intact, $"taskkill exit {code}; ended={ended}; windows intact={intact}; {states}",
                ended ? "(process ended)" : "app windows: " + report);
            if (!ended && appWindows.Any(w => !Win.IsWindow(w.h)))
            {
                App.Kill(); // its windows are gone: restart for the next case
            }
        }

        // A WM_CLOSE posted straight to each hidden window of the app (what a close tool that closes every window does).
        if (!App.Running)
        {
            App.Launch("--tray");
            WaitPumping(App.MainThreadId, 30_000);
        }

        {
            var m2 = App.ShowMain();
            if (App.Rows(m2).Count == 0)
            {
                App.EnterCodeFromMain(m2);
            }

            if (Disk.State(App.Photos) != "Unlocked")
            {
                Unlock(m2, "Private-Photos");
                WaitFor(() => Disk.State(App.Photos) == "Unlocked", 5000);
            }

            Win.CloseLikeX(m2);
            Win.WaitGone(m2, 5000);
            Thread.Sleep(1000);
            var hidden = Win.TopWindows(visibleOnly: false)
                .Where(h => !Win.IsWindowVisible(h) && (Win.GetWindowThreadProcessId(h, out uint _) == App.MainThreadId || ShortWindowName(h).StartsWith(".NET-Broadcast", StringComparison.Ordinal))
                            && !ShortWindowName(h).StartsWith("IME", StringComparison.Ordinal) && !ShortWindowName(h).StartsWith("MSCTF", StringComparison.Ordinal)
                            && !ShortWindowName(h).Contains("tooltips", StringComparison.Ordinal))
                .ToList();
            var results = new List<string>();
            foreach (var h in hidden)
            {
                var name = ShortWindowName(h);
                if (!App.Running)
                {
                    break;
                }

                Win.PostMessage(h, Win.WM_CLOSE, 0, 0);
                Thread.Sleep(500);
                results.Add($"{name}: {(Win.IsWindow(h) ? "kept" : "gone")}");
            }

            var ended = App.WaitExit(10_000);
            Log.Info("direct WM_CLOSE: " + string.Join(", ", results) + $"; process ended={ended}; {Disk.States()}");
            Check(sc, "WM_CLOSE posted to each hidden window of the app (hotkey, tray, SystemEvents), one folder unlocked",
                "every folder locked and the app ended (not left running without these windows)", ended && Disk.AllState("Locked"),
                string.Join(", ", results) + $"; ended={ended}; {Disk.States()}");
        }

        App.Kill();
    }

    private static string ShortWindowName(IntPtr h)
    {
        var c = Win.ClassOf(h);
        var k = c.IndexOf(".app.", StringComparison.Ordinal);
        c = k > 0 ? c[..k] : c.StartsWith(".NET-BroadcastEventWindow", StringComparison.Ordinal) ? ".NET-BroadcastEventWindow" : c;
        var t = Win.Title(h);
        return t.Length > 0 ? $"{c}[{(t.Length > 20 ? t[..20] : t)}]" : c;
    }

    /// <summary>The UI thread answers a sent message (its message loop runs).</summary>
    private static bool WaitPumping(uint tid, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            foreach (var h in ThreadWindows(tid))
            {
                if (Win.SendMessageTimeoutN(h, 0, 0, 0, 2, 5000, out _) != IntPtr.Zero)
                {
                    return true;
                }
            }

            Thread.Sleep(2);
        }

        return false;
    }

    /// <summary>The status window is visible and its thread answers (shown and done with the show).</summary>
    private static bool WaitMainShown(uint tid, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            foreach (var h in ThreadWindows(tid).Where(Win.IsWindowVisible))
            {
                if (Win.Child(h, "Lock &all") is not null && Win.SendMessageTimeoutN(h, 0, 0, 0, 2, 5000, out _) != IntPtr.Zero)
                {
                    return true;
                }
            }

            Thread.Sleep(2);
        }

        return false;
    }

    private static List<IntPtr> ThreadWindows(uint tid)
    {
        var list = new List<IntPtr>();
        Win.EnumDesktopWindows(Win.Desk, (h, _) =>
        {
            if (Win.GetWindowThreadProcessId(h, out uint _) == tid)
            {
                list.Add(h);
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }
}
