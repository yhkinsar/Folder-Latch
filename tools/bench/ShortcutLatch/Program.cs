// ShortcutLatch — PROTOTYPE of "option 1": junction swap + targeted deny on shortcut targets. Bench tool, not product code.
// THROW-AWAY TREES ONLY (bench roots under %TEMP% or E:\flbench-lockscale, with the .folderlatch-bench marker).
//
//   ShortcutLatch feas    <benchRoot>                      feasibility: OpenFileById(object id), .lnk parsing, jump lists
//   ShortcutLatch bench   <benchRoot> <items> <results.csv> [--targets 10,100,1000] [--keep] [--no-recycle] [--no-interrupt]
//   ShortcutLatch recycle <benchRoot> <items> <results.csv> [--verbs]   Recycle Bin checks on a throw-away tree (see RecycleCheck.cs)
//   ShortcutLatch multi   <hRoot> <eRoot> <items> <results.csv>   several folders on 2 volumes locked together (see MultiLock.cs)
//   ShortcutLatch deletetest <hRoot> <eRoot> <results.csv> [--only T1Store,a-api,...]   can a LOCKED folder be deleted/lost from the shell? (DeleteTest.cs)
//   ShortcutLatch adopt  <benchRoot>                      adopt <benchRoot>\tree (store + junction)
//   ShortcutLatch lock    <benchRoot> <source>...          scan the given shortcut sources (files or folders), then lock
//   ShortcutLatch unlock  <benchRoot>
//   ShortcutLatch state   <benchRoot>
//   ShortcutLatch scan    <benchRoot> <source>...          scan only (read-only), prints targets
//   ShortcutLatch cleanup <benchRoot>                      unlock, undo adoption, delete the tree (never through a junction)
//   ShortcutLatch lnkinfo <lnk>... | procpath <pid> | finalpath <path>... | probe <path>... | acecheck <realDir>   read-only helpers for Test-InstalledApp.ps1 (AppTest.cs)
//
// Shortcut sources are always EXPLICIT arguments. The product's default list would be (NOT scanned by this tool):
//   %APPDATA%\Microsoft\Windows\Recent\*.lnk
//   %APPDATA%\Microsoft\Windows\Recent\AutomaticDestinations\*.automaticDestinations-ms
//   %APPDATA%\Microsoft\Windows\Recent\CustomDestinations\*.customDestinations-ms
//   %USERPROFILE%\Desktop, %PUBLIC%\Desktop (*.lnk)
//   %APPDATA%\Microsoft\Windows\Start Menu (recursive), %ProgramData%\Microsoft\Windows\Start Menu (recursive)
//   Quick Access pins: f01b4d95cf55d32a.automaticDestinations-ms in AutomaticDestinations (already covered above)
//
// Safety: refuses drive G: and network paths everywhere (Guard), refuses bench roots outside the allowed places or
// without the marker. SL_EXIT_AT=<point> makes lock/unlock exit part-way (interrupt tests).
using System.Globalization;
using ShortcutLatch;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;
var rc = 0;
var thread = new Thread(() => rc = Cli.Run(args));
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();
return rc;

internal static class Cli
{
    public const string Marker = ".folderlatch-bench";

    public static int Run(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: see Program.cs header");
            return 2;
        }

        try
        {
            switch (args[0])
            {
                case "feas":
                    return Feasibility.Run(SafeRoot(args[1], create: true));
                case "bench":
                    return Bench.Run(SafeRoot(args[1], create: true), int.Parse(args[2]), Path.GetFullPath(args[3]), args[4..]);
                case "recycle":
                    return RecycleCheck.Run(SafeRoot(args[1], create: true), int.Parse(args[2]), Path.GetFullPath(args[3]), args.Contains("--verbs"));
                case "deletetest":
                    return DeleteTest.Run(SafeRoot(args[1], create: true), SafeRoot(args[2], create: true), Path.GetFullPath(args[3]), args[4..]);
                case "multi":
                {
                    var h = SafeRoot(args[1], create: true);
                    var e = SafeRoot(args[2], create: true);
                    return MultiBench.Run(h, e, int.Parse(args[3]), Path.GetFullPath(args[4]), args.Contains("--keep"));
                }
                case "multi-cleanup":
                    MultiBench.Cleanup(SafeRoot(args[1], create: false), SafeRoot(args[2], create: false));
                    return 0;
                case "adopt":
                {
                    var root = SafeRoot(args[1], create: false);
                    var l = Latch1.Adopt(Path.Combine(root, "tree"));
                    SaveLatched(root, l);
                    Console.WriteLine($"adopted: {l.Folder} -> {l.Real}");
                    return 0;
                }
                case "lock":
                {
                    var root = SafeRoot(args[1], create: false);
                    var l = LoadLatched(root);
                    var r = Latch1.Lock(l, args[2..], Path.Combine(root, "work"));
                    Console.WriteLine($"lock: {r}\nscan: {r.Scan}\nstate: {Latch1.GetState(l)}");
                    return 0;
                }
                case "unlock":
                {
                    var root = SafeRoot(args[1], create: false);
                    var l = LoadLatched(root);
                    var r = Latch1.Unlock(l);
                    Console.WriteLine($"unlock: {r}\nstate: {Latch1.GetState(l)}");
                    return 0;
                }
                case "state":
                {
                    var root = SafeRoot(args[1], create: false);
                    var l = LoadLatched(root);
                    Console.WriteLine($"state: {Latch1.GetState(l)} probe: {Latch1.Probe(l)}");
                    return 0;
                }
                case "scan":
                {
                    var root = SafeRoot(args[1], create: false);
                    var l = LoadLatched(root);
                    var st = new ScanStats();
                    foreach (var t in Latch1.Scan(l, args[2..], Path.Combine(root, "work"), st))
                    {
                        Console.WriteLine($"{t.Via,-6} {(t.IsDir ? "D" : "F")} {t.Id} {t.Path}  <- {t.Source}");
                    }

                    Console.WriteLine(st);
                    return 0;
                }
                case "lnkinfo":
                    return AppTest.LnkInfo(args[1..]);
                case "procpath":
                    return AppTest.ProcPath(int.Parse(args[1]));
                case "finalpath":
                    return AppTest.FinalPaths(args[1..]);
                case "probe":
                    return AppTest.Probe(args[1..]);
                case "acecheck":
                    return AppTest.AceCheck(Path.GetFullPath(args[1]));
                case "cleanup":
                    Cleanup(SafeRoot(args[1], create: false));
                    return 0;
                default:
                    Console.Error.WriteLine("unknown command " + args[0]);
                    return 2;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }

    public static string SafeRoot(string path, bool create)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        if (Guard.IsForbidden(full))
        {
            throw new InvalidOperationException("Refusing drive G: / network paths.");
        }

        var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\') + "\\";
        if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
            && !full.StartsWith(@"E:\flbench-lockscale", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Bench roots must be under {temp} or E:\\flbench-lockscale.");
        }

        if (Directory.Exists(full))
        {
            if (!File.Exists(Path.Combine(full, Marker)))
            {
                throw new InvalidOperationException($"{full} exists but has no {Marker} marker; refusing.");
            }
        }
        else if (create)
        {
            Directory.CreateDirectory(full);
            File.WriteAllText(Path.Combine(full, Marker), "ShortcutLatch bench root; safe to delete.");
        }
        else
        {
            throw new DirectoryNotFoundException(full);
        }

        return full;
    }

    public static void SaveLatched(string root, Latched l) =>
        File.WriteAllLines(Path.Combine(root, "latched.txt"), [l.Folder, l.Real]);

    public static Latched LoadLatched(string root)
    {
        var lines = File.ReadAllLines(Path.Combine(root, "latched.txt"));
        var l = new Latched(lines[0], lines[1]);
        if (!l.Folder.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)
            || !l.Real.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("latched.txt points outside the bench root");
        }

        return l;
    }

    /// <summary>Unlock (repairs any partial state), undo adoption, then delete what the bench created. Never through a junction.</summary>
    public static void Cleanup(string root)
    {
        var latchedFile = Path.Combine(root, "latched.txt");
        var tree = Path.Combine(root, "tree");
        var store = Path.Combine(root, Latch1.StoreName);
        if (File.Exists(latchedFile))
        {
            var l = LoadLatched(root);
            if (Directory.Exists(l.Real))
            {
                Latch1.Release(l);
            }

            File.Delete(latchedFile);
        }

        if (Directory.Exists(store))
        {
            Native.SetDeny(store, Latch1.DirMask, add: false);
            if (Directory.EnumerateFileSystemEntries(store).Any())
            {
                throw new InvalidOperationException("store not empty after release; leaving it: " + store);
            }

            new DirectoryInfo(store).Attributes = FileAttributes.Directory;
            Directory.Delete(store);
        }

        foreach (var d in Directory.GetDirectories(root))
        {
            var name = Path.GetFileName(d);
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException("refusing to delete through a junction: " + d);
            }

            if (name == "tree" || name == "work" || name == "feas" || name.StartsWith("src", StringComparison.Ordinal))
            {
                AssertNoReparsePoints(d);
                Directory.Delete(d, recursive: true);
            }
        }

        if (Directory.EnumerateFileSystemEntries(root).All(p => Path.GetFileName(p) == Marker))
        {
            File.Delete(Path.Combine(root, Marker));
            Directory.Delete(root);
            Console.WriteLine("cleanup: removed " + root);
        }
        else
        {
            Console.WriteLine("cleanup: left " + root + " (other files present)");
        }
    }

    private static void AssertNoReparsePoints(string dir)
    {
        foreach (var d in Directory.EnumerateDirectories(dir, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException("reparse point inside " + dir + ": " + d);
            }
        }
    }

    // ---------------- Probes (what a user/app would see) ----------------

    public static string ProbeOpen(string file)
    {
        if (Guard.IsForbidden(file))
        {
            return "SKIPPED(G:)";
        }

        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return "OPENS";
        }
        catch (UnauthorizedAccessException) { return "denied"; }
        catch (FileNotFoundException) { return "not-found"; }
        catch (DirectoryNotFoundException) { return "not-found"; }
        catch (IOException e) { return "io:" + e.HResult.ToString("X"); }
    }

    public static string ProbeList(string dir)
    {
        if (Guard.IsForbidden(dir))
        {
            return "SKIPPED(G:)";
        }

        try
        {
            return Directory.EnumerateFileSystemEntries(dir).Any() ? "LISTS" : "LISTS(empty)";
        }
        catch (UnauthorizedAccessException) { return "denied"; }
        catch (DirectoryNotFoundException) { return "not-found"; }
        catch (IOException e) { return "io:" + e.HResult.ToString("X"); }
    }

    public static string Probe(string path, bool dir) => dir ? ProbeList(path) : ProbeOpen(path);
}
