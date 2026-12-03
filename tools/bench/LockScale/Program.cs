// LockScale — measures FolderLatch's per-file ACL lock on large synthetic trees and compares it with a
// junction-swap prototype (JunctionLatch.cs). THROW-AWAY TREES ONLY.
//
//   dotnet run --project tools/bench/LockScale -c Release -- run <benchRoot> <items> <results.csv> [--runs N] [--interrupt] [--no-junction] [--keep]
//   dotnet run --project tools/bench/LockScale -c Release -- cleanup <benchRoot>
//
// Safety: refuses any path on drive G: (the owner's data drive) and any existing benchRoot without the
// ".folderlatch-bench" marker. It only ever touches <benchRoot>\tree (and <benchRoot>\.latch-store).
//
// Tree shape: tree\Lxxx\Myy\fzz.txt with 50 folders per Lxxx and 21 empty files per Myy, so 1,101 items per Lxxx
// and ~21 files per folder — the same ratio as the owner's big folder (527,427 files / 25,013 folders).
using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using FolderLatch.Core;
using LockScale;

const string Marker = ".folderlatch-bench";
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args.Length >= 2 && args[0] == "lock-child")
{
    Latch.Lock(args[1]); // killed part-way by the parent to simulate a lock cut off at shutdown
    return 0;
}

if (args.Length >= 2 && args[0] == "cleanup")
{
    var r = SafeRoot(args[1], create: false);
    Cleanup(r);
    return 0;
}

if (args.Length < 4 || args[0] != "run")
{
    Console.Error.WriteLine("usage: run <benchRoot> <items> <results.csv> [--runs N] [--interrupt] [--no-junction] [--keep] | cleanup <benchRoot>");
    return 2;
}

var root = SafeRoot(args[1], create: true);
var target = int.Parse(args[2]);
var csv = Path.GetFullPath(args[3]);
var runs = args.Contains("--runs") ? int.Parse(args[Array.IndexOf(args, "--runs") + 1]) : 2;
var interrupt = args.Contains("--interrupt");
var junction = !args.Contains("--no-junction");
var keep = args.Contains("--keep");
var drive = char.ToUpperInvariant(root[0]);

var tree = Path.Combine(root, "tree");
var l1 = Math.Max(1, (int)Math.Round(target / 1101.0));
var items = l1 * 1101;
var deepFile = Path.Combine(tree, "L000", "M00", "f00.txt");
var deepDir = Path.Combine(tree, "L000", "M00");

if (!File.Exists(csv))
{
    File.WriteAllText(csv, "utc,drive,items,approach,step,run,wall_ms,cpu_ms,disk_read_mb,disk_write_mb,disk_reads,disk_writes,note\n");
}

void Row(string approach, string step, int run, double ms, double cpu, DiskCounters? d, string note = "")
{
    var line = string.Join(',', DateTime.UtcNow.ToString("s"), drive, items, approach, step, run, ms.ToString("F1"),
        cpu.ToString("F0"), d is { } x ? (x.BytesRead / 1048576.0).ToString("F1") : "", d is { } y ? (y.BytesWritten / 1048576.0).ToString("F1") : "",
        d?.Reads.ToString() ?? "", d?.Writes.ToString() ?? "", note.Replace(',', ';'));
    File.AppendAllText(csv, line + "\n");
    Console.WriteLine($"{approach,-9} {step,-22} run {run}  {ms,10:F1} ms  cpu {cpu,7:F0} ms  " +
                      (d is { } z ? $"disk R {z.BytesRead / 1048576.0,7:F1} MB / W {z.BytesWritten / 1048576.0,7:F1} MB ({z.Reads} / {z.Writes} ops)" : "disk n/a") +
                      (note.Length > 0 ? "  " + note : ""));
}

(double ms, double cpu, DiskCounters? disk) Measure(Action a)
{
    var proc = Process.GetCurrentProcess();
    var cpu0 = proc.TotalProcessorTime;
    var d0 = Native.ReadDisk(drive);
    var sw = Stopwatch.StartNew();
    a();
    sw.Stop();
    var d1 = Native.ReadDisk(drive);
    proc.Refresh();
    return (sw.Elapsed.TotalMilliseconds, (proc.TotalProcessorTime - cpu0).TotalMilliseconds,
        d0 is { } x && d1 is { } y ? y - x : null);
}

Console.WriteLine($"Bench root {root}, {items:N0} items ({l1} x 1,101), drive {drive}:");

// ---- Build the tree ----
if (Directory.Exists(tree))
{
    throw new InvalidOperationException("tree already exists; run cleanup first");
}

var build = Measure(() =>
{
    Directory.CreateDirectory(tree);
    Parallel.For(0, l1, i =>
    {
        var a = Path.Combine(tree, $"L{i:D3}");
        Directory.CreateDirectory(a);
        for (var m = 0; m < 50; m++)
        {
            var b = Path.Combine(a, $"M{m:D2}");
            Directory.CreateDirectory(b);
            for (var f = 0; f < 21; f++)
            {
                File.Create(Path.Combine(b, $"f{f:D2}.txt")).Dispose();
            }
        }
    });
    File.WriteAllText(deepFile, "bench");
});
Row("setup", "create-tree", 1, build.ms, build.cpu, build.disk);

// ---- Per-file ACL lock (FolderLatch today) ----
for (var run = 1; run <= runs; run++)
{
    var t = Measure(() => Latch.Lock(tree));
    Row("per-file", "lock", run, t.ms, t.cpu, t.disk,
        $"state={Latch.GetState(tree)} deep-file-by-path={Probe(deepFile)} list={ProbeList(tree)}");
    t = Measure(() => Latch.Lock(tree));
    Row("per-file", "lock-again (no-op)", run, t.ms, t.cpu, t.disk);
    t = Measure(() => Latch.Unlock(tree));
    Row("per-file", "unlock", run, t.ms, t.cpu, t.disk,
        $"state={Latch.GetState(tree)} deep-file-by-path={Probe(deepFile)} list={ProbeList(tree)}");
}

// ---- Interrupted lock (shutdown cuts it off) ----
if (interrupt)
{
    var full = Measure(() => Latch.Lock(tree)).ms;
    Latch.Unlock(tree);
    foreach (var frac in new[] { 0.1, 0.5 })
    {
        var exe = Environment.ProcessPath!;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add(Path.ChangeExtension(typeof(Program).Assembly.Location, ".dll"));
        }

        psi.ArgumentList.Add("lock-child");
        psi.ArgumentList.Add(tree);
        var sw = Stopwatch.StartNew();
        using (var child = Process.Start(psi)!)
        {
            Thread.Sleep(TimeSpan.FromMilliseconds(Math.Max(50, full * frac)));
            if (!child.HasExited)
            {
                child.Kill();
            }

            child.WaitForExit();
        }

        var killedAt = sw.Elapsed.TotalMilliseconds;
        var (unprotectedFiles, unprotectedDirs) = ScanUnprotected();
        Row("per-file", $"killed at {frac:P0}", 1, killedAt, 0, null,
            $"state={Latch.GetState(tree)} unprotected files={unprotectedFiles} dirs={unprotectedDirs} of {items}");
        var again = Measure(() => Latch.Lock(tree));
        (unprotectedFiles, unprotectedDirs) = ScanUnprotected();
        Row("per-file", "lock after kill", 1, again.ms, again.cpu, again.disk,
            $"still unprotected files={unprotectedFiles} dirs={unprotectedDirs}");
        var un = Measure(() => Latch.Unlock(tree));
        Row("per-file", "unlock after kill", 1, un.ms, un.cpu, un.disk, $"state={Latch.GetState(tree)}");
    }
}

// ---- Junction swap prototype ----
if (junction)
{
    string real = "";
    var t = Measure(() => real = JunctionLatch.Adopt(tree));
    Row("junction", "adopt (move+link)", 1, t.ms, t.cpu, t.disk, $"real={Path.GetFileName(real)}");
    var realDeep = Path.Combine(real, "L000", "M00", "f00.txt");
    for (var run = 1; run <= runs; run++)
    {
        t = Measure(() => JunctionLatch.Lock(tree, real));
        Row("junction", "lock", run, t.ms, t.cpu, t.disk,
            $"old-path-file={Probe(deepFile)} old-path-list={ProbeList(tree)} store-list={ProbeList(JunctionLatch.StoreOf(tree))} " +
            $"real-list={ProbeList(real)} real-subdir-list={ProbeList(Path.Combine(real, "L000"))} real-file-by-path={Probe(realDeep)}");
        t = Measure(() => JunctionLatch.Lock(tree, real));
        Row("junction", "lock-again", run, t.ms, t.cpu, t.disk, "adds a 2nd ACE in the prototype; product code would check first");
        JunctionLatch.SetDenyList(real, deny: false);
        t = Measure(() => JunctionLatch.Unlock(tree, real));
        Row("junction", "unlock", run, t.ms, t.cpu, t.disk,
            $"old-path-file={Probe(deepFile)} old-path-list={ProbeList(tree)} junction={JunctionLatch.IsJunction(tree)}");
    }

    // The same one-folder ACE written the way .NET's SetAccessControl does (SetNamedSecurityInfo): does it walk the tree?
    t = Measure(() => JunctionLatch.SetDenyListNamed(real, deny: true));
    Row("junction", "deny via SetNamedSecInfo", 1, t.ms, t.cpu, t.disk, "comparison: non-inherited ACE via .NET API");
    t = Measure(() => JunctionLatch.SetDenyListNamed(real, deny: false));
    Row("junction", "undo via SetNamedSecInfo", 1, t.ms, t.cpu, t.disk);

    t = Measure(() => JunctionLatch.Release(tree, real));
    Row("junction", "release (move back)", 1, t.ms, t.cpu, t.disk, $"deep-file={Probe(deepFile)}");
}

if (!keep)
{
    var c = Measure(() => Cleanup(root));
    Row("setup", "delete-tree", 1, c.ms, c.cpu, c.disk);
}

return 0;

(int files, int dirs) ScanUnprotected()
{
    // Names come from the known layout: listing is denied while (partly) locked, but reading an ACL by exact path works.
    int files = 0, dirs = 0;
    Parallel.For(0, l1, i =>
    {
        int f0 = 0, d0 = 0;
        var a = Path.Combine(tree, $"L{i:D3}");
        if (!HasInheritedDeny(new DirectoryInfo(a).GetAccessControl(AccessControlSections.Access)))
        {
            d0++;
        }

        for (var m = 0; m < 50; m++)
        {
            var b = Path.Combine(a, $"M{m:D2}");
            if (!HasInheritedDeny(new DirectoryInfo(b).GetAccessControl(AccessControlSections.Access)))
            {
                d0++;
            }

            for (var f = 0; f < 21; f++)
            {
                if (!HasInheritedDeny(new FileInfo(Path.Combine(b, $"f{f:D2}.txt")).GetAccessControl(AccessControlSections.Access)))
                {
                    f0++;
                }
            }
        }

        Interlocked.Add(ref files, f0);
        Interlocked.Add(ref dirs, d0);
    });
    return (files, dirs);
}

static bool HasInheritedDeny(FileSystemSecurity s)
{
    foreach (FileSystemAccessRule r in s.GetAccessRules(false, true, typeof(System.Security.Principal.SecurityIdentifier)))
    {
        if (r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Equals(Latch.Everyone)
            && (r.FileSystemRights & FileSystemRights.ReadData) != 0)
        {
            return true;
        }
    }

    return false;
}

static string Probe(string file)
{
    try
    {
        using var fs = File.OpenRead(file);
        return "OPENS";
    }
    catch (UnauthorizedAccessException) { return "denied"; }
    catch (FileNotFoundException) { return "not-found"; }
    catch (DirectoryNotFoundException) { return "not-found"; }
    catch (IOException e) { return "io:" + e.HResult.ToString("X"); }
}

static string ProbeList(string dir)
{
    try
    {
        return Directory.EnumerateFileSystemEntries(dir).Any() ? "LISTS" : "LISTS(empty)";
    }
    catch (UnauthorizedAccessException) { return "denied"; }
    catch (DirectoryNotFoundException) { return "not-found"; }
    catch (IOException e) { return "io:" + e.HResult.ToString("X"); }
}

static string SafeRoot(string path, bool create)
{
    var full = Path.GetFullPath(path).TrimEnd('\\');
    if (char.ToUpperInvariant(full[0]) == 'G')
    {
        throw new InvalidOperationException("Refusing drive G: (the owner's data drive).");
    }

    if (Path.GetPathRoot(full)!.TrimEnd('\\').Equals(full, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException("Refusing a drive root.");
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
        File.WriteAllText(Path.Combine(full, Marker), "LockScale bench root; safe to delete.");
    }
    else
    {
        throw new DirectoryNotFoundException(full);
    }

    return full;
}

static void Cleanup(string root)
{
    var tree = Path.Combine(root, "tree");
    var store = Path.Combine(root, JunctionLatch.StoreName);
    if (Directory.Exists(store))
    {
        // Put any adopted folder back first so nothing is ever deleted through a junction.
        JunctionLatch.SetDenyList(store, deny: false);
        foreach (var real in Directory.GetDirectories(store))
        {
            try { JunctionLatch.SetDenyList(real, deny: false); } catch { /* may have no ACE */ }
            if (JunctionLatch.IsJunction(tree))
            {
                Native.RemoveDirectoryOrThrow(tree);
            }

            if (!Directory.Exists(tree))
            {
                Directory.Move(real, tree);
            }
        }

        new DirectoryInfo(store).Attributes = FileAttributes.Directory;
        Directory.Delete(store);
    }

    if (Directory.Exists(tree))
    {
        if (JunctionLatch.IsJunction(tree))
        {
            throw new InvalidOperationException("tree is still a junction; refusing to delete");
        }

        Latch.Unlock(tree);
        Directory.Delete(tree, recursive: true);
    }
}
