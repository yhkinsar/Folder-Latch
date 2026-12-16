using System.Diagnostics;

namespace FuncTest;

/// <summary>Scenario dispatcher and shared steps.</summary>
internal static partial class Scenarios
{
    public static void Run(string s)
    {
        switch (s)
        {
            case "s1": S1Setup(); break;
            case "s2": S2LockUnlock(); break;
            case "s3": S3Shortcuts(); break;
            case "s4": S4Outside(); break;
            case "s5": S5Drives(); break;
            case "s6": S6Migration(big: false); break;
            case "s6big": S6Migration(big: true); break;
            case "s7": S7Remove(); break;
            case "s8": S8Privacy(); break;
            case "s9": S9DeleteAttempts(); break;
            case "s10": S10Resources(); break;
            case "s11": S11Kill(); break;
            case "s12": S12PutBack(); break;
            case "s13": S13Japanese(); break;
            case "s14": S14Recover(); break;
            case "s15": S15Review(); break;
            case "tray": TrayVisible(); break;
            default: throw new Exception("unknown scenario " + s);
        }
    }

    private static bool Check(string sc, string step, string expected, bool ok, string actual, string evidence = "") =>
        Results.Add(sc, step, expected, actual, ok, evidence);

    private static bool WaitFor(Func<bool> cond, int ms, int stepMs = 50)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (cond())
            {
                return true;
            }

            Thread.Sleep(stepMs);
        }

        return cond();
    }

    private static long TimeTo(Func<bool> cond, int ms, int stepMs = 20)
    {
        var sw = Stopwatch.StartNew();
        return WaitFor(cond, ms, stepMs) ? sw.ElapsedMilliseconds : -1;
    }

    /// <summary>Folder names / paths / counts that must not appear without the code.</summary>
    public static readonly string[] Secrets =
        ["Private-Big", "Private-Photos", "Private-Docs", "FolderLatch-Test", @"E:\", @"H:\", ".folderlatch-store", "Archive", "Readme-Private"];

    public static List<string> Leaks(IEnumerable<string> texts) =>
        texts.SelectMany(t => Secrets.Where(s => t.Contains(s, StringComparison.OrdinalIgnoreCase)).Select(s => $"'{s}' in '{t}'")).ToList();

    /// <summary>Fresh environment, Setup with the three folders and code test1234, Start with Windows OFF; app left running, window shown.</summary>
    public static IntPtr FreshSetup(int autoLock = 0, bool lockOnStart = false, IEnumerable<string>? folders = null)
    {
        Env.Reset();
        App.Launch();
        var setup = Win.WaitTitle(Flows.SetupTitle, 15_000);
        Thread.Sleep(500);
        foreach (var f in folders ?? App.Folders)
        {
            var r = Flows.AddFolder(setup, f);
            if (r.Length > 0)
            {
                throw new Exception($"adding {f} refused: {r}");
            }
        }

        Flows.SetCodes(setup, App.Code, App.Code);
        Flows.SetToggle(setup, "Start with Windows (in the tray)", false);
        Flows.SetToggle(setup, "Lock all when FolderLatch starts", lockOnStart);
        Flows.SetToggle(setup, "Lock-all shortcut", false); // Ctrl+Alt+L is held by another app on this PC
        Flows.SetAutoLock(setup, autoLock);
        var boxes = Flows.Accept(setup, "Start", 3000);
        if (boxes.Count > 0)
        {
            throw new Exception("setup messages: " + string.Join(" / ", boxes));
        }

        var main = App.WaitMain(30_000);
        WaitFor(() => Disk.AllState("Unlocked"), 10_000);
        return main;
    }

    /// <summary>Restart the test copy (after it was killed or exited) and wait for the window.</summary>
    public static IntPtr Restart(string args = "")
    {
        App.Kill();
        App.Launch(args);
        return args == "--tray" ? IntPtr.Zero : App.WaitMain(20_000);
    }

    /// <summary>
    /// Lock all from the window, wait until every folder is locked on disk. An open folder list stays until the lock has
    /// finished (2.0.3: its rows show "Locking…"), a moment after the disk shows Locked: wait for it to close too.
    /// </summary>
    public static bool LockAllUi(IntPtr main, int ms = 15_000)
    {
        Win.Click(Win.Child(main, "Lock &all"));
        var locked = WaitFor(() => Disk.AllState("Locked"), ms);
        if (locked)
        {
            WaitFor(() => App.Rows(main).Count == 0, 3000);
        }

        return locked;
    }

    public static void Unlock(IntPtr main, string name)
    {
        if (App.Rows(main).Count == 0)
        {
            App.EnterCodeFromMain(main);
        }

        var b = App.RowButton(main, name, "Unlock") ?? throw new Exception("no Unlock button for " + name + "; rows: " + string.Join(" / ", App.Rows(main)));
        Win.Click(b);
    }
}
