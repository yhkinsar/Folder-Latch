using System.Diagnostics;

namespace FuncTest;

/// <summary>The test environment scripts (tools/testenv) and small shell commands. Paths are checked: never G:, only the test roots.</summary>
internal static class Env
{
    public static string DebugExe = Environment.GetEnvironmentVariable("FUNCTEST_V2EXE") ?? "";

    public static void Guard(string path)
    {
        var full = Path.GetFullPath(path);
        if (char.ToUpperInvariant(full[0]) == 'G' || full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new FatalException("forbidden path " + path);
        }

        if (!full.StartsWith(App.ERoot + "\\", StringComparison.OrdinalIgnoreCase)
            && !full.StartsWith(App.HRoot + "\\", StringComparison.OrdinalIgnoreCase)
            && !full.StartsWith("X:\\", StringComparison.OrdinalIgnoreCase))
        {
            throw new FatalException("path outside the test roots: " + path);
        }
    }

    public static (int Code, string Output) Pwsh(string script, string args = "", int timeoutMs = 3_600_000)
    {
        var file = Path.Combine(Program.Repo, "tools", "testenv", script);
        return RunProcess("pwsh", $"-NoProfile -ExecutionPolicy Bypass -File \"{file}\" {args}", timeoutMs);
    }

    public static (int Code, string Output) Cmd(string command, int timeoutMs = 600_000) => RunProcess("cmd.exe", "/d /c " + command, timeoutMs);

    public static (int Code, string Output) RunProcess(string exe, string args, int timeoutMs = 600_000)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Program.Repo,
        };
        using var p = Process.Start(psi)!;
        var so = p.StandardOutput.ReadToEndAsync();
        var se = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            p.Kill(true);
            return (-1, "timeout");
        }

        return (p.ExitCode, (so.Result + se.Result).Trim());
    }

    /// <summary>Reset-TestEnv with the Debug exe; refuses (by the script) while any FolderLatch runs.</summary>
    public static void Reset()
    {
        App.Kill();
        App.AssertNoForeign();
        var args = string.IsNullOrEmpty(DebugExe) ? "" : $"-V2Exe \"{DebugExe}\"";
        var (code, output) = Pwsh("Reset-TestEnv.ps1", args);
        if (code != 0)
        {
            // A copy that has just exited can still hold its exe image for a moment (the exe refresh fails): once more.
            Log.Info("Reset-TestEnv failed, retrying in 3 s: " + Tail(output, 400));
            Thread.Sleep(3000);
            (code, output) = Pwsh("Reset-TestEnv.ps1", args);
        }

        if (code != 0)
        {
            throw new Exception("Reset-TestEnv failed: " + Tail(output));
        }

        Disk.IdFolders.Clear();
        if (File.Exists(App.UiLog))
        {
            File.Delete(App.UiLog);
        }

        foreach (var line in output.Split('\n').Where(l => l.Contains("cut-off junction", StringComparison.Ordinal) || l.Contains("WARNING", StringComparison.Ordinal)))
        {
            Log.Info("Reset-TestEnv: " + line.Trim());
        }

        Log.Info("Reset-TestEnv: " + Tail(output, 300));
    }

    public static string Tail(string s, int n = 800) => s.Length <= n ? s : s[^n..];

    /// <summary>The Run value must be absent (backup says it did not exist). If a run wrote it, restore and report.</summary>
    public static void CheckRunKey(string scenario)
    {
        var v = Disk.RunKey();
        if (v == "(absent)")
        {
            return;
        }

        var (code, output) = Pwsh("Restore-RunKey.ps1");
        var after = Disk.RunKey();
        Results.Add(scenario, "Run key after scenario", "HKCU Run\\FolderLatch absent",
            $"was '{v}'; Restore-RunKey exit {code}; now {after}", false, Tail(output, 300));
    }

    public static void Mklink(string link, string target)
    {
        Guard(link);
        var (c, o) = Cmd($"mklink /J \"{link}\" \"{target}\"");
        if (c != 0)
        {
            throw new Exception("mklink failed: " + o);
        }
    }

    public static void Rmdir(string path)
    {
        Guard(path);
        Cmd($"rmdir \"{path}\"");
    }

    public static string Icacls(string path, string args)
    {
        Guard(path);
        return Cmd($"icacls \"{path}\" {args}").Output;
    }
}
