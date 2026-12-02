namespace FuncTest;

/// <summary>Setup / Settings UI flows.</summary>
internal static class Flows
{
    public const string SetupTitle = "Set up FolderLatch";

    /// <summary>
    /// Add folder → the folder dialog → type <paramref name="path"/> → Select Folder. Returns the FolderLatch message shown
    /// (a refusal), "" when the folder was added, or "dialog: ..." when the folder dialog itself refused the path.
    /// </summary>
    public static string AddFolder(IntPtr form, string path, bool chooseCurrentIfStuck = false)
    {
        WaitFor(() => !Win.TopWindows().Any(h => Win.Title(h) == "Choose a folder to latch"), 5000);
        Win.Click(Win.Child(form, "&Add folder"));
        var dlg = Win.WaitTop(h => Win.Title(h) == "Choose a folder to latch", 10_000) ?? throw new Exception("folder dialog did not open; windows: " + string.Join(" | ", Win.TopWindows().Select(h => Win.ClassOf(h) + ":" + Win.Title(h))) + "; add button " + (Win.Child(form, "&Add folder")?.ToString() ?? "missing"));
        var edit = IntPtr.Zero;
        WaitFor(() => (edit = FolderEdit(dlg)) != IntPtr.Zero, 5000, 100);
        if (edit == IntPtr.Zero)
        {
            throw new Exception("no edit box in folder dialog: " + string.Join(",", Win.Children(dlg, false).Select(c => Win.ClassOf(c) + (Win.IsWindowVisible(c) ? "" : "(h)")).Distinct()) + " title=" + Win.Title(dlg) + " visible=" + Win.IsWindowVisible(dlg) + " tops=" + string.Join(",", Win.TopWindows().Select(Win.Title)));
        }

        Thread.Sleep(300);
        Win.SetText(edit, path);
        Thread.Sleep(150);
        Win.BmClick(Win.GetDlgItem(dlg, 1));

        var retried = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
    again:
        while (sw.ElapsedMilliseconds < 6000)
        {
            Thread.Sleep(150);
            // A FolderLatch refusal (owner = Settings/Setup, title "FolderLatch").
            var box = Win.TopWindows().FirstOrDefault(h => Win.ClassOf(h) == "#32770" && Win.Title(h) == "FolderLatch");
            if (box != IntPtr.Zero)
            {
                var text = Win.BoxText(box);
                Win.ClickDialogButton(box, 2);
                Win.WaitGone(box, 3000);
                return text.Length > 0 ? text : "(empty message)";
            }

            // The folder dialog's own error: any other new window of the process (shell message / task dialog).
            var own = Win.TopWindows().Where(h => h != dlg && h != form && Win.ClassOf(h) == "#32770").ToList();
            if (own.Count > 0)
            {
                var text = string.Join(" | ", own.Select(h => Win.Title(h) + ": " + string.Join(" ", Win.AllTexts(h).Skip(1).Where(t => t.Length > 0).Distinct().Take(6))));
                foreach (var h in own)
                {
                    Win.PostMessage(h, Win.WM_COMMAND, 2, 0);
                    if (!Win.WaitGone(h, 1500))
                    {
                        Win.PostMessage(h, Win.WM_CLOSE, 0, 0);
                        Win.WaitGone(h, 1500);
                    }
                }

                Thread.Sleep(300);
                CancelDialog(dlg);
                return "dialog: " + text;
            }

            if (!Win.IsWindow(dlg) || !Win.IsWindowVisible(dlg))
            {
                // Closed without a FolderLatch message within a short time: added.
                Thread.Sleep(600);
                var late = Win.TopWindows().FirstOrDefault(h => Win.ClassOf(h) == "#32770" && Win.Title(h) == "FolderLatch");
                if (late != IntPtr.Zero)
                {
                    var text = Win.BoxText(late);
                    Win.ClickDialogButton(late, 2);
                    Win.WaitGone(late, 3000);
                    return text;
                }

                return "";
            }
        }

        // Dialog still open: it navigated into the folder (choose the current folder once more) or shows an inline error.
        if (chooseCurrentIfStuck && !retried && Win.IsWindow(dlg) && Win.IsWindowVisible(dlg))
        {
            retried = true;
            Win.SetText(edit, "");
            Thread.Sleep(200);
            Win.BmClick(Win.GetDlgItem(dlg, 1));
            sw.Restart();
            goto again;
        }

        // Still open: cancel.
        var current = string.Join(" | ", Win.AllTexts(dlg).Where(t => t.Length > 0).Distinct().Take(12));
        CancelDialog(dlg);
        return "dialog: still open (" + current + ")";
    }

    private static IntPtr FolderEdit(IntPtr dlg)
    {
        var combo = Win.GetDlgItem(dlg, 0x47C);
        var edit = combo == IntPtr.Zero ? IntPtr.Zero : Win.Children(combo).FirstOrDefault(c => Win.ClassOf(c) == "Edit");
        return edit != IntPtr.Zero ? edit : Win.Children(dlg).FirstOrDefault(c => Win.ClassOf(c) == "Edit");
    }

    private static bool WaitFor(Func<bool> cond, int ms, int step = 50)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (cond())
            {
                return true;
            }

            Thread.Sleep(step);
        }

        return cond();
    }

    private static void CancelDialog(IntPtr dlg)
    {
        Win.PostMessage(dlg, Win.WM_COMMAND, 2, 0);
        if (!Win.WaitGone(dlg, 3000))
        {
            Win.PostMessage(dlg, Win.WM_CLOSE, 0, 0);
            Win.WaitGone(dlg, 3000);
        }

        Thread.Sleep(300);
    }

    /// <summary>Folder rows in Setup/Settings: MSAA names "name, status · location".</summary>
    public static List<string> FolderRows(IntPtr form) =>
        Win.Children(form).Select(Win.AccName).Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, @"^[^,·]+, [^·]+ · ")).Distinct().ToList();

    public static void RemoveRow(IntPtr form, string folderName, bool yes = true)
    {
        var row = Win.Children(form).FirstOrDefault(c => Win.AccName(c).StartsWith(folderName + ",", StringComparison.Ordinal));
        if (row == IntPtr.Zero)
        {
            throw new Exception("row not found: " + folderName);
        }

        var remove = Win.Children(row).FirstOrDefault(c => Win.AccName(c) == "Remove from FolderLatch");
        Win.Click(remove);
        var box = App.WaitBox() ?? throw new Exception("no remove confirmation");
        Win.ClickDialogButton(box.Box, yes ? 6 : 7);
        Win.WaitGone(box.Box, 3000);
        Thread.Sleep(200);
    }

    public static void SetCodes(IntPtr form, string code, string confirm)
    {
        var first = Win.ChildByName(form, "Unlock code", "EDIT") ?? Win.ChildByName(form, "New code", "EDIT") ?? throw new Exception("no code box");
        var second = Win.ChildByName(form, "Confirm code", "EDIT") ?? throw new Exception("no confirm box");
        Win.SetText(first, code);
        Win.SetText(second, confirm);
    }

    public static bool IsChecked(IntPtr toggle) => (Win.AccState(toggle) & 0x10) != 0;

    public static void SetToggle(IntPtr form, string text, bool on)
    {
        var t = Win.Child(form, text) ?? throw new Exception("toggle not found: " + text);
        if (IsChecked(t) != on)
        {
            Win.BmClick(t);
            Thread.Sleep(150);
        }

        if (IsChecked(t) != on)
        {
            throw new Exception($"toggle '{text}' did not change");
        }
    }

    public static void SetAutoLock(IntPtr form, int minutes)
    {
        var updown = Win.Children(form).FirstOrDefault(c => Win.AccName(c) == "Auto-lock minutes" && !Win.ClassOf(c).Contains("STATIC", StringComparison.OrdinalIgnoreCase));
        if (updown == IntPtr.Zero)
        {
            throw new Exception("no auto-lock box");
        }

        var edit = Win.Children(updown).FirstOrDefault(c => Win.ClassOf(c).Contains("EDIT", StringComparison.OrdinalIgnoreCase));
        var target = edit != IntPtr.Zero ? edit : updown;
        Win.SetText(target, minutes.ToString());
    }

    /// <summary>Clicks the primary button (Start / Save) and returns message boxes shown right after (texts).</summary>
    public static List<string> Accept(IntPtr form, string button, int waitBoxMs = 1500)
    {
        Win.Click(Win.Child(form, button) ?? throw new Exception("no button " + button));
        return App.DismissBoxes(waitBoxMs);
    }
}
