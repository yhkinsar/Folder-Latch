using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>
    /// Visible desktop only (owner away): the REAL tray icon (UI Automation), its tooltip text, the tray menu (names only, no
    /// folders), the real lock shortcut by keyboard input (SendInput), and Exit from the tray menu (locks all, exits).
    /// </summary>
    private static void TrayVisible()
    {
        const string sc = "tray-visible";
        if (!App.Visible)
        {
            throw new Exception("tray scenario needs the visible desktop");
        }

        var main = FreshSetup();
        App.Kill();
        EditSettings(s => { s["HotkeyEnabled"] = true; s["LockHotkey"] = "Ctrl+Alt+Shift+F9"; });
        main = Restart();
        Thread.Sleep(1500);

        var icon = FindTrayIcon();
        Check(sc, "tray icon present with tooltip", "a notification-area button named 'FolderLatch (unlocked)'", icon?.Current.Name == "FolderLatch (unlocked)",
            icon is null ? "not found (taskbar or hidden-icons flyout)" : icon.Current.Name);
        CloseOverflow();

        // Real keyboard shortcut
        Win.CloseLikeX(main);
        Thread.Sleep(500);
        SendChord([0x11, 0x12, 0x10, 0x78]); // Ctrl Alt Shift F9
        var hk = WaitFor(() => Disk.AllState("Locked"), 5000);
        Check(sc, "real keyboard shortcut Ctrl+Alt+Shift+F9 (SendInput) locks all", "all Locked", hk, Disk.States());
        Thread.Sleep(800);
        icon = FindTrayIcon();
        var lockedName = icon?.Current.Name ?? "not found";
        for (var i = 0; i < 3 && LastLine(lockedName) != "FolderLatch (locked)"; i++)
        {
            CloseOverflow();
            Thread.Sleep(1000);
            icon = FindTrayIcon();
            lockedName = icon?.Current.Name ?? "not found";
        }

        var detail = icon is null ? "" : $"class {icon.Current.ClassName}, control {icon.Current.LocalizedControlType}, help '{icon.Current.HelpText}'";
        // The Windows 11 tray's UI Automation name keeps the previous tooltip as a first line ("FolderLatch (unlocked)" +
        // newline + "FolderLatch (locked)"); the current tooltip is the last line. The hover tooltip is checked by hand.
        Check(sc, "tray tooltip after locking (current = last line of the UIA name)", "'FolderLatch (locked)', no names",
            LastLine(lockedName) == "FolderLatch (locked)" && Leaks([lockedName]).Count == 0, lockedName.ReplaceLineEndings(" / "), detail + "; chars between: " + string.Join(" ", lockedName.Where(c => c < 32 || c > 126).Select(c => ((int)c).ToString("X4"))));
        CloseOverflow();

        // Tray menu: right-click the icon, read the items, Exit
        main = App.ShowMain();
        EnsureUnlocked(main, "Private-Docs");
        Win.CloseLikeX(main);
        Thread.Sleep(500);
        icon = FindTrayIcon();
        if (icon is null)
        {
            Check(sc, "tray menu", "items without folder names; Exit locks and exits", false, "tray icon not found");
            return;
        }

        var r = icon.Current.BoundingRectangle;
        RightClick((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
        var menu = Win.WaitTop(h => Win.ClassOf(h).Contains("Window", StringComparison.Ordinal) && Win.Children(h, false).Count == 0 && Win.Title(h) == "", 3000);
        var items = new List<string>();
        Accessibility.IAccessible? acc = menu is { } m ? Win.Acc(m) : null;
        if (acc is not null)
        {
            for (var i = 1; i <= acc.accChildCount; i++)
            {
                try
                {
                    items.Add(acc.get_accName(i) ?? "");
                }
                catch (Exception)
                {
                }
            }
        }

        Check(sc, "tray menu items", "Open FolderLatch, Unlock…, Lock all, Settings…, Exit — no folder names",
            items.Contains("Exit") && items.Contains("Lock all") && Leaks(items).Count == 0, string.Join(" | ", items));
        var exitIndex = items.IndexOf("Exit") + 1;
        if (acc is not null && exitIndex > 0)
        {
            acc.accDoDefaultAction(exitIndex);
        }

        var exited = App.WaitExit(15_000);
        Check(sc, "tray Exit locks all and exits", "all Locked, process exited", exited && Disk.AllState("Locked"), $"exited {exited}; {Disk.States()}");
        App.Kill();
    }

    private static AutomationElement? FindTrayIcon(bool openOverflow = true)
    {
        static AutomationElement? Search(AutomationElement? root)
        {
            if (root is null)
            {
                return null;
            }

            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                if ((e.Current.Name ?? "").StartsWith("FolderLatch (", StringComparison.Ordinal))
                {
                    return e;
                }
            }

            return null;
        }

        try
        {
            var desktop = AutomationElement.RootElement;
            var taskbar = desktop.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));
            if (Search(taskbar) is { } found)
            {
                return found;
            }

            AutomationElement? Overflow() => desktop.FindFirst(TreeScope.Children,
                new PropertyCondition(AutomationElement.ClassNameProperty, "TopLevelWindowForOverflowXamlIsland"));
            if (Search(Overflow()) is { } inOverflow && !inOverflow.Current.BoundingRectangle.IsEmpty && inOverflow.Current.BoundingRectangle.Width > 0)
            {
                return inOverflow;
            }

            if (!openOverflow || taskbar is null)
            {
                return null;
            }

            // Windows 11 puts new icons in the hidden-icons flyout: open it with the chevron (first system-tray button).
            var chevron = taskbar.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "SystemTray.NormalButton"));
            if (chevron?.GetCurrentPattern(InvokePattern.Pattern) is InvokePattern invoke)
            {
                invoke.Invoke();
            }
            else if (chevron?.GetCurrentPattern(TogglePattern.Pattern) is TogglePattern toggle)
            {
                toggle.Toggle();
            }

            for (var i = 0; i < 20; i++)
            {
                Thread.Sleep(150);
                if (Search(Overflow()) is { } e && e.Current.BoundingRectangle.Width > 0)
                {
                    return e;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Info("UIA: " + ex.Message);
        }

        return null;
    }

    /// <summary>The current tooltip: the text from the last "FolderLatch (" on (the shell joins the previous one in front).</summary>
    private static string LastLine(string s) =>
        s.LastIndexOf("FolderLatch (", StringComparison.Ordinal) is var i and >= 0 ? s[i..].Trim() : s.Trim();

    private static void CloseOverflow() => SendChord([0x1B]); // Esc

    private static void SendChord(ushort[] keys)
    {
        var inputs = new List<INPUT>();
        foreach (var k in keys)
        {
            inputs.Add(Key(k, false));
        }

        foreach (var k in keys.Reverse())
        {
            inputs.Add(Key(k, true));
        }

        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(ushort vk, bool up) => new() { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } } };

    private static void RightClick(int x, int y)
    {
        SetCursorPos(x, y);
        Thread.Sleep(100);
        var inputs = new[]
        {
            new INPUT { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = 0x0008 } } },
            new INPUT { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = 0x0010 } } },
        };
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);
}
