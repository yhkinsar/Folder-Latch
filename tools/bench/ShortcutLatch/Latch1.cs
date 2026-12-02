using System.ComponentModel;
using System.Text;

namespace ShortcutLatch;

/// <summary>An adopted folder: the old path (junction while unlocked) and the real folder in the store.</summary>
internal sealed record Latched(string Folder, string Real)
{
    public string Store => Path.GetDirectoryName(Real)!;
    public string Id => Path.GetFileName(Real);

    /// <summary>Per-file deny record (write-ahead), kept beside the id folder in the store.</summary>
    public string RecordPath => Path.Combine(Store, Id + ".denies");
}

internal sealed record Target(FileId Id, bool IsDir, string Path, string Via, string Source);

internal sealed class ScanStats
{
    public int SourceFiles, Links, ObjIdHits, PathHits, Outside, SkippedForbidden, NoCandidates;
    public Dictionary<string, int> Errors { get; } = [];

    public void Err(string what) => Errors[what] = Errors.GetValueOrDefault(what) + 1;

    public override string ToString() =>
        $"sources={SourceFiles} links={Links} objid-hits={ObjIdHits} path-hits={PathHits} outside={Outside} " +
        $"skipped-G/net={SkippedForbidden} no-candidate={NoCandidates} errors=[{string.Join(" ", Errors.Select(e => e.Key + "x" + e.Value))}]";
}

internal enum LatchState
{
    Unlocked,          // junction present, no id-folder deny, no deny record
    Locked,            // junction absent, id-folder deny present
    PartialVisible,    // junction present + deny record: lock cut off during per-file denies, or unlock cut off before the junction... (see Probe)
    PartialHidden,     // junction absent, no id-folder deny: lock cut off before its last step, or unlock cut off after its first
    Inconsistent,      // junction present AND id-folder deny (no step order produces this)
    Conflict,          // something that is not our junction sits at the old path
}

/// <summary>
/// PROTOTYPE of "option 1": junction swap + targeted shortcut deny. Not product code.
///
/// Lock:   1 scan shortcut sources -> targets inside the real folder (by tracker object ID and by path)
///         2 append the targets (file ID + volume serial) to the deny record (write-ahead, flushed)
///         3 explicit NON-inherited Deny Everyone on each recorded target (file: ReadData|Execute, folder: ReadData)
///         4 remove the junction (the link only)
///         5 deny ReadData on the id folder itself
/// Unlock: 1 remove the id-folder deny  2 remove every recorded per-file deny (opened by file ID)
///         3 delete the record  4 recreate the junction
/// Every step checks before writing, so re-running Lock or Unlock from any cut-off point finishes the job.
/// All ACL writes are one object each (SetFileSecurity / NtSetSecurityObject on a handle): nothing walks a tree.
/// </summary>
internal static class Latch1
{
    public const string StoreName = ".latch-store";
    public const int FileMask = 0x21; // ReadData | ExecuteFile
    public const int DirMask = 0x1;   // ReadData (List folder)

    /// <summary>Test hook: SL_EXIT_AT=lock:scan|lock:record|lock:deny:N|lock:junction|unlock:iddeny|unlock:deny:N|unlock:record</summary>
    private static void ExitAt(string point)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("SL_EXIT_AT"), point, StringComparison.OrdinalIgnoreCase))
        {
            Console.Out.Flush();
            Environment.Exit(99);
        }
    }

    public static string StoreOf(string folder) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, StoreName);

    public static Latched Adopt(string folder)
    {
        folder = Path.GetFullPath(folder);
        Guard.ThrowIfForbidden(folder);
        var store = StoreOf(folder);
        if (!Directory.Exists(store))
        {
            var di = Directory.CreateDirectory(store);
            di.Attributes |= FileAttributes.Hidden | FileAttributes.System;
            Native.SetDeny(store, DirMask, add: true);
        }

        var real = Path.Combine(store, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.Move(folder, real); // same volume: a rename; fails if anything inside is open
        }
        catch (IOException e)
        {
            throw new IOException($"Adopt failed: cannot rename {folder} (something inside is open?) HResult=0x{e.HResult:X8}: {e.Message}", e);
        }

        Native.CreateJunction(folder, real);
        return new Latched(folder, real);
    }

    /// <summary>Undo adoption (bench cleanup): fully unlock, remove the junction, move the data back.</summary>
    public static void Release(Latched l)
    {
        Unlock(l);
        if (Native.JunctionTarget(l.Folder) is { } t && SamePath(t, l.Real))
        {
            Native.RemoveDirectoryOrThrow(l.Folder);
        }

        Directory.Move(l.Real, l.Folder);
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // ---------------- State: from disk only ----------------

    public static (bool junction, bool conflict, bool idDeny, int recorded) Probe(Latched l)
    {
        var junction = false;
        var conflict = false;
        if (Directory.Exists(l.Folder) || File.Exists(l.Folder))
        {
            var t = Native.JunctionTarget(l.Folder);
            junction = t is not null && SamePath(t, l.Real);
            conflict = !junction;
        }

        var idDeny = Native.HasDeny(Native.GetDacl(l.Real), DirMask);
        var recorded = File.Exists(l.RecordPath) ? LoadRecord(l).Count : 0;
        return (junction, conflict, idDeny, recorded);
    }

    public static LatchState GetState(Latched l)
    {
        var (j, conflict, d, r) = Probe(l);
        if (conflict)
        {
            return LatchState.Conflict;
        }

        return (j, d) switch
        {
            (true, true) => LatchState.Inconsistent,
            (false, true) => LatchState.Locked,
            (false, false) => LatchState.PartialHidden,
            (true, false) => r > 0 ? LatchState.PartialVisible : LatchState.Unlocked,
        };
    }

    // ---------------- Scan ----------------

    /// <summary>Shortcut targets inside the real folder, from explicit source files/directories.</summary>
    public static List<Target> Scan(Latched l, IEnumerable<string> sources, string scratch, ScanStats stats, bool recursive = false)
    {
        using var hint = Native.Open(l.Real, Native.FILE_READ_ATTRIBUTES);
        var realFinal = Native.FinalPath(hint).TrimEnd('\\');
        var serial = Native.GetFileId(hint).Serial;
        var realRoot = Path.GetPathRoot(realFinal)!;
        var found = new Dictionary<FileId, Target>();

        foreach (var src in sources)
        {
            if (Guard.IsForbidden(src))
            {
                stats.SkippedForbidden++;
                continue;
            }

            IEnumerable<string> files = Directory.Exists(src)
                ? Directory.EnumerateFiles(src, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                : File.Exists(src) ? [src] : [];
            foreach (var f in files)
            {
                List<LinkData> links;
                try
                {
                    if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var b = new byte[fs.Length];
                        fs.ReadExactly(b);
                        links = LinkParser.Parse(b) is { } one ? [one] : [];
                    }
                    else if (f.EndsWith(".automaticDestinations-ms", StringComparison.OrdinalIgnoreCase))
                    {
                        links = JumpLists.ReadAutomatic(f, scratch, out _).Select(b => LinkParser.Parse(b)).OfType<LinkData>().ToList();
                    }
                    else if (f.EndsWith(".customDestinations-ms", StringComparison.OrdinalIgnoreCase))
                    {
                        links = JumpLists.ReadCustom(f);
                    }
                    else
                    {
                        continue;
                    }
                }
                catch (Exception e)
                {
                    stats.Err("read:" + e.GetType().Name);
                    continue;
                }

                stats.SourceFiles++;
                foreach (var link in links)
                {
                    stats.Links++;
                    var any = false;

                    // (a) Link tracking: the target's NTFS object ID (current droid, then birth droid). Opened on OUR volume only.
                    foreach (var oid in new[] { link.DroidObject, link.BirthObject }.Distinct())
                    {
                        if (oid is not { } g || g == Guid.Empty)
                        {
                            continue;
                        }

                        any = true;
                        try
                        {
                            using var h = Native.OpenByObjectId(hint, g, Native.FILE_READ_ATTRIBUTES);
                            if (Add(h, "objid", f))
                            {
                                stats.ObjIdHits++;
                            }
                        }
                        catch (Win32Exception e)
                        {
                            stats.Err("objid:" + e.NativeErrorCode);
                        }
                    }

                    // (b) Paths: the old junction path maps to the real folder; other paths on our volume are opened to normalise.
                    foreach (var p in link.Paths().Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        any = true;
                        var mapped = MapOldPath(l, p);
                        if (Guard.IsForbidden(mapped) || link.IsNetwork)
                        {
                            stats.SkippedForbidden++;
                            continue;
                        }

                        if (!string.Equals(Path.GetPathRoot(mapped), realRoot, StringComparison.OrdinalIgnoreCase))
                        {
                            stats.Outside++; // another volume: cannot be inside our folder (except via junctions; not followed)
                            continue;
                        }

                        try
                        {
                            using var h = Native.Open(mapped, Native.FILE_READ_ATTRIBUTES);
                            if (Add(h, "path", f))
                            {
                                stats.PathHits++;
                            }
                        }
                        catch (Win32Exception e)
                        {
                            stats.Err("path:" + e.NativeErrorCode);
                        }
                    }

                    if (!any)
                    {
                        stats.NoCandidates++;
                    }
                }
            }
        }

        return [.. found.Values];

        bool Add(Microsoft.Win32.SafeHandles.SafeFileHandle h, string via, string source)
        {
            var fp = Native.FinalPath(h);
            if (!fp.StartsWith(realFinal + "\\", StringComparison.OrdinalIgnoreCase))
            {
                stats.Outside++; // includes the real folder itself (covered by the id-folder deny)
                return false;
            }

            var id = Native.GetFileId(h);
            if (id.Serial != serial)
            {
                stats.Outside++;
                return false;
            }

            if (found.ContainsKey(id))
            {
                return false;
            }

            found[id] = new Target(id, Native.IsDirectory(h), fp, via, source);
            return true;
        }
    }

    public static string MapOldPath(Latched l, string p)
    {
        var folder = l.Folder.TrimEnd('\\');
        if (p.Equals(folder, StringComparison.OrdinalIgnoreCase))
        {
            return l.Real;
        }

        return p.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) ? l.Real + p[folder.Length..] : p;
    }

    // ---------------- Record ----------------

    public static List<(FileId id, bool dir, string path)> LoadRecord(Latched l)
    {
        var list = new List<(FileId, bool, string)>();
        if (!File.Exists(l.RecordPath))
        {
            return list;
        }

        foreach (var line in File.ReadAllLines(l.RecordPath, Encoding.UTF8))
        {
            var parts = line.Split(' ', 3);
            if (parts.Length == 3)
            {
                list.Add((FileId.Parse(parts[0]), parts[1] == "D", parts[2]));
            }
        }

        return list;
    }

    // ---------------- Lock / Unlock ----------------

    public sealed class Report
    {
        public int Targets, NewRecorded, DeniesWritten, AlreadyDenied, Missing, JunctionRemoved, IdDenyWritten, JunctionCreated;
        public Dictionary<string, int> Errors { get; } = [];
        public ScanStats Scan { get; } = new();

        public override string ToString() =>
            $"targets={Targets} new-recorded={NewRecorded} ace-writes={DeniesWritten} already={AlreadyDenied} missing={Missing} " +
            $"junction-removed={JunctionRemoved} id-deny={IdDenyWritten} junction-created={JunctionCreated}" +
            (Errors.Count > 0 ? " errors=[" + string.Join(" ", Errors.Select(e => e.Key + "x" + e.Value)) + "]" : "");
    }

    /// <summary>Runs a named step. The bench passes a timer; the CLI passes a plain runner.</summary>
    public delegate void StepRunner(string name, Action body);

    public static Report Lock(Latched l, IReadOnlyList<string> sources, string scratch, StepRunner? step = null)
    {
        step ??= (_, a) => a();
        var r = new Report();
        var (_, conflict, _, _) = Probe(l);
        if (conflict)
        {
            throw new InvalidOperationException("Something other than our junction is at " + l.Folder);
        }

        List<Target> targets = [];
        step("scan", () => targets = Scan(l, sources, scratch, r.Scan));
        r.Targets = targets.Count;
        ExitAt("lock:scan");

        step("record", () =>
        {
            var known = LoadRecord(l).Select(x => x.id).ToHashSet();
            var add = targets.Where(t => !known.Contains(t.Id)).ToList();
            r.NewRecorded = add.Count;
            if (add.Count > 0)
            {
                using var fs = new FileStream(l.RecordPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                using (var w = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    foreach (var t in add)
                    {
                        w.WriteLine($"{t.Id} {(t.IsDir ? "D" : "F")} {t.Path}");
                    }

                    w.Flush();
                    fs.Flush(flushToDisk: true);
                }
            }
        });
        ExitAt("lock:record");

        step("deny", () =>
        {
            using var hint = Native.Open(l.Real, Native.FILE_READ_ATTRIBUTES);
            foreach (var (id, dir, _) in LoadRecord(l))
            {
                try
                {
                    using var h = Native.OpenByFileId(hint, id, Native.READ_CONTROL | Native.WRITE_DAC);
                    if (Native.SetDeny(h, dir ? DirMask : FileMask, add: true))
                    {
                        r.DeniesWritten++;
                        ExitAt("lock:deny:" + r.DeniesWritten);
                    }
                    else
                    {
                        r.AlreadyDenied++;
                    }
                }
                catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3 or 0x3EE)
                {
                    r.Missing++; // deleted since it was recorded
                }
                catch (Win32Exception e)
                {
                    r.Errors["deny:" + e.NativeErrorCode] = r.Errors.GetValueOrDefault("deny:" + e.NativeErrorCode) + 1;
                }
            }
        });

        step("junction", () =>
        {
            if (Native.JunctionTarget(l.Folder) is { } t && SamePath(t, l.Real))
            {
                Native.RemoveDirectoryOrThrow(l.Folder); // the link only
                r.JunctionRemoved = 1;
            }
        });
        ExitAt("lock:junction");

        step("iddeny", () => r.IdDenyWritten = Native.SetDeny(l.Real, DirMask, add: true) ? 1 : 0);
        return r;
    }

    public static Report Unlock(Latched l, StepRunner? step = null)
    {
        step ??= (_, a) => a();
        var r = new Report();
        var (_, conflict, _, _) = Probe(l);
        if (conflict)
        {
            throw new InvalidOperationException("Something other than our junction is at " + l.Folder);
        }

        step("iddeny", () => r.IdDenyWritten = Native.SetDeny(l.Real, DirMask, add: false) ? 1 : 0);
        ExitAt("unlock:iddeny");

        step("deny", () =>
        {
            using var hint = Native.Open(l.Real, Native.FILE_READ_ATTRIBUTES);
            foreach (var (id, dir, _) in LoadRecord(l))
            {
                r.Targets++;
                try
                {
                    using var h = Native.OpenByFileId(hint, id, Native.READ_CONTROL | Native.WRITE_DAC);
                    if (Native.SetDeny(h, dir ? DirMask : FileMask, add: false))
                    {
                        r.DeniesWritten++;
                        ExitAt("unlock:deny:" + r.DeniesWritten);
                    }
                    else
                    {
                        r.AlreadyDenied++;
                    }
                }
                catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3 or 0x3EE)
                {
                    r.Missing++;
                }
                catch (Win32Exception e)
                {
                    r.Errors["undeny:" + e.NativeErrorCode] = r.Errors.GetValueOrDefault("undeny:" + e.NativeErrorCode) + 1;
                }
            }
        });

        step("record", () =>
        {
            if (r.Errors.Count == 0 && File.Exists(l.RecordPath))
            {
                File.Delete(l.RecordPath); // keep it if any deny could not be removed, so a retry finds it
            }
        });
        ExitAt("unlock:record");

        step("junction", () =>
        {
            if (!Directory.Exists(l.Folder))
            {
                Native.CreateJunction(l.Folder, l.Real);
                r.JunctionCreated = 1;
            }
        });
        return r;
    }
}
