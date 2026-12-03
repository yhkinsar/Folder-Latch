using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FuncTest;

/// <summary>
/// A hidden top-level window on the test desktop that records the broadcast messages every top-level window gets
/// (settings, time, display, device, power, theme, session): used by s10 to explain idle wake-ups of the app, which
/// gets the same broadcasts on its SystemEvents and parking windows.
/// </summary>
internal sealed class Sniffer : IDisposable
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x0015] = "WM_SYSCOLORCHANGE", [0x001A] = "WM_SETTINGCHANGE", [0x001D] = "WM_FONTCHANGE", [0x001E] = "WM_TIMECHANGE",
        [0x007E] = "WM_DISPLAYCHANGE", [0x0218] = "WM_POWERBROADCAST", [0x0219] = "WM_DEVICECHANGE", [0x02B1] = "WM_WTSSESSION_CHANGE",
        [0x031A] = "WM_THEMECHANGED", [0x0320] = "WM_DWMCOLORIZATIONCOLORCHANGED", [0x031E] = "WM_DWMCOMPOSITIONCHANGED",
        [0x0011] = "WM_QUERYENDSESSION", [0x0016] = "WM_ENDSESSION", [0x0044] = "WM_COMPACTING", [0x02E0] = "WM_DPICHANGED",
        [0x0047] = "WM_WINDOWPOSCHANGED", [0x001C] = "WM_ACTIVATEAPP",
    };

    private readonly Stopwatch _clock;
    private readonly Thread _thread;
    private readonly List<string> _events = [];
    private WndProc? _proc;
    private IntPtr _hwnd;
    private uint _tid;

    public Sniffer(Stopwatch clock)
    {
        _clock = clock;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "sniffer" };
        _thread.Start();
        ready.Wait(5000);
    }

    /// <summary>"seconds,message,wParam,lParam text" lines so far.</summary>
    public List<string> Events
    {
        get
        {
            lock (_events)
            {
                return [.. _events];
            }
        }
    }

    private void Run(ManualResetEventSlim ready)
    {
        _tid = Win.GetCurrentThreadId();
        if (!App.Visible)
        {
            Win.SetThreadDesktop(Win.Desk);
        }

        _proc = Proc;
        var wc = new WNDCLASS { lpfnWndProc = _proc, lpszClassName = "FuncTestSniffer", hInstance = GetModuleHandle(null) };
        RegisterClass(ref wc);
        _hwnd = CreateWindowEx(0, "FuncTestSniffer", "sniffer", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
        ready.Set();
        while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref m);
            DispatchMessage(ref m);
        }
    }

    private IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l)
    {
        if (Names.TryGetValue(msg, out var name))
        {
            var text = msg == 0x001A && l != IntPtr.Zero ? Marshal.PtrToStringUni(l) ?? "" : "";
            lock (_events)
            {
                _events.Add($"{_clock.Elapsed.TotalSeconds:F1},{name},0x{w:X},{text.Replace(',', ';')}");
            }
        }

        return DefWindowProc(h, msg, w, l);
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            PostThreadMessage(_tid, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(3000);
        }
    }

    private delegate IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public int message;
        public IntPtr wParam, lParam;
        public uint time;
        public int x, y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClass(ref WNDCLASS wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint tid, int msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
