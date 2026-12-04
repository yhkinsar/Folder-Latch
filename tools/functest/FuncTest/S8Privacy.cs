using System.Text.RegularExpressions;

namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>Every text shown without the code: window, prompts, tooltip and balloon log. Returns leaks and digit findings.</summary>
    private static (List<string> Leaks, List<string> Digits, string Dump) NoCodeTexts(IntPtr main)
    {
        var texts = Win.TopWindows().SelectMany(Win.AllTexts).Where(t => t.Length > 0).Distinct().ToList();
        var log = App.UiLogText().Split('\n').Select(l => l.Split('\t').Skip(2).FirstOrDefault() ?? "").Where(t => t.Length > 0).ToList();
        var all = texts.Concat(log).ToList();
        // Digits are fine only in the shortcut text and the auto-lock minutes.
        var digits = all.Where(t => Regex.IsMatch(t, @"\d") && !t.Contains("Ctrl+") && !t.Contains(" min.") && !t.Contains("Too many") && !t.Contains("Wrong code")).ToList();
        return (Leaks(all), digits, string.Join(" | ", all));
    }

    /// <summary>8. Privacy without the code in every state: Locked, Unlocked, something (or an empty folder) at a path, Missing, after errors. Before the code only Locked / Unlocked / not found (2.0.2).</summary>
    private static void S8Privacy()
    {
        const string sc = "8-privacy";
        var main = FreshSetup();
        LockAllUi(main);

        void Probe(string state)
        {
            Win.CloseLikeX(main);
            Thread.Sleep(300);
            main = App.ShowMain();
            Thread.Sleep(600);
            var (leaks, digits, dump) = NoCodeTexts(main);
            Check(sc, "no names/paths/counts without the code: " + state, "none", leaks.Count == 0 && digits.Count == 0,
                leaks.Count + digits.Count == 0 ? "none" : string.Join("; ", leaks.Concat(digits.Select(d => "digit: " + d))), Env.Tail(dump, 500));
        }

        Probe("all locked");
        EnsureUnlocked(main, "Private-Docs");
        Win.Click(Win.Child(main, "&Hide list"));
        Probe("one unlocked (list hidden)");

        // Something else at a locked folder's path (Conflict): before the code only Locked shows (2.0.2).
        LockAllUi(main);
        Directory.CreateDirectory(App.Docs);
        File.WriteAllText(Path.Combine(App.Docs, "conflict.txt"), "x");
        Thread.Sleep(1500);
        Probe("conflict (something at the path)");
        PreCodeLocked(sc, main, "conflict (a folder with a file at the path)");
        Directory.Delete(App.Docs, true);
        Thread.Sleep(1000);

        // An EMPTY folder at a locked folder's path: left alone, before the code only Locked shows (2.0.2).
        Directory.CreateDirectory(App.Docs);
        Thread.Sleep(2500); // the watcher event, a silent repair if any, and time for a (wrong) removal
        Probe("conflict (an empty folder at the path)");
        PreCodeLocked(sc, main, "an empty folder at the path");
        Check(sc, "an empty folder at a locked folder's path is left alone", "still there, empty, a real folder",
            Directory.Exists(App.Docs) && !File.GetAttributes(App.Docs).HasFlag(FileAttributes.ReparsePoint) && !Directory.EnumerateFileSystemEntries(App.Docs).Any(),
            Disk.State(App.Docs));
        App.EnterCodeFromMain(main);
        var row = App.Row(main, "Private-Docs") ?? "";
        Check(sc, "after the code the row says what to do", "'An empty folder is now at this path. Delete it…'",
            row.Contains("An empty folder is now at this path. Delete it"), row);
        Win.Click(Win.Child(main, "&Hide list"));
        Directory.Delete(App.Docs);
        WaitFor(() => CleanState(App.Docs) == "Locked", 5000);
        Check(sc, "empty folder deleted by the owner → Locked by itself", "Locked", CleanState(App.Docs) == "Locked", CleanState(App.Docs));
        Thread.Sleep(500);

        // Missing (H root away)
        var away = App.HRoot + ".away";
        Directory.Move(App.HRoot, away);
        try
        {
            Thread.Sleep(1000);
            Probe("one folder missing");
        }
        finally
        {
            Directory.Move(away, App.HRoot);
        }

        // All missing on one drive only is covered; minimized window hides the list
        Thread.Sleep(800);
        main = App.ShowMain();
        App.EnterCodeFromMain(main);
        var rowsBefore = App.Rows(main).Count;
        Win.PostMessage(main, Win.WM_SYSCOMMAND, 0xF020 /*SC_MINIMIZE*/, 0);
        Thread.Sleep(600);
        Win.PostMessage(main, Win.WM_SYSCOMMAND, 0xF120 /*SC_RESTORE*/, 0);
        Thread.Sleep(600);
        Check(sc, "minimizing hides the folder list", "list shown before, hidden after restore", rowsBefore == 3 && App.Rows(main).Count == 0, $"{rowsBefore} → {App.Rows(main).Count}");

        // Code prompt and Settings prompt texts
        Win.Click(Win.Child(main, "&Unlock…"));
        var prompt = Win.WaitTop(h => h != main && Win.Title(h).StartsWith("Unlock "));
        var pt = prompt is { } p ? Win.AllTexts(p) : [];
        Check(sc, "code prompt names nothing", "no leaks", prompt is not null && Leaks(pt).Count == 0, string.Join(" | ", pt.Where(t => t.Length > 0)));
        if (prompt is { } p2)
        {
            Win.Click(Win.Child(p2, "Cancel"));
        }

        // The full tray-text log of this scenario (tooltips, balloons)
        var log = App.UiLogText();
        var logLeaks = Leaks(log.Split('\n'));
        Check(sc, "tray tooltips and balloons name nothing (whole scenario)", "no leaks", logLeaks.Count == 0, logLeaks.Count == 0 ? "none" : string.Join("; ", logLeaks), Env.Tail(log.Replace('\t', ' '), 500));
        var tips = log.Split('\n').Where(l => l.Contains("\ttooltip\t")).Select(l => l.Split('\t')[2].Trim()).Distinct().ToList();
        Check(sc, "tooltip texts", "only 'FolderLatch (locked|unlocked|not found)' (+ ', updating…'), never 'needs attention'",
            tips.All(t => Regex.IsMatch(t, @"^FolderLatch \((locked|unlocked|not found)(, updating…)?\)$")), string.Join(" / ", tips));
        var icons = TrayIcons().Distinct().ToList();
        Check(sc, "tray icon states", "only Locked, Unlocked or Missing (never the attention icon)",
            icons.Count > 0 && icons.All(i => i is "Locked" or "Unlocked" or "Missing"), string.Join(" / ", icons));
        App.Kill();
    }

    /// <summary>Every tray icon state the app logged (Debug seam; the tray can't be read on the test desktop).</summary>
    private static List<string> TrayIcons() =>
        App.UiLogText().Split('\n').Where(l => l.Contains("\ticon\t")).Select(l => l.Split('\t')[2].Trim()).ToList();

    /// <summary>Before the code: window header "Locked.", tray icon Locked, tooltip "(locked)", Lock all greyed out.</summary>
    private static void PreCodeLocked(string sc, IntPtr main, string what)
    {
        var hdr = App.Header(main);
        var icon = TrayIcons().LastOrDefault() ?? "";
        var tip = App.UiLogText().Split('\n').Where(l => l.Contains("\ttooltip\t")).Select(l => l.Split('\t')[2].Trim()).LastOrDefault() ?? "";
        var lockAll = Win.Child(main, "Lock &all") is { } b && Win.IsWindowEnabled(b);
        Check(sc, "before the code it shows Locked: " + what, "header 'Locked. Enter your code…', icon Locked, tooltip '(locked)', Lock all greyed out",
            hdr.StartsWith("Locked.", StringComparison.Ordinal) && icon == "Locked" && tip.EndsWith("(locked)", StringComparison.Ordinal) && !lockAll,
            $"header '{hdr}', icon {icon}, tooltip '{tip}', Lock all enabled {lockAll}");
    }
}
