using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace FuncTest;

internal static partial class Scenarios
{
    private sealed record Sample(double Sec, double CpuMs, Dictionary<long, long> Threads_, double PrivMB, double WsMB, int Handles, int Threads, uint Gdi, uint User, ulong Writes, ulong WriteBytes);

    private static Sample Take(Stopwatch clock)
    {
        var p = App.Proc!;
        p.Refresh();
        Win.GetProcessIoCounters(p.Handle, out var io);
        return new Sample(clock.Elapsed.TotalSeconds, p.TotalProcessorTime.TotalMilliseconds, ThreadSwitches(p.Id), p.PrivateMemorySize64 / 1048576.0,
            p.WorkingSet64 / 1048576.0, p.HandleCount, p.Threads.Count, Win.GetGuiResources(p.Handle, 0), Win.GetGuiResources(p.Handle, 1),
            io.WriteOperationCount, io.WriteTransferCount);
    }

    private static void WriteSamples(string file, IEnumerable<Sample> samples, string note)
    {
        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string> { "# " + note, "seconds,cpuMs,contextSwitches,privateMB,workingSetMB,handles,threads,gdi,user,writeOps,writeBytes" };
        lines.AddRange(samples.Select(s => string.Join(",", s.Sec.ToString("F0", inv), s.CpuMs.ToString("F0", inv), s.Threads_.Values.Sum(), s.PrivMB.ToString("F1", inv),
            s.WsMB.ToString("F1", inv), s.Handles, s.Threads, s.Gdi, s.User, s.Writes, s.WriteBytes)));
        File.WriteAllLines(file, lines);
    }

    /// <summary>Where s10 and s15 write their CSV files: FUNCTEST_OUT_DIR, else docs/benchmarks/2026-12-02.</summary>
    private static string OutDir => Environment.GetEnvironmentVariable("FUNCTEST_OUT_DIR") is { Length: > 0 } d
        ? d
        : Path.Combine(Program.Repo, "docs", "benchmarks", "2026-12-02");

    /// <summary>CPU time (ms) and description of every thread of the process.</summary>
    private static Dictionary<int, (double CpuMs, string Name)> ThreadCpu(Process p)
    {
        var d = new Dictionary<int, (double, string)>();
        p.Refresh();
        foreach (ProcessThread t in p.Threads)
        {
            try
            {
                var name = "";
                var h = OpenThread(0x0800 /*THREAD_QUERY_LIMITED_INFORMATION*/, false, (uint)t.Id);
                if (h != IntPtr.Zero)
                {
                    if (GetThreadDescription(h, out var desc) >= 0 && desc != IntPtr.Zero)
                    {
                        name = Marshal.PtrToStringUni(desc) ?? "";
                        LocalFree(desc);
                    }

                    Win.CloseHandle(h);
                }

                d[t.Id] = (t.TotalProcessorTime.TotalMilliseconds, name);
            }
            catch (Exception)
            {
                // thread ended
            }
        }

        return d;
    }

    [DllImport("kernel32.dll")] private static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern int GetThreadDescription(IntPtr h, out IntPtr desc);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);

    /// <summary>10. Idle (all locked; one unlocked with auto-lock), soak for leaks, settings not rewritten, nothing written while idle.</summary>
    private static void S10Resources()
    {
        const string sc = "10-resources";
        var idleMinutes = double.Parse(Environment.GetEnvironmentVariable("FUNCTEST_IDLE_MIN") ?? "10", CultureInfo.InvariantCulture);
        var soakMinutes = double.Parse(Environment.GetEnvironmentVariable("FUNCTEST_SOAK_MIN") ?? "20", CultureInfo.InvariantCulture);
        var main = FreshSetup(autoLock: 15);
        LockAllUi(main);

        // Settings: Save without changes must not rewrite the file
        var before = File.GetLastWriteTimeUtc(App.Settings);
        var sf = App.OpenSettings(main);
        Flows.Accept(sf, "Save", 1500);
        Win.WaitGone(sf, 5000);
        Thread.Sleep(1500);
        var after = File.GetLastWriteTimeUtc(App.Settings);
        Check(sc, "Settings → Save without changes does not rewrite the settings file", "LastWriteTime unchanged", before == after, $"{before:HH:mm:ss.fff} → {after:HH:mm:ss.fff}");

        // Idle, everything locked, window closed
        Win.CloseLikeX(main);
        Thread.Sleep(15_000); // trim timer (5 s) and settle
        var clock = Stopwatch.StartNew();
        var samples = new List<Sample> { Take(clock) };
        var settingsTime = File.GetLastWriteTimeUtc(App.Settings);
        var dirTimes = Directory.GetFiles(App.ExeDir).ToDictionary(f => f, File.GetLastWriteTimeUtc);

        // Which thread used CPU in each 30 s interval, and which broadcasts arrived (explains idle bursts, REVIEW-PLAN C).
        var mainTid = (int)App.MainThreadId;
        var threadRows = new List<string> { "seconds,threadId,thread,cpuMs,contextSwitches" };
        var lastCpu = ThreadCpu(App.Proc!);
        var lastSample = samples[0];
        using var sniffer = new Sniffer(clock);
        while (clock.Elapsed.TotalMinutes < idleMinutes)
        {
            Thread.Sleep(30_000);
            var sample = Take(clock);
            samples.Add(sample);
            var cpuNow = ThreadCpu(App.Proc!);
            foreach (var (id, (ms, name)) in cpuNow)
            {
                var dms = ms - (lastCpu.TryGetValue(id, out var was) ? was.CpuMs : 0);
                var dcs = sample.Threads_.GetValueOrDefault(id) - lastSample.Threads_.GetValueOrDefault(id);
                if (dms > 0 || dcs > 0)
                {
                    var label = id == mainTid ? "UI thread" : name.Length > 0 ? name : "(unnamed)";
                    threadRows.Add(string.Join(",", sample.Sec.ToString("F0", CultureInfo.InvariantCulture), id, label.Replace(',', ';'),
                        dms.ToString("F0", CultureInfo.InvariantCulture), dcs));
                }
            }

            lastCpu = cpuNow;
            lastSample = sample;
        }

        WriteSamples(Path.Combine(OutDir, "functest-idle-locked.csv"), samples, $"FolderLatch v2 Debug test copy, all 3 folders locked, window closed, {idleMinutes} min");
        File.WriteAllLines(Path.Combine(OutDir, "functest-idle-threads.csv"), threadRows);
        File.WriteAllLines(Path.Combine(OutDir, "functest-idle-broadcasts.csv"), ["seconds,message,wParam,text", .. sniffer.Events]);
        // Steady state: from the 60 s sample (the first seconds after closing the window are the memory trim and thread-pool
        // threads retiring; run 'final' showed 47 ms CPU there and 15 ms in the 9.5 min after).
        var f0 = samples.Count > 3 ? samples[2] : samples[0];
        var fl = samples[^1];
        var cpu = fl.CpuMs - f0.CpuMs;
        var cs = Switches(f0, fl);
        var secs = fl.Sec - f0.Sec;
        Check(sc, $"idle {idleMinutes:F0} min, all locked: CPU", "< 50 ms CPU in total", cpu < 50, $"{cpu:F0} ms CPU in {secs:F0} s");
        Check(sc, $"idle {idleMinutes:F0} min, all locked: wake-ups", "< 0.2 context switches/s", cs / secs < 0.2, $"{cs} context switches in {secs:F0} s ({cs / secs:F3}/s)");
        Check(sc, $"idle {idleMinutes:F0} min, all locked: memory stable", "private bytes growth < 1 MB", fl.PrivMB - f0.PrivMB < 1,
            $"private {f0.PrivMB:F1} → {fl.PrivMB:F1} MB, WS {f0.WsMB:F1} → {fl.WsMB:F1} MB, handles {f0.Handles} → {fl.Handles}, GDI {f0.Gdi} → {fl.Gdi}, USER {f0.User} → {fl.User}, threads {f0.Threads} → {fl.Threads}");
        var changedFiles = Directory.GetFiles(App.ExeDir).Where(f => !dirTimes.TryGetValue(f, out var t) || File.GetLastWriteTimeUtc(f) != t).ToList();
        Check(sc, "nothing written while idle", "0 write operations; settings and app folder unchanged",
            fl.Writes == f0.Writes && File.GetLastWriteTimeUtc(App.Settings) == settingsTime && changedFiles.Count == 0,
            $"{fl.Writes - f0.Writes} write ops ({fl.WriteBytes - f0.WriteBytes} bytes); changed files: {string.Join(", ", changedFiles.Select(Path.GetFileName))}");

        // Idle with one folder unlocked and auto-lock on (one-shot timer): still no wake-ups
        main = App.ShowMain();
        EnsureUnlocked(main, "Private-Docs");
        Win.CloseLikeX(main);
        Thread.Sleep(15_000);
        clock.Restart();
        var s2 = new List<Sample> { Take(clock) };
        var shortIdle = Math.Min(5, idleMinutes);
        while (clock.Elapsed.TotalMinutes < shortIdle)
        {
            Thread.Sleep(30_000);
            s2.Add(Take(clock));
        }

        WriteSamples(Path.Combine(OutDir, "functest-idle-unlocked.csv"), s2, $"one folder unlocked, auto-lock 15 min, window closed, {shortIdle} min");
        cpu = s2[^1].CpuMs - s2[0].CpuMs;
        cs = Switches(s2[0], s2[^1]);
        secs = s2[^1].Sec - s2[0].Sec;
        Check(sc, $"idle {shortIdle:F0} min, one unlocked + auto-lock", "< 50 ms CPU, < 0.2 context switches/s", cpu < 50 && cs / secs < 0.2,
            $"{cpu:F0} ms CPU, {cs} context switches in {secs:F0} s; private {s2[0].PrivMB:F1} → {s2[^1].PrivMB:F1} MB");

        // Soak: UI cycles, sampled per cycle
        clock.Restart();
        var soak = new List<Sample>();
        var cycle = 0;
        var failures = 0;
        while (clock.Elapsed.TotalMinutes < soakMinutes)
        {
            cycle++;
            try
            {
                main = App.ShowMain();
                if (App.Rows(main).Count == 0)
                {
                    App.EnterCodeFromMain(main);
                }

                foreach (var f in App.Folders)
                {
                    if (App.RowButton(main, Path.GetFileName(f), "Unlock") is { } b)
                    {
                        Win.Click(b, 150);
                    }
                }

                if (cycle % 3 == 0)
                {
                    var s = App.OpenSettings(main);
                    Win.Click(Win.Child(s, "Cancel"));
                    Win.WaitGone(s);
                }

                Thread.Sleep(300);
                Win.Click(Win.Child(main, "Lock &all"));
                WaitFor(() => Disk.AllState("Locked"), 5000);
                Win.CloseLikeX(main);
                Thread.Sleep(cycle % 5 == 0 ? 7000 : 800);
                failures = 0;
            }
            catch (Exception ex)
            {
                failures++;
                Log.Info($"soak cycle {cycle}: {ex.Message}");
                App.DismissBoxes();
                if (failures > 5)
                {
                    break;
                }
            }

            if (cycle % 5 == 0)
            {
                soak.Add(Take(clock));
            }
        }

        WriteSamples(Path.Combine(OutDir, "functest-soak.csv"), soak, $"soak {soakMinutes} min, {cycle} cycles (show, code, unlock all, every 3rd Settings, Lock all, close); one sample per 5 cycles after a 7 s pause");
        if (soak.Count >= 6)
        {
            var first = soak.Take(3).ToList();
            var last = soak.TakeLast(3).ToList();
            double Avg(IEnumerable<Sample> l, Func<Sample, double> f) => l.Average(f);
            var dh = Avg(last, x => x.Handles) - Avg(first, x => x.Handles);
            var dg = Avg(last, x => x.Gdi) - Avg(first, x => x.Gdi);
            var du = Avg(last, x => x.User) - Avg(first, x => x.User);
            var dp = Avg(last, x => x.PrivMB) - Avg(first, x => x.PrivMB);
            // Private bytes follow a GC saw-tooth (about 7-8 MB up, then back down at a full collection every ~10 min of
            // cycles), so first-3 vs last-3 depends on where in the tooth the run ends (2026-12-03: +10.2 MB at a peak).
            // A leak raises the floor and the peaks: compare the lowest and highest sample of the last third with those
            // of the middle third (the first third is warm-up).
            var third = soak.Count / 3;
            var mid = soak.Skip(third).Take(third).ToList();
            var end = soak.Skip(2 * third).ToList();
            var dFloor = end.Min(x => x.PrivMB) - mid.Min(x => x.PrivMB);
            var dPeak = end.Max(x => x.PrivMB) - mid.Max(x => x.PrivMB);
            Check(sc, $"soak {soakMinutes:F0} min ({cycle} cycles): no leaks",
                "handles +<20, GDI +<10, USER +<10 (first 3 vs last 3 samples); private bytes floor and peak +<3 MB (last third vs middle third)",
                dh < 20 && dg < 10 && du < 10 && dFloor < 3 && dPeak < 3 && failures <= 5,
                $"handles {dh:+0.0;-0.0}, GDI {dg:+0.0;-0.0}, USER {du:+0.0;-0.0}; private floor {mid.Min(x => x.PrivMB):F1} → {end.Min(x => x.PrivMB):F1} MB, " +
                $"peak {mid.Max(x => x.PrivMB):F1} → {end.Max(x => x.PrivMB):F1} MB (first 3 vs last 3: {dp:+0.0;-0.0} MB); failures {failures}");
        }
        else
        {
            Check(sc, "soak", "≥ 6 samples", false, $"{soak.Count} samples, {cycle} cycles, failures {failures}");
        }

        App.Kill();
    }

    // ---------------------------------------------------------------- context switches (all threads of a process)

    /// <summary>Context switches between two samples: per thread id (threads that ended are not counted negative; new ones fully).</summary>
    private static long Switches(Sample a, Sample b) =>
        b.Threads_.Sum(kv => a.Threads_.TryGetValue(kv.Key, out var before) ? Math.Max(0, kv.Value - before) : kv.Value);

    private static Dictionary<long, long> ThreadSwitches(int pid)
    {
        var d = new Dictionary<long, long>();
        ContextSwitches(pid, d);
        return d;
    }

    private static long ContextSwitches(int pid, Dictionary<long, long>? perThread = null)
    {
        var size = 1 << 20;
        while (true)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var st = NtQuerySystemInformation(5, buf, size, out var needed);
                if (st == unchecked((int)0xC0000004))
                {
                    size = Math.Max(size * 2, needed + 65536);
                    continue;
                }

                if (st != 0)
                {
                    return -1;
                }

                var offset = 0;
                while (true)
                {
                    var entry = buf + offset;
                    var next = Marshal.ReadInt32(entry);
                    var threads = Marshal.ReadInt32(entry, 4);
                    var id = (long)Marshal.ReadIntPtr(entry, 0x50);
                    if (id == pid)
                    {
                        long sum = 0;
                        for (var t = 0; t < threads; t++)
                        {
                            var cs = (uint)Marshal.ReadInt32(entry, 0x100 + t * 0x50 + 0x40);
                            sum += cs;
                            if (perThread is not null)
                            {
                                perThread[(long)Marshal.ReadIntPtr(entry, 0x100 + t * 0x50 + 0x30)] = cs; // ClientId.UniqueThread
                            }
                        }

                        return sum;
                    }

                    if (next == 0)
                    {
                        return -1;
                    }

                    offset += next;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int needed);
}
