using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FuncTest;

/// <summary>Window lookup and input by window messages (works on the invisible test desktop), plus MSAA text reading.</summary>
internal static class Win
{
    public const int WM_SETTEXT = 0x000C, WM_GETTEXT = 0x000D, WM_CLOSE = 0x0010, WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016,
        WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102, WM_COMMAND = 0x0111, WM_SYSCOMMAND = 0x0112, WM_LBUTTONDOWN = 0x0201,
        WM_LBUTTONUP = 0x0202, WM_HOTKEY = 0x0312, WM_WTSSESSION_CHANGE = 0x02B1, BM_CLICK = 0x00F5;

    public static uint Pid;
    public static IntPtr Desk;

    /// <summary>Top-level windows of the app process on the test desktop.</summary>
    public static List<IntPtr> TopWindows(bool visibleOnly = true)
    {
        var list = new List<IntPtr>();
        var pid = Pid;
        EnumDesktopWindows(Desk, (h, _) =>
        {
            GetWindowThreadProcessId(h, out var wp);
            if (wp == pid && (!visibleOnly || IsWindowVisible(h)))
            {
                list.Add(h);
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static IntPtr? WaitTop(Func<IntPtr, bool> match, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            foreach (var h in TopWindows())
            {
                try
                {
                    if (match(h))
                    {
                        return h;
                    }
                }
                catch (Exception)
                {
                    // window went away
                }
            }

            Thread.Sleep(50);
        }

        return null;
    }

    public static IntPtr WaitTitle(string title, int timeoutMs = 8000) =>
        WaitTop(h => Title(h) == title, timeoutMs) ?? throw new Exception($"window '{title}' did not appear");

    public static bool WaitGone(IntPtr h, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (IsWindow(h) && IsWindowVisible(h))
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                return false;
            }

            Thread.Sleep(50);
        }

        return true;
    }

    public static List<IntPtr> Children(IntPtr parent, bool visibleOnly = true)
    {
        var list = new List<IntPtr>();
        EnumChildWindows(parent, (h, _) =>
        {
            if (!visibleOnly || IsWindowVisible(h))
            {
                list.Add(h);
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static IntPtr? Child(IntPtr parent, string text)
    {
        var h = Children(parent).FirstOrDefault(c => Title(c) == text);
        return h == IntPtr.Zero ? null : h;
    }

    public static IntPtr? ChildByName(IntPtr parent, string accName, string? classContains = null)
    {
        var h = Children(parent).FirstOrDefault(c => AccName(c) == accName
                                                     && (classContains is null || ClassOf(c).Contains(classContains, StringComparison.OrdinalIgnoreCase)));
        return h == IntPtr.Zero ? null : h;
    }

    /// <summary>A left click at (5,5) by posted messages: WinForms buttons raise Click on the button-up.</summary>
    public static void Click(IntPtr? hwnd, int settleMs = 120)
    {
        var h = hwnd ?? throw new Exception("control not found");
        if (App.Visible && ClassOf(h).Contains("BUTTON", StringComparison.OrdinalIgnoreCase))
        {
            // On the real desktop the real mouse position interferes with posted mouse messages.
            PostMessage(h, BM_CLICK, 0, 0);
            Thread.Sleep(settleMs);
            return;
        }

        var lp = (IntPtr)((5 << 16) | 5);
        PostMessage(h, WM_LBUTTONDOWN, 1, lp);
        PostMessage(h, WM_LBUTTONUP, 0, lp);
        Thread.Sleep(settleMs);
    }

    public static void BmClick(IntPtr h) => PostMessage(h, BM_CLICK, 0, 0);

    public static void SetText(IntPtr h, string text) => SendMessage(h, WM_SETTEXT, IntPtr.Zero, text);

    public static void CloseLikeX(IntPtr h) => PostMessage(h, WM_SYSCOMMAND, 0xF060, 0);

    public static string Title(IntPtr h)
    {
        var sb = new StringBuilder(1024);
        SendMessageTimeout(h, WM_GETTEXT, sb.Capacity, sb, 2, 2000, out _);
        return sb.ToString();
    }

    public static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    public static bool Responds(IntPtr h, int timeoutMs, out long ms)
    {
        var sw = Stopwatch.StartNew();
        var ok = SendMessageTimeout(h, 0, IntPtr.Zero, new StringBuilder(1), 2, timeoutMs, out _) != IntPtr.Zero;
        ms = sw.ElapsedMilliseconds;
        return ok;
    }

    // ---------------------------------------------------------------- MSAA

    private static readonly Guid IidAccessible = new("618736e0-3c3d-11cf-810c-00aa00389b71");

    public static Accessibility.IAccessible? Acc(IntPtr h)
    {
        var iid = IidAccessible;
        return AccessibleObjectFromWindow(h, unchecked((int)0xFFFFFFFC) /*OBJID_CLIENT*/, ref iid, out var o) == 0
            ? o as Accessibility.IAccessible
            : null;
    }

    public static string AccName(IntPtr h)
    {
        try
        {
            return Acc(h)?.get_accName(0) ?? "";
        }
        catch (Exception)
        {
            return "";
        }
    }

    public static int AccState(IntPtr h)
    {
        try
        {
            return Acc(h)?.get_accState(0) is int s ? s : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>Every text a window shows: its title, and for each visible child the window text and the MSAA name.</summary>
    public static List<string> AllTexts(IntPtr top)
    {
        var list = new List<string> { Title(top) };
        foreach (var c in Children(top))
        {
            var t = Title(c);
            var n = AccName(c);
            if (t.Length > 0)
            {
                list.Add(t);
            }

            if (n.Length > 0 && n != t)
            {
                list.Add(n);
            }
        }

        return list;
    }

    /// <summary>Message box (#32770) text: the static control(s).</summary>
    public static string BoxText(IntPtr box) =>
        string.Join(" | ", Children(box).Where(c => ClassOf(c) == "Static").Select(Title).Where(t => t.Length > 0));

    public static List<IntPtr> Boxes() => TopWindows().Where(h => ClassOf(h) == "#32770").ToList();

    /// <summary>Clicks a dialog button by id (IDOK 1, IDCANCEL 2, IDYES 6, IDNO 7), else the first button.</summary>
    public static void ClickDialogButton(IntPtr box, int id)
    {
        var b = GetDlgItem(box, id);
        if (b == IntPtr.Zero)
        {
            b = Children(box).FirstOrDefault(c => ClassOf(c) == "Button");
        }

        if (b == IntPtr.Zero)
        {
            throw new Exception("no button in dialog");
        }

        PostMessage(b, BM_CLICK, 0, 0);
    }

    // ---------------------------------------------------------------- P/Invoke

    public delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr mode, int flags, uint access, IntPtr sa);

    [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetThreadDesktop(IntPtr h);
    [DllImport("user32.dll")] public static extern bool EnumDesktopWindows(IntPtr desk, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr h, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, nint w, nint l);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SendMessageTimeout(IntPtr h, int msg, nint w, StringBuilder l, int flags, int timeout, out IntPtr result);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    public static extern IntPtr SendMessageTimeoutN(IntPtr h, int msg, nint w, nint l, int flags, int timeout, out IntPtr result);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr proc, uint flags);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(IntPtr h, out uint code);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(IntPtr hwnd, int id, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? obj);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool CreateProcess(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [DllImport("kernel32.dll")] public static extern bool GetProcessIoCounters(IntPtr h, out IO_COUNTERS c);

    public static void ThrowLast() => throw new Win32Exception();
}
