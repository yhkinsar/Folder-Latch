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

    /// <summary>8. Privacy without the code in every state: Locked, Unlocked, Needs attention (conflict / repair), Missing, after errors.</summary>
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

        // Needs attention: conflict
        LockAllUi(main);
        Directory.CreateDirectory(App.Docs);
        File.WriteAllText(Path.Combine(App.Docs, "conflict.txt"), "x"); // 2.0.2 (L5): an empty folder is now a repair, not a Conflict
        Thread.Sleep(1500);
        Probe("needs attention (conflict)");
        Directory.Delete(App.Docs, true);
        Thread.Sleep(1000);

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
        Check(sc, "tooltip texts", "only 'FolderLatch (locked|unlocked|not found|needs attention)' (+ ', updating…')",
            tips.All(t => Regex.IsMatch(t, @"^FolderLatch \((locked|unlocked|not found|needs attention)(, updating…)?\)$")), string.Join(" / ", tips));
        App.Kill();
    }
}
