using System.Diagnostics;
using System.Text;

namespace FuncTest;

/// <summary>
/// The test copy of FolderLatch (E:\FolderLatch-Test\app-v2\FolderLatch.exe, a DEBUG build): launch, find its windows,
/// end it. Safety: every launch sets the Debug-only scanner override to test folders only and the Debug-only settings
/// folder to app-v2; a FolderLatch this tool did not
/// start makes it stop; it only ever kills processes it started.
/// </summary>
internal static class App
{
    public const string ERoot = @"E:\FolderLatch-Test";
    public const string HRoot = @"H:\FolderLatch-Test";
    public static readonly string Exe = Path.Combine(ERoot, "app-v2", "FolderLatch.exe");
    public static readonly string ExeDir = Path.Combine(ERoot, "app-v2");
    public static readonly string Settings = Path.Combine(ExeDir, "folderlatch2.settings.json");
    public static readonly string RecentTest = Path.Combine(ERoot, "Recent-Test");
    public static readonly string UiLog = Path.Combine(ERoot, "functest-ui.log");
    public const string Code = "test1234";

    public static readonly string Big = Path.Combine(ERoot, "Private-Big");
    public static readonly string Photos = Path.Combine(ERoot, "Private-Photos");
    public static readonly string Docs = Path.Combine(HRoot, "Private-Docs");
    public static readonly string Control = Path.Combine(ERoot, "Not-Latched");
    public static readonly string[] Folders = [Big, Photos, Docs];

    /// <summary>Japanese-named test folder (scenario s13 only; not in <see cref="Folders"/>). Name: "プライベート 写真".</summary>
    public static readonly string JpName = "プライベート 写真";
    public static readonly string Jp = Path.Combine(ERoot, JpName);

    public static string ScanSources => string.Join(";", Path.Combine(ERoot, "Shortcuts"), Path.Combine(HRoot, "Shortcuts"), RecentTest);

    private static readonly HashSet<int> Mine = [];
    public static Process? Proc;

    public static bool Visible;

    /// <summary>Stops the run if a FolderLatch is running that this tool did not start.</summary>
    public static void AssertNoForeign()
    {
        foreach (var p in Process.GetProcessesByName("FolderLatch"))
        {
            if (!Mine.Contains(p.Id))
            {
                throw new FatalException($"A FolderLatch this test did not start is running (PID {p.Id}). Stopping; never killing it.");
            }
        }
    }

    public static bool Running => Proc is { HasExited: false };

    /// <summary>Starts the test copy (tray app) on the test desktop. The environment always carries the test seams.</summary>
    public static Process Launch(string args = "")
    {
        AssertNoForeign();
        if (Running)
        {
            throw new Exception("test copy already running");
        }

        Proc = Start(args);
        MainThreadId = LastThreadId;
        Win.Pid = (uint)Proc.Id;
        return Proc;
    }

    /// <summary>Starts the exe (also a second instance or --lock) with the test seams; returns the process.</summary>
    public static Process Start(string args)
    {
        if (!File.Exists(Exe))
        {
            throw new FatalException("test exe missing: " + Exe);
        }

        Environment.SetEnvironmentVariable("FOLDERLATCH_TEST_SCAN_SOURCES", ScanSources);
        Environment.SetEnvironmentVariable("FOLDERLATCH_TEST_UI_LOG", UiLog);
        // Settings only in app-v2: since 2.0.2 a copy in a writable folder without settings would otherwise use an existing
        // %LOCALAPPDATA%\FolderLatch file (the owner's real settings, if one ever exists there).
        Environment.SetEnvironmentVariable("FOLDERLATCH_TEST_SETTINGS_DIR", ExeDir);
        var p = StartOnDesk(Exe, args, ExeDir, out var tid);
        LastThreadId = tid;
        Mine.Add(p.Id);
        Log.Info($"started FolderLatch {args} pid {p.Id}");
        return p;
    }

    /// <summary>Primary (UI) thread of the test copy <see cref="Launch"/> started.</summary>
    public static uint MainThreadId;

    /// <summary>Primary (UI) thread of the process <see cref="Start"/> started last.</summary>
    public static uint LastThreadId;

    /// <summary>Starts any program on the test desktop (e.g. taskkill, so it sees the app's windows there).</summary>
    public static Process StartOnDesk(string exe, string args, string? dir, out uint threadId)
    {
        var si = new Win.STARTUPINFO { cb = System.Runtime.InteropServices.Marshal.SizeOf<Win.STARTUPINFO>(), lpDesktop = Visible ? null : Program.DesktopName };
        var cmd = new StringBuilder($"\"{exe}\" {args}");
        if (!Win.CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000000 /*CREATE_NO_WINDOW*/, IntPtr.Zero, dir, ref si, out var pi))
        {
            Win.ThrowLast();
        }

        Win.CloseHandle(pi.hThread);
        var p = Process.GetProcessById(pi.dwProcessId);
        _ = p.Handle; // keep a handle so exit code and times stay readable
        Win.CloseHandle(pi.hProcess);
        threadId = (uint)pi.dwThreadId;
        return p;
    }

    /// <summary>Runs a program on the test desktop and waits for it; returns its exit code (-1 on timeout).</summary>
    public static int RunOnDesk(string exe, string args, int timeoutMs = 30_000)
    {
        var si = new Win.STARTUPINFO { cb = System.Runtime.InteropServices.Marshal.SizeOf<Win.STARTUPINFO>(), lpDesktop = Visible ? null : Program.DesktopName };
        var cmd = new StringBuilder($"\"{exe}\" {args}");
        if (!Win.CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0x08000000 /*CREATE_NO_WINDOW*/, IntPtr.Zero, null, ref si, out var pi))
        {
            Win.ThrowLast();
        }

        try
        {
            if (Win.WaitForSingleObject(pi.hProcess, (uint)timeoutMs) != 0)
            {
                return -1;
            }

            Win.GetExitCodeProcess(pi.hProcess, out var code);
            return (int)code;
        }
        finally
        {
            Win.CloseHandle(pi.hThread);
            Win.CloseHandle(pi.hProcess);
        }
    }

    /// <summary>Ends the test copy (only the process this tool started).</summary>
    public static void Kill()
    {
        if (Proc is { HasExited: false } p && Mine.Contains(p.Id))
        {
            p.Kill();
            p.WaitForExit(10_000);
            Log.Info($"killed own FolderLatch pid {p.Id}");
        }
    }

    public static bool WaitExit(int ms) => Proc is null || Proc.WaitForExit(ms);

    /// <summary>The status window: visible, has a "Lock &amp;all" button.</summary>
    public static IntPtr? Main()
    {
        var h = Win.TopWindows().FirstOrDefault(x => Win.Child(x, "Lock &all") is not null);
        return h == IntPtr.Zero ? null : h;
    }

    public static IntPtr WaitMain(int ms = 10_000) => Win.WaitTop(h => Win.Child(h, "Lock &all") is not null, ms) ?? throw new Exception("status window did not show");

    /// <summary>Shows the status window like a user does (a second start signals the running copy).</summary>
    public static IntPtr ShowMain()
    {
        if (Main() is { } m)
        {
            return m;
        }

        using var p = Start("");
        p.WaitForExit(10_000);
        return WaitMain();
    }

    /// <summary>StatusHeader text ("Locked. Enter your code ...") — MSAA name of the header control.</summary>
    public static string Header(IntPtr main)
    {
        foreach (var c in Win.Children(main))
        {
            var n = Win.AccName(c);
            if (n.StartsWith("Locked.", StringComparison.Ordinal) || n.StartsWith("Unlocked.", StringComparison.Ordinal)
                || n.StartsWith("Needs attention.", StringComparison.Ordinal) || n.StartsWith("Folders not found.", StringComparison.Ordinal))
            {
                return n;
            }
        }

        return "";
    }

    /// <summary>Row texts after the code: MSAA names "name, status" of the folder rows.</summary>
    public static List<string> Rows(IntPtr main) =>
        Win.Children(main).Select(Win.AccName).Where(n => n.StartsWith("Private-", StringComparison.Ordinal) && n.Contains(", ")).ToList();

    public static string? Row(IntPtr main, string folderName) =>
        Rows(main).FirstOrDefault(r => r.StartsWith(folderName + ",", StringComparison.Ordinal));

    /// <summary>The row panel (FolderRowView) of a folder, by its MSAA name.</summary>
    public static IntPtr RowHwnd(IntPtr main, string folderName) =>
        Win.Children(main).FirstOrDefault(c => Win.AccName(c).StartsWith(folderName + ",", StringComparison.Ordinal));

    public static IntPtr? RowButton(IntPtr main, string folderName, string accName)
    {
        var row = RowHwnd(main, folderName);
        if (row == IntPtr.Zero)
        {
            return null;
        }

        var b = Win.Children(row).FirstOrDefault(c => Win.AccName(c) == accName);
        return b == IntPtr.Zero ? null : b;
    }

    /// <summary>Clicks Unlock… and enters the code.</summary>
    public static void EnterCodeFromMain(IntPtr main, string code = Code)
    {
        Win.Click(Win.Child(main, "&Unlock…"));
        var prompt = Win.WaitTop(h => h != main && Win.Title(h).StartsWith("Unlock ", StringComparison.Ordinal)) ?? throw new Exception("no code prompt");
        EnterCode(prompt, code, "Unlock");
        if (!Win.WaitGone(prompt))
        {
            throw new Exception("code prompt did not close: " + string.Join(" / ", Win.AllTexts(prompt)));
        }

        Thread.Sleep(300);
    }

    public static void EnterCode(IntPtr dialog, string code, string accept)
    {
        var edit = Win.Children(dialog).FirstOrDefault(h => Win.ClassOf(h).Contains("EDIT", StringComparison.OrdinalIgnoreCase));
        if (edit == IntPtr.Zero)
        {
            throw new Exception("no code box");
        }

        Win.SetText(edit, code);
        Win.Click(Win.Child(dialog, accept));
    }

    /// <summary>Settings: click Settings, enter the code, return the Settings window.</summary>
    public static IntPtr OpenSettings(IntPtr main, string code = Code)
    {
        Win.Click(Win.Child(main, "&Settings"));
        var sp = Win.WaitTop(h => h != main && Win.Child(h, "Continue") is not null) ?? throw new Exception("no settings code prompt");
        EnterCode(sp, code, "Continue");
        Win.WaitGone(sp);
        var sf = Win.WaitTop(h => h != main && Win.Child(h, "Save") is not null) ?? throw new Exception("no settings window");
        Thread.Sleep(400);
        return sf;
    }

    /// <summary>Waits for a message box and returns (handle, text).</summary>
    public static (IntPtr Box, string Text)? WaitBox(int ms = 8000)
    {
        var b = Win.WaitTop(h => Win.ClassOf(h) == "#32770" && Win.BoxText(h).Length > 0, ms);
        return b is { } h ? (h, Win.BoxText(h)) : null;
    }

    /// <summary>Closes every message box (OK / No), returns their texts.</summary>
    public static List<string> DismissBoxes(int waitMs = 0)
    {
        var texts = new List<string>();
        if (waitMs > 0 && WaitBox(waitMs) is null)
        {
            return texts;
        }

        for (var i = 0; i < 10; i++)
        {
            var boxes = Win.Boxes().Where(b => Win.BoxText(b).Length > 0).ToList();
            if (boxes.Count == 0)
            {
                break;
            }

            foreach (var b in boxes)
            {
                texts.Add(Win.BoxText(b));
                var no = Win.GetDlgItem(b, 7);
                Win.ClickDialogButton(b, no != IntPtr.Zero ? 7 : 2);
                Win.WaitGone(b, 3000);
            }
        }

        return texts;
    }

    public static string UiLogText() => File.Exists(UiLog) ? File.ReadAllText(UiLog) : "";
}

internal sealed class FatalException(string message) : Exception(message);
