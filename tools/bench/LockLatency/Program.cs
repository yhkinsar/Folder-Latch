// Lock latency benchmark (docs/benchmarks/2026-12-15/lock-latency.md).
// Times the v2 lock steps of FolderLatch.Core (L1-L7, through the internal step hook, called by reflection) on
// THROW-AWAY folders under E:\FolderLatch-Test or H:\FolderLatch-Test only, with SYNTHETIC shortcut sources only (never
// the real Recent, jump lists, Desktop or Start Menu). Refuses G: and any other path.
//
//   tree   <folder> <files> [perDir=100] [depth=1] [bigFiles=0] [bigMB=0]   create a folder of small files (+ big ones)
//   links  <linkDir> <targetDir> <count> [skip=0]                           .lnk files (IShellLink, tracker block) to files
//   adopt  <folder>                                                          adopt (id saved to <root>\latency-ids\<name>.id)
//   bench  <folder> <reps> <label> <csv> <source>[;<source>...]             unlock -> lock (timed) -> state read, x reps
//   unlock <folder> | release <folder>
//   hold   <folder> <seconds> [writeMs=200]                                 holds files open (share none), cwd inside, writes small files
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using FolderLatch.Core;

internal static class Program
{
    private static readonly string[] Roots = [@"E:\FolderLatch-Test\", @"H:\FolderLatch-Test\"];

    private static int Main(string[] a)
    {
        switch (a[0])
        {
            case "tree": Tree(Guard(a[1]), int.Parse(a[2]), Arg(a, 3, 100), Arg(a, 4, 1), Arg(a, 5, 0), Arg(a, 6, 0)); break;
            case "links": MakeLinks(Guard(a[1]), Guard(a[2]), int.Parse(a[3]), Arg(a, 4, 0)); break;
            case "adopt": JunctionLatch.Adopt(Folder(Guard(a[1]), create: true)); Console.WriteLine("adopted"); break;
            case "bench": Bench(Guard(a[1]), int.Parse(a[2]), a[3], a[4], a[5].Split(';').Select(Guard).ToArray()); break;
            case "unlock": JunctionLatch.Unlock(Folder(Guard(a[1]))); break;
            case "release": Release(Guard(a[1])); break;
            case "hold": Hold(Guard(a[1]), int.Parse(a[2]), Arg(a, 3, 200)); break;
            case "randread": RandRead(Guard(a[1]), int.Parse(a[2])); break;
            case "map":Map(Guard(a[1]), int.Parse(a[2])); break;
            case "state":Console.WriteLine(JunctionLatch.GetState(Folder(Guard(a[1])))); break;
            default: Console.Error.WriteLine("unknown command"); return 2;
        }

        return 0;
    }

    private static int Arg(string[] a, int i, int fallback) => a.Length > i ? int.Parse(a[i]) : fallback;

    private static string Guard(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith("G:", StringComparison.OrdinalIgnoreCase)
            || !Roots.Any(r => full.StartsWith(r, StringComparison.OrdinalIgnoreCase) && full.Length > r.Length + 1))
        {
            throw new InvalidOperationException("Refused (not inside a test root): " + full);
        }

        return full;
    }

    private static string IdFile(string folder)
    {
        var root = Roots.First(r => folder.StartsWith(r, StringComparison.OrdinalIgnoreCase));
        var dir = Path.Combine(root, "latency-ids");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, Path.GetFileName(folder) + ".id");
    }

    private static AdoptedFolder Folder(string path, bool create = false)
    {
        var idFile = IdFile(path);
        if (File.Exists(idFile))
        {
            return new AdoptedFolder(path, File.ReadAllText(idFile).Trim());
        }

        if (!create)
        {
            throw new InvalidOperationException("not adopted: " + path);
        }

        var folder = AdoptedFolder.CreateNew(path);
        File.WriteAllText(idFile, folder.Id);
        return folder;
    }

    private static void Release(string path)
    {
        var folder = Folder(path);
        JunctionLatch.Release(folder);
        File.Delete(IdFile(path));
        Console.WriteLine("released");
    }

    // ---- tree --------------------------------------------------------------------------------------

    private static void Tree(string folder, int files, int perDir, int depth, int bigFiles, int bigMb)
    {
        var sw = Stopwatch.StartNew();
        var data = new byte[512];
        Random.Shared.NextBytes(data);
        for (var i = 0; i < files; i++)
        {
            var dir = folder;
            var d = i / perDir;
            for (var level = 0; level < depth; level++)
            {
                dir = Path.Combine(dir, $"d{level}_{d % 1000:000}");
                d /= 7;
            }

            if (i % perDir == 0)
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllBytes(Path.Combine(dir, $"f{i:000000}.dat"), data);
        }

        var big = new byte[1024 * 1024];
        for (var b = 0; b < bigFiles; b++)
        {
            Directory.CreateDirectory(Path.Combine(folder, "big"));
            using var s = File.Create(Path.Combine(folder, "big", $"pak{b:00}.bin"));
            for (var m = 0; m < bigMb; m++)
            {
                s.Write(big);
            }
        }

        Console.WriteLine($"tree {folder}: {files} files, perDir {perDir}, depth {depth}, {bigFiles}x{bigMb} MB, {sw.ElapsedMilliseconds} ms");
    }

    // ---- links -------------------------------------------------------------------------------------

    private static void MakeLinks(string linkDir, string targetDir, int count, int skip)
    {
        Directory.CreateDirectory(linkDir);
        var targets = Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Skip(skip).Take(count).ToList();
        var sw = Stopwatch.StartNew();
        Exception? error = null;
        var made = 0;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var target in targets)
                {
                    var link = (IShellLinkW)new CShellLink();
                    try
                    {
                        link.SetPath(target);
                        ((IPersistFile)link).Save(Path.Combine(linkDir, $"{Path.GetFileName(target)}-{made:000000}.lnk"), true);
                        made++;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(link);
                    }
                }
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw error;
        }

        Console.WriteLine($"links {linkDir}: {made} to {targetDir}, {sw.ElapsedMilliseconds} ms");
    }

    // ---- bench -------------------------------------------------------------------------------------

    private static void Bench(string path, int reps, string label, string csv, string[] sources)
    {
        var folder = Folder(path);
        var scanner = new ShortcutScanner(sources);
        var lockAll = typeof(JunctionLatch).GetMethod("LockAll", BindingFlags.NonPublic | BindingFlags.Static, null,
            [typeof(IReadOnlyList<AdoptedFolder>), typeof(IShortcutScanner), typeof(Action<string>), typeof(CancellationToken)], null)!;
        var unlock = typeof(JunctionLatch).GetMethod("Unlock", BindingFlags.NonPublic | BindingFlags.Static, null,
            [typeof(AdoptedFolder), typeof(Action<string>)], null)!;
        if (!File.Exists(csv))
        {
            File.WriteAllText(csv, "label,rep,pre_state_ms,L1,L2,L3_gone,L4_scan,L5,L6_denies,L7,total,denies,post_state_ms,ui_est_ms,unlock_ms,result\n");
        }

        for (var rep = 1; rep <= reps; rep++)
        {
            if (JunctionLatch.GetState(folder) != LatchState.Unlocked)
            {
                JunctionLatch.Unlock(folder);
            }

            Thread.Sleep(500);
            var marks = new Dictionary<string, double>();
            var denies = 0;
            var sw = Stopwatch.StartNew();
            // What the worker does before the lock (ResetIfPutBack / state reads): one GetState.
            JunctionLatch.GetState(folder);
            var pre = sw.Elapsed.TotalMilliseconds;
            Action<string> step = s =>
            {
                if (s.StartsWith("L6:", StringComparison.Ordinal))
                {
                    denies++;
                    return;
                }

                marks[s] = sw.Elapsed.TotalMilliseconds;
            };
            var results = (IReadOnlyList<LockResult>)lockAll.Invoke(null, [new List<AdoptedFolder> { folder }, scanner, step, CancellationToken.None])!;
            var total = sw.Elapsed.TotalMilliseconds;
            var stateSw = Stopwatch.StartNew();
            var state = JunctionLatch.GetState(folder); // Publish: one state read per folder before the UI changes
            var post = stateSw.Elapsed.TotalMilliseconds;
            var gone = !Path.Exists(path);
            var uSw = Stopwatch.StartNew();
            unlock.Invoke(null, [folder, null]);
            var unlockMs = uSw.Elapsed.TotalMilliseconds;
            double M(string k) => marks.TryGetValue(k, out var v) ? v : double.NaN;
            var line = string.Join(',', label, rep, F(pre), F(M("L1")), F(M("L2")), F(M("L3")), F(M("L4")), F(M("L5")), F(M("L6")),
                F(M("L7")), F(total), denies, F(post), F(total + post), F(unlockMs),
                $"{state}/{(gone ? "gone" : "VISIBLE")}/{results[0].Error?.Replace(',', ';') ?? "ok"}");
            File.AppendAllText(csv, line + "\n");
            Console.WriteLine(line);
        }
    }

    private static string F(double v) => double.IsNaN(v) ? "" : v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    // ---- hold --------------------------------------------------------------------------------------

    private static void Hold(string folder, int seconds, int writeMs)
    {
        var held = new List<FileStream>();
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length < 1 << 20))
        {
            try
            {
                held.Add(new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException)
            {
                // held by someone else
            }

            if (held.Count == 20)
            {
                break;
            }
        }

        var logDir = Path.Combine(folder, "logs");
        Directory.CreateDirectory(logDir);
        Environment.CurrentDirectory = logDir;
        using var log = new FileStream("game.log", FileMode.Append, FileAccess.Write, FileShare.Read);
        Console.WriteLine($"holding {held.Count} files (share none), cwd {logDir}");
        var end = Environment.TickCount64 + seconds * 1000L;
        var n = 0;
        while (Environment.TickCount64 < end)
        {
            try
            {
                File.WriteAllText($"cache{n % 5000:00000}.tmp", "x"); // relative to cwd (still works when locked)
                log.Write("tick\n"u8);
                log.Flush();
                n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // locked: keep going
            }

            Thread.Sleep(writeMs);
        }

        foreach (var h in held)
        {
            h.Dispose();
        }

        Environment.CurrentDirectory = Path.GetTempPath();
        Console.WriteLine($"hold done, {n} writes");
    }

    /// <summary>Device random-read latency: unbuffered 4 KB reads at random offsets of one big file (what a cold metadata read costs).</summary>
    private static void RandRead(string file, int count)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, (FileOptions)0x20000000 /* NO_BUFFERING */);
        var buffer = GC.AllocateArray<byte>(4096 + 4096, pinned: true);
        var times = new List<double>();
        for (var i = 0; i < count; i++)
        {
            fs.Position = Random.Shared.NextInt64(fs.Length / 4096) * 4096;
            var sw = Stopwatch.StartNew();
            fs.ReadExactly(buffer.AsSpan(0, 4096));
            times.Add(sw.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        Console.WriteLine($"randread {count}: median {times[count / 2]:0.00} ms, p90 {times[count * 9 / 10]:0.00} ms, max {times[^1]:0.00} ms");
    }

    /// <summary>Like a game: memory-maps every file over 50 MB (read/write, share read), reads a page every 4 MB, keeps them mapped.</summary>
    private static void Map(string folder, int seconds)
    {
        var maps = new List<(FileStream, System.IO.MemoryMappedFiles.MemoryMappedFile, System.IO.MemoryMappedFiles.MemoryMappedViewAccessor)>();
        long sum = 0;
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length > 50L << 20))
        {
            var fs = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            var mmf = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(fs, null, 0,
                System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: true);
            var view = mmf.CreateViewAccessor();
            for (long o = 0; o < fs.Length; o += 4 << 20)
            {
                sum += view.ReadByte(o);
            }

            view.Write(0, (byte)1); // one dirty page per file
            maps.Add((fs, mmf, view));
        }

        Console.WriteLine($"mapped {maps.Count} files ({sum})");
        Thread.Sleep(seconds * 1000);
        foreach (var (fs, mmf, view) in maps)
        {
            view.Dispose();
            mmf.Dispose();
            fs.Dispose();
        }

        Console.WriteLine("map done");
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath(IntPtr file, int length, IntPtr findData, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription(IntPtr name, int length);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory(IntPtr dir, int length);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments(IntPtr args, int length);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation(IntPtr path, int length, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
