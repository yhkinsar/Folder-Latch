// FolderLatch bench harness: idle, soak and start-up measurements of a TEST COPY of FolderLatch.exe.
//
// Purpose
//   Starts the test copy on a separate, invisible desktop ("FLTestDesk"), so it never takes focus or shows windows on
//   the user's screen. Drives the UI with window messages and samples the process: GDI and USER objects
//   (GetGuiResources), handles, private bytes, working set, threads and total CPU time, into a CSV file.
//
// Usage
//   Harness idle    <exe> <minutes> <csv>          --tray, no interaction, one sample every 30 s
//   Harness soak    <exe> <minutes> <csv> <code>   UI cycles (see Soak below), one sample per cycle
//   Harness startup <exe> <csv>                    time from launch to the status window, then one sample
//   Harness probe   <exe> <code>                   one cycle step by step, printing whether the UI thread answers
//
// Example
//   dotnet run --project tools/bench/Harness -c Release -- soak D:\bench\copy\FolderLatch.exe 45 D:\bench\soak.csv test1234
//   (Create the test copy first with tools/bench/New-BenchCopy.ps1.)
//
// Safety rules
//   - Test copies only: the exe's folder must hold a folderlatch.settings.json whose every folder contains the marker
//     file ".folderlatch-bench" (written by New-BenchCopy.ps1 into throw-away folders). Anything else is refused, so
//     the owner's real folders can never be locked or unlocked by a test.
//   - One FolderLatch per Windows session (single-instance mutex): the harness refuses to start while any
//     FolderLatch.exe runs, because the test copy would only signal the owner's copy and exit.
//     Ask the owner to exit theirs; never kill it.
//   - The harness ends only the process it started itself (by process id), never any other FolderLatch.
//   - Afterwards run Remove-BenchCopy.ps1 to unlock the throw-away folders.
//
// Notes
//   - The tray (Shell_NotifyIcon) doesn't exist on the hidden desktop, so tray icon, balloons and menu are not covered.
//   - Close the status window with WM_SYSCOMMAND SC_CLOSE (the X button). A plain WM_CLOSE has the close reason
//     TaskManagerClosing; in v1.0.0 that disposed the window for good (fixed on claude/full-review).
//   - Set BENCH_VISIBLE=1 to run on the normal desktop instead (windows appear and take focus).
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

internal static class Program
{
    private const string DesktopName = "FLTestDesk";
    private const string MarkerFile = ".folderlatch-bench";

    private static bool _visible;
    private static IntPtr _desk;
    private static Process? _proc;
    private static string _exe = "";
    private static StreamWriter? _csv;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("Usage: Harness idle|soak|startup|probe <exe> ... (see the header of Program.cs)");
            return 64;
        }

        var mode = args[0];
        _exe = Path.GetFullPath(args[1]);
        CheckTestCopy(_exe);

        Func<int> run;
        switch (mode)
        {
            case "idle":
                OpenCsv(args[3]);
                run = () => Idle(Minutes(args[2]));
                break;
            case "soak":
                OpenCsv(args[3]);
                run = () => Soak(Minutes(args[2]), args[4]);
                break;
            case "startup":
                OpenCsv(args[2]);
                run = Startup;
                break;
            case "probe":
                run = () => Probe(args[2]);
                break;
            default:
                Console.WriteLine("Unknown mode " + mode);
                return 64;
        }

        _visible = Environment.GetEnvironmentVariable("BENCH_VISIBLE") == "1";
        _desk = _visible
            ? GetThreadDesktop(GetCurrentThreadId())
            : CreateDesktop(DesktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000 /*GENERIC_ALL*/, IntPtr.Zero);
        if (_desk == IntPtr.Zero)
        {
            throw new Win32Exception();
        }

        var rc = 0;
        var worker = new Thread(() =>
        {
            try
            {
                // A thread without windows may switch desktops; window lookups then see the test desktop.
                if (!_visible && !SetThreadDesktop(_desk))
                {
                    throw new Win32Exception();
                }

                rc = run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex);
                rc = 1;
            }
        });
        worker.Start();
        worker.Join();

        EndTestCopy();
        if (!_visible)
        {
            CloseDesktop(_desk);
        }

        return rc;
    }

    // ---------------------------------------------------------------- safety

    private static void CheckTestCopy(string exe)
    {
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("Test exe not found", exe);
        }

        if (Process.GetProcessesByName("FolderLatch").Length > 0)
        {
            throw new InvalidOperationException(
                "A FolderLatch is already running in this session. Ask the owner to exit it (never kill it), then retry.");
        }

        // Lock v2 (folderlatch2.settings.json) hides a locked folder completely: then its parent must carry the
        // ".folderlatch-bench-parent" marker instead (create it by hand in the bench copy's folders directory).
        var dir = Path.GetDirectoryName(exe)!;
        var settings = Path.Combine(dir, "folderlatch2.settings.json");
        if (!File.Exists(settings))
        {
            settings = Path.Combine(dir, "folderlatch.settings.json");
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(settings));
        var folders = doc.RootElement.GetProperty("Folders").EnumerateArray()
            .Select(f => f.GetProperty("Path").GetString() ?? "").ToList();
        static bool IsBenchFolder(string f) =>
            File.Exists(Path.Combine(f, MarkerFile))
            || (!Path.Exists(f) && Path.GetDirectoryName(f) is { } parent && File.Exists(Path.Combine(parent, ".folderlatch-bench-parent")));
        if (folders.Count == 0 || folders.Any(f => !IsBenchFolder(f)))
        {
            throw new InvalidOperationException(
                $"Refused: every folder in {settings} must be a throw-away folder with a {MarkerFile} marker " +
                "(create the test copy with New-BenchCopy.ps1).");
        }
    }

    private static void EndTestCopy()
    {
        try
        {
            if (_proc is { HasExited: false })
            {
                _proc.Kill(); // only the process this harness started
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    // ---------------------------------------------------------------- modes

    private static int Idle(double minutes)
    {
        Launch("--tray");
        Sample(0, "start");
        while (Clock.Elapsed < TimeSpan.FromMinutes(minutes))
        {
            Thread.Sleep(30_000);
            Sample(0, "");
        }

        return 0;
    }

    private static int Startup()
    {
        var sw = Stopwatch.StartNew();
        Launch("");
        while (MainWindow() is null && sw.ElapsedMilliseconds < 30_000)
        {
            Thread.Sleep(10);
        }

        Console.WriteLine($"window after {sw.ElapsedMilliseconds} ms");
        Thread.Sleep(2000);
        Sample(0, $"window after {sw.ElapsedMilliseconds} ms; sampled 2 s later");
        return 0;
    }

    /// <summary>
    /// One cycle: show window → Unlock… + code → Unlock every locked row → (every 3rd) Settings + code + Remove one
    /// folder + Yes + Cancel → (every 2nd) Lock all → close (SC_CLOSE) → wait 0.6 s, 7 s every 5th cycle (trim runs),
    /// or 70 s every 10th cycle with folders unlocked (auto-lock at 1 min fires).
    /// </summary>
    private static int Soak(double minutes, string code)
    {
        Launch("");
        Thread.Sleep(3000);
        Sample(0, "start");
        var cycle = 0;
        var failures = 0;
        while (Clock.Elapsed < TimeSpan.FromMinutes(minutes))
        {
            cycle++;
            var note = "";
            try
            {
                ShowMain();
                var main = MainWindow() ?? throw new Exception("no main window");

                Click(FindChild(main, "&Unlock…"));
                var prompt = WaitTop(h => h != main && Title(h) == "Unlock FolderLatch") ?? throw new Exception("no prompt");
                EnterCode(prompt, code, "Unlock");
                WaitGone(prompt);
                Thread.Sleep(150);

                foreach (var b in FindChildren(main, "Unlock"))
                {
                    Click(b);
                    Thread.Sleep(120);
                }

                if (cycle % 3 == 0)
                {
                    note += "settings ";
                    Click(FindChild(main, "&Settings"));
                    var sp = WaitTop(h => h != main && FindChild(h, "Continue") is not null) ?? throw new Exception("no settings prompt");
                    EnterCode(sp, code, "Continue");
                    WaitGone(sp);
                    var sf = WaitTop(h => h != main && FindChild(h, "Save") is not null) ?? throw new Exception("no settings form");
                    Thread.Sleep(300);

                    // The only BUTTON-class children without text in Settings are the folder rows' Remove buttons.
                    var remove = FindChildren(sf, "").FirstOrDefault(h => ClassOf(h).Contains("BUTTON", StringComparison.OrdinalIgnoreCase));
                    if (remove != IntPtr.Zero)
                    {
                        Click(remove);
                        if (WaitTop(h => ClassOf(h) == "#32770") is { } box)
                        {
                            PostMessage(GetDlgItem(box, 6 /*IDYES*/), 0x00F5 /*BM_CLICK*/, 0, 0);
                            WaitGone(box);
                            note += "removed ";
                        }
                    }

                    Thread.Sleep(200);
                    Click(FindChild(sf, "Cancel")); // nothing is saved
                    WaitGone(sf);
                }

                if (cycle % 2 == 0)
                {
                    Click(FindChild(main, "Lock &all"));
                    note += "lockall ";
                }

                Thread.Sleep(150);
                CloseLikeXButton(main);
                if (cycle % 10 == 5)
                {
                    note += "autolock-wait ";
                    Thread.Sleep(70_000);
                }
                else
                {
                    Thread.Sleep(cycle % 5 == 0 ? 7000 : 600);
                }

                failures = 0;
            }
            catch (Exception ex)
            {
                failures++;
                note += "FAIL " + ex.Message.Replace(',', ';');
                Console.WriteLine($"cycle {cycle}: {ex.Message}");
                CloseStrays();
                Thread.Sleep(1000);
                if (failures > 10)
                {
                    Sample(cycle, note);
                    return 2;
                }
            }

            Sample(cycle, note.Trim());
        }

        return 0;
    }

    /// <summary>One cycle step by step; prints after each step whether the UI thread still answers (diagnostics).</summary>
    private static int Probe(string code)
    {
        Launch("");
        Thread.Sleep(3000);
        var main = MainWindow() ?? throw new Exception("no main window");
        Console.WriteLine("start: responds " + Responds(main));
        Click(FindChild(main, "&Unlock…"));
        var prompt = WaitTop(h => h != main && Title(h) == "Unlock FolderLatch") ?? throw new Exception("no prompt");
        EnterCode(prompt, code, "Unlock");
        WaitGone(prompt);
        Thread.Sleep(500);
        Console.WriteLine("after code: responds " + Responds(main));
        foreach (var b in FindChildren(main, "Unlock"))
        {
            Click(b);
            Thread.Sleep(300);
            Console.WriteLine("after row unlock: responds " + Responds(main));
        }

        CloseLikeXButton(main);
        Thread.Sleep(500);
        Console.WriteLine($"after close: window exists {IsWindow(main)}, visible {IsWindowVisible(main)}");
        Thread.Sleep(7000);
        Console.WriteLine("after trim: responds " + Responds(main));
        return 0;
    }

    // ---------------------------------------------------------------- UI helpers

    private static void EnterCode(IntPtr dialog, string code, string accept)
    {
        var edit = FindChildren(dialog, null).FirstOrDefault(h => ClassOf(h).Contains("EDIT", StringComparison.OrdinalIgnoreCase));
        if (edit == IntPtr.Zero)
        {
            throw new Exception("no code box");
        }

        SendMessage(edit, 0x000C /*WM_SETTEXT*/, IntPtr.Zero, code);
        Click(FindChild(dialog, accept));
    }

    /// <summary>Shows the status window the way a user does: starting FolderLatch again signals the running copy.</summary>
    private static void ShowMain()
    {
        if (MainWindow() is not null)
        {
            return;
        }

        using var p = Process.Start(new ProcessStartInfo(_exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(_exe)! });
        p!.WaitForExit(10_000);
        if (WaitTop(h => h == (MainWindow() ?? IntPtr.Zero)) is null)
        {
            throw new Exception("window did not show");
        }
    }

    /// <summary>The status window: the visible top-level window that has a "Lock &amp;all" button.</summary>
    private static IntPtr? MainWindow()
    {
        var h = TopWindows().FirstOrDefault(x => IsWindowVisible(x) && FindChild(x, "Lock &all") is not null);
        return h == IntPtr.Zero ? null : h;
    }

    private static void CloseLikeXButton(IntPtr window) =>
        PostMessage(window, 0x0112 /*WM_SYSCOMMAND*/, 0xF060 /*SC_CLOSE*/, 0);

    private static void CloseStrays()
    {
        foreach (var h in TopWindows().Where(IsWindowVisible))
        {
            if (ClassOf(h) == "#32770")
            {
                PostMessage(GetDlgItem(h, 7 /*IDNO*/), 0x00F5, 0, 0);
            }

            CloseLikeXButton(h);
        }
    }

    private static bool Responds(IntPtr h) =>
        SendMessageTimeout(h, 0 /*WM_NULL*/, IntPtr.Zero, new StringBuilder(1), 2 /*SMTO_ABORTIFHUNG*/, 3000, out _) != IntPtr.Zero;

    // ---------------------------------------------------------------- process and metrics

    private static void Launch(string args)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = _visible ? null : DesktopName };
        var cmd = new StringBuilder($"\"{_exe}\" {args}");
        if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, Path.GetDirectoryName(_exe), ref si, out var pi))
        {
            throw new Win32Exception();
        }

        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        _proc = Process.GetProcessById(pi.dwProcessId);
        Console.WriteLine($"launched test copy, pid {pi.dwProcessId}");
    }

    private static void OpenCsv(string path)
    {
        _csv = new StreamWriter(path, append: false) { AutoFlush = true };
        _csv.WriteLine("seconds,cycle,gdi,user,handles,privateMB,wsMB,threads,cpuMs,note");
    }

    private static double Minutes(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    private static void Sample(int cycle, string note)
    {
        var p = _proc!;
        p.Refresh();
        if (p.HasExited)
        {
            _csv?.WriteLine($"{Clock.Elapsed.TotalSeconds:F0},{cycle},,,,,,,,exited");
            throw new Exception("test copy exited");
        }

        var inv = CultureInfo.InvariantCulture;
        _csv?.WriteLine(string.Join(",",
            Clock.Elapsed.TotalSeconds.ToString("F0", inv), cycle,
            GetGuiResources(p.Handle, 0 /*GR_GDIOBJECTS*/), GetGuiResources(p.Handle, 1 /*GR_USEROBJECTS*/), p.HandleCount,
            (p.PrivateMemorySize64 / 1048576.0).ToString("F1", inv), (p.WorkingSet64 / 1048576.0).ToString("F1", inv),
            p.Threads.Count, (long)p.TotalProcessorTime.TotalMilliseconds, note));
    }

    // ---------------------------------------------------------------- window lookup

    private static List<IntPtr> TopWindows()
    {
        var list = new List<IntPtr>();
        var pid = (uint)_proc!.Id;
        EnumDesktopWindows(_desk, (h, _) =>
        {
            GetWindowThreadProcessId(h, out var wp);
            if (wp == pid)
            {
                list.Add(h);
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static IntPtr? WaitTop(Func<IntPtr, bool> match, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var h = TopWindows().FirstOrDefault(x => IsWindowVisible(x) && match(x));
            if (h != IntPtr.Zero)
            {
                return h;
            }

            Thread.Sleep(50);
        }

        return null;
    }

    private static void WaitGone(IntPtr h, int timeoutMs = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (IsWindow(h) && IsWindowVisible(h))
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                throw new Exception("window did not close: " + Title(h));
            }

            Thread.Sleep(50);
        }
    }

    /// <summary>Visible child windows; with <paramref name="text"/> only those with exactly that window text.</summary>
    private static List<IntPtr> FindChildren(IntPtr parent, string? text)
    {
        var list = new List<IntPtr>();
        EnumChildWindows(parent, (h, _) =>
        {
            if (IsWindowVisible(h) && (text is null || Title(h) == text))
            {
                list.Add(h);
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static IntPtr? FindChild(IntPtr parent, string text)
    {
        var h = FindChildren(parent, text).FirstOrDefault();
        return h == IntPtr.Zero ? null : h;
    }

    /// <summary>Posts a left click at (5,5): WinForms buttons raise Click on the button-up.</summary>
    private static void Click(IntPtr? hwnd)
    {
        var h = hwnd ?? throw new Exception("button not found");
        var lp = (IntPtr)((5 << 16) | 5);
        PostMessage(h, 0x0201 /*WM_LBUTTONDOWN*/, 1, lp);
        PostMessage(h, 0x0202 /*WM_LBUTTONUP*/, 0, lp);
        Thread.Sleep(80);
    }

    private static string Title(IntPtr h)
    {
        var sb = new StringBuilder(256);
        SendMessageTimeout(h, 0x000D /*WM_GETTEXT*/, sb.Capacity, sb, 2, 2000, out _);
        return sb.ToString();
    }

    private static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }

    // ---------------------------------------------------------------- P/Invoke

    private delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr mode, int flags, uint access, IntPtr sa);

    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr h);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desk, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr h, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr h, int id);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr h, int msg, nint w, StringBuilder l, int flags, int timeout, out IntPtr result);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr proc, uint flags);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcess(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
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
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }
}
