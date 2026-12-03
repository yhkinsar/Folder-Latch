// PackagingBench: launch -> "tray ready" for a TEST COPY of FolderLatch.exe started with --tray.
//
// Definition of "tray ready": the first moment the app's PRIMARY (UI) thread owns a window that answers WM_NULL.
// TrayContext's constructor creates the hidden main form's handle and the tray icon before Application.Run starts;
// a cross-thread SendMessage to that window is only answered once the message loop pumps, so the answer time is
// "start-up finished, now idle in the tray". The tray icon itself doesn't exist on the hidden desktop (see README
// limits), so this excludes the shell's icon-add round trip. Also records the process CPU time at that moment.
//
// Usage: PackagingBench tray <exe> <label> <csv>   (appends one row: label,readyMs,cpuMsAtReady,privateMB)
//
// Safety: same rules as tools/bench/Harness: the exe's folder needs folderlatch.settings.json whose folders all hold
// the .folderlatch-bench marker; refuses to run while any FolderLatch is running; ends only the process it started.
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

internal static class Program
{
    private const string DesktopName = "FLPkgDesk";

    private static int Main(string[] args)
    {
        if (args.Length < 4 || args[0] != "tray") { Console.WriteLine("Usage: PackagingBench tray <exe> <label> <csv>"); return 64; }
        var exe = Path.GetFullPath(args[1]);
        var settings = Path.Combine(Path.GetDirectoryName(exe)!, "folderlatch.settings.json");
        using (var doc = JsonDocument.Parse(File.ReadAllText(settings)))
        {
            var folders = doc.RootElement.GetProperty("Folders").EnumerateArray().Select(f => f.GetProperty("Path").GetString() ?? "").ToList();
            if (folders.Count == 0 || folders.Any(f => !File.Exists(Path.Combine(f, ".folderlatch-bench"))))
                throw new InvalidOperationException("Refused: folders must carry .folderlatch-bench markers.");
        }
        if (Process.GetProcessesByName("FolderLatch").Length > 0)
            throw new InvalidOperationException("A FolderLatch is already running; not starting.");

        var desk = CreateDesktop(DesktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (desk == IntPtr.Zero) throw new Win32Exception();
        string row = "";
        var t = new Thread(() =>
        {
            SetThreadDesktop(desk);
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = DesktopName };
            var cmd = new StringBuilder($"\"{exe}\" --tray");
            var sw = Stopwatch.StartNew();
            if (!CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, Path.GetDirectoryName(exe), ref si, out var pi))
                throw new Win32Exception();
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            using var proc = Process.GetProcessById(pi.dwProcessId);
            try
            {
                var tid = (uint)pi.dwThreadId;
                long ready = -1;
                while (sw.ElapsedMilliseconds < 30000 && ready < 0)
                {
                    foreach (var h in Windows(desk, tid))
                    {
                        if (SendMessageTimeout(h, 0, 0, 0, 2 /*SMTO_ABORTIFHUNG*/, 5000, out _) != IntPtr.Zero) { ready = sw.ElapsedMilliseconds; break; }
                    }
                    if (ready < 0) Thread.Sleep(2);
                }
                proc.Refresh();
                var inv = CultureInfo.InvariantCulture;
                row = string.Join(",", args[2], ready, (long)proc.TotalProcessorTime.TotalMilliseconds, (proc.PrivateMemorySize64 / 1048576.0).ToString("F1", inv));
                Console.WriteLine(row);
            }
            finally { try { proc.Kill(); proc.WaitForExit(5000); } catch { } }
        });
        t.Start(); t.Join();
        CloseDesktop(desk);
        File.AppendAllText(args[3], row + Environment.NewLine);
        return 0;
    }

    private static List<IntPtr> Windows(IntPtr desk, uint tid)
    {
        var list = new List<IntPtr>();
        EnumDesktopWindows(desk, (h, l) => { if (GetWindowThreadProcessId(h, out _) == tid) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateDesktop(string name, IntPtr dev, IntPtr mode, int flags, uint access, IntPtr sa);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr h);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desk, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr h, int msg, nint w, nint l, int flags, int timeout, out IntPtr result);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcess(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO { public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
}
