// FolderLatch automated functional test: drives the REAL exe (a Debug build with the test seams) on the shared test
// environment (tools/testenv: E:\FolderLatch-Test, H:\FolderLatch-Test). See tools/functest/README.md.
//
// Usage:  FuncTest <run-label> <results.csv> <scenario>[,<scenario>...]     scenarios: s1 .. s15, tray, all
//
// Safety: never touches drive G: or any folder outside the two test roots; the app always runs with
// FOLDERLATCH_TEST_SCAN_SOURCES set to the test roots' Shortcuts folders and E:\FolderLatch-Test\Recent-Test; a
// FolderLatch this tool did not start stops the run; only processes this tool started are ever killed; the HKCU Run
// value is checked after every scenario and restored with tools/testenv/Restore-RunKey.ps1.
using System.Diagnostics;
using System.Text;

namespace FuncTest;

internal static class Program
{
    public const string DesktopName = "FLFuncTestDesk";
    public static string Repo = "";
    public static string RunLabel = "";

    private static int Main(string[] args)
    {
        if (args.Length < 3)
        {
            Console.WriteLine("Usage: FuncTest <run-label> <results.csv> <s1,s2,...|all>");
            return 64;
        }

        RunLabel = args[0];
        Results.Open(Path.GetFullPath(args[1]));
        Repo = FindRepo();
        var wanted = args[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (wanted.Contains("all"))
        {
            wanted = ["s1", "s2", "s3", "s4", "s5", "s8", "s9", "s7", "s12", "s13", "s14", "s15", "s11", "s10", "s6"];
        }

        App.Visible = Environment.GetEnvironmentVariable("BENCH_VISIBLE") == "1" || wanted.Contains("tray");
        Win.Desk = App.Visible
            ? Win.GetThreadDesktop(Win.GetCurrentThreadId())
            : Win.CreateDesktop(DesktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (Win.Desk == IntPtr.Zero)
        {
            Win.ThrowLast();
        }

        var rc = 0;
        var t = new Thread(() =>
        {
            if (!App.Visible && !Win.SetThreadDesktop(Win.Desk))
            {
                Log.Info("SetThreadDesktop failed");
                rc = 1;
                return;
            }

            foreach (var s in wanted)
            {
                try
                {
                    Log.Info($"===== scenario {s} =====");
                    Scenarios.Run(s);
                }
                catch (FatalException ex)
                {
                    Log.Info("FATAL: " + ex.Message);
                    Results.Add(s, "fatal", "run completes", ex.Message, false, "");
                    rc = 2;
                    break;
                }
                catch (Exception ex)
                {
                    Log.Info($"scenario {s} aborted: {ex}");
                    Results.Add(s, "aborted", "scenario completes", ex.GetType().Name + ": " + ex.Message, false, Shorten(ex.StackTrace));
                    rc = 1;
                }
                finally
                {
                    try
                    {
                        App.Kill();
                        Env.CheckRunKey(s);
                    }
                    catch (Exception ex)
                    {
                        Log.Info("cleanup: " + ex.Message);
                    }
                }
            }
        });
        t.SetApartmentState(ApartmentState.MTA); // STA would create a COM window and SetThreadDesktop would fail
        t.Start();
        t.Join();
        App.Kill();
        if (!App.Visible)
        {
            Win.CloseDesktop(Win.Desk);
        }

        Log.Info($"done: {Results.Pass} PASS, {Results.Fail} FAIL");
        return rc;
    }

    private static string Shorten(string? s) => (s ?? "").Split('\n').FirstOrDefault()?.Trim() ?? "";

    private static string FindRepo()
    {
        var d = AppContext.BaseDirectory;
        while (d is not null && !File.Exists(Path.Combine(d, "FolderLatch.slnx")))
        {
            d = Path.GetDirectoryName(d);
        }

        return d ?? throw new FatalException("repo root not found");
    }
}

internal static class Log
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static void Info(string s) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}");

    public static double Seconds => Clock.Elapsed.TotalSeconds;
}

/// <summary>CSV: run, scenario, step, expected, actual, result, evidence, fixed_in.</summary>
internal static class Results
{
    private static string _file = "";
    public static int Pass, Fail;
    public static readonly Dictionary<string, (int Pass, int Fail)> PerScenario = new();

    public static void Open(string file)
    {
        _file = file;
        if (!File.Exists(file))
        {
            File.WriteAllText(file, "run,scenario,step,expected,actual,result,evidence,fixed_in\r\n", new UTF8Encoding(false));
        }
    }

    /// <summary>A step that could not be reached in this run (e.g. a conversion that finished before the step).</summary>
    public static void Skip(string scenario, string step, string expected, string why)
    {
        var line = string.Join(",", new[] { Program.RunLabel, scenario, step, expected, why, "SKIP", "", "" }.Select(Csv));
        File.AppendAllText(_file, line + "\r\n", new UTF8Encoding(false));
        Log.Info($"SKIP {scenario} {step}: {why}");
    }

    public static bool Add(string scenario, string step, string expected, string actual, bool ok, string evidence)
    {
        if (ok)
        {
            Pass++;
        }
        else
        {
            Fail++;
        }

        PerScenario.TryGetValue(scenario, out var c);
        PerScenario[scenario] = ok ? (c.Pass + 1, c.Fail) : (c.Pass, c.Fail + 1);
        var line = string.Join(",", new[] { Program.RunLabel, scenario, step, expected, actual, ok ? "PASS" : "FAIL", evidence, "" }.Select(Csv));
        File.AppendAllText(_file, line + "\r\n", new UTF8Encoding(false));
        Log.Info($"{(ok ? "PASS" : "FAIL")} {scenario} {step}: {actual}");
        return ok;
    }

    private static string Csv(string s)
    {
        s = s.Replace("\r", " ").Replace("\n", " ");
        if (s.Length > 600)
        {
            s = s[..600] + "…";
        }

        return s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
