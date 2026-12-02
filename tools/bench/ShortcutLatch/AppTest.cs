using System.ComponentModel;
using System.Diagnostics;

namespace ShortcutLatch;

/// <summary>
/// Read-only helpers for Test-InstalledApp.ps1 (a real program installed inside an option-1 folder). Nothing here writes.
///   ShortcutLatch lnkinfo  &lt;lnk&gt;...    stored paths, tracker object IDs, what Windows resolves, target's own object ID
///   ShortcutLatch procpath &lt;pid&gt;       image path of a running process and the final path of that file
///   ShortcutLatch finalpath &lt;path&gt;...  GetFinalPathNameByHandle of each path (opened for attributes only)
///   ShortcutLatch probe    &lt;path&gt;...   can the file be opened for read (denied / not-found / OPENS)
///   ShortcutLatch acecheck &lt;realDir&gt;    counts entries under a REAL folder (junctions not followed) with a read-blocking Deny Everyone ACE
/// Paths on G: and network paths are refused by Guard in every helper.
/// </summary>
internal static class AppTest
{
    public static int LnkInfo(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            Console.WriteLine("lnk: " + f);
            if (Guard.IsForbidden(f))
            {
                Console.WriteLine("  SKIPPED(G:/network)");
                continue;
            }

            try
            {
                var (raw, tracker) = ShellLinkCom.Read(f);
                var bytes = File.ReadAllBytes(f);
                var d = LinkParser.Parse(bytes);
                Console.WriteLine("  shell raw path      : " + raw);
                Console.WriteLine("  LinkInfo path       : " + d?.LinkInfoPath);
                Console.WriteLine("  IDList path         : " + d?.IdListPath);
                Console.WriteLine("  env path            : " + d?.EnvPath);
                Console.WriteLine("  tracker block       : " + (tracker is null ? "none" : tracker.Length + " bytes"));
                Console.WriteLine("  droid object id     : " + d?.DroidObject + "  (volume " + d?.DroidVolume + ")");
                Console.WriteLine("  birth object id     : " + d?.BirthObject);
                var resolved = ShellLinkCom.Resolve(f);
                Console.WriteLine("  Windows resolves to : " + resolved);
                var path = raw ?? d?.LinkInfoPath ?? d?.IdListPath;
                if (path is not null && !Guard.IsForbidden(path))
                {
                    try
                    {
                        using var h = Native.Open(path, Native.FILE_READ_ATTRIBUTES);
                        Console.WriteLine("  target final path   : " + Native.FinalPath(h));
                        var oid = Native.GetObjectId(h, create: false, out var err);
                        Console.WriteLine("  target object id    : " + (oid is { } o ? o.obj.ToString() : "none (err " + err + ")"));
                    }
                    catch (Win32Exception e)
                    {
                        Console.WriteLine("  target open failed  : " + e.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Console.WriteLine("  ERROR " + e.GetType().Name + ": " + e.Message);
            }
        }

        return 0;
    }

    public static int ProcPath(int pid)
    {
        using var p = Process.GetProcessById(pid);
        var file = p.MainModule?.FileName ?? "?";
        Console.WriteLine("process image path (QueryFullProcessImageName): " + file);
        try
        {
            using var h = Native.Open(file, Native.FILE_READ_ATTRIBUTES);
            Console.WriteLine("GetFinalPathNameByHandle of that file         : " + Native.FinalPath(h));
        }
        catch (Win32Exception e)
        {
            Console.WriteLine("final path failed: " + e.Message);
        }

        return 0;
    }

    public static int FinalPaths(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            try
            {
                using var h = Native.Open(p, Native.FILE_READ_ATTRIBUTES);
                Console.WriteLine($"{p} -> {Native.FinalPath(h)}");
            }
            catch (Exception e)
            {
                Console.WriteLine($"{p} -> {e.GetType().Name}: {e.Message}");
            }
        }

        return 0;
    }

    public static int Probe(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            Console.WriteLine($"{Cli.ProbeOpen(p),-10} {p}");
        }

        return 0;
    }

    public static int AceCheck(string dir)
    {
        Guard.ThrowIfForbidden(dir);
        if (Native.JunctionTarget(dir) is not null)
        {
            throw new InvalidOperationException("acecheck wants the REAL folder, not a junction: " + dir);
        }

        int scanned = 0, denied = 0, errors = 0;
        void Check(string p)
        {
            scanned++;
            try
            {
                if (Native.HasAnyReadDeny(Native.GetDacl(p)))
                {
                    denied++;
                    Console.WriteLine("  Deny Everyone: " + p);
                }
            }
            catch (Win32Exception)
            {
                errors++;
            }
        }

        Check(dir);
        var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var p in Directory.EnumerateFileSystemEntries(dir, "*", opts))
        {
            Check(p);
        }

        Console.WriteLine($"acecheck {dir}: scanned={scanned} with-deny-everyone={denied} errors={errors}");
        return 0;
    }
}
