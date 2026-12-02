using System.Diagnostics;

namespace ShortcutLatch;

internal sealed record SetEntry(string Name, Latched L);

/// <summary>
/// PROTOTYPE: "lock all" for several adopted folders, possibly on different volumes and sharing a store:
/// ONE scan of the shortcut sources (object IDs looked up on every involved volume), then the per-folder lock steps.
/// A folder whose drive/folder is missing (or that is on G: / a network path) is skipped without stopping the others.
/// </summary>
internal static class LatchSet
{
    public sealed class SetReport
    {
        public readonly List<(SetEntry e, string reason)> Skipped = [];
        public readonly Dictionary<string, Latch1.Report> PerFolder = [];
        public readonly Dictionary<string, string> Failed = [];
        public ScanStats Scan { get; } = new();
        public double PrepareMs, ScanMs, LockMs, TotalMs;
        public int Targets;
        public Dictionary<Latched, List<Target>> Found = [];

        public override string ToString() =>
            $"folders={PerFolder.Count} skipped={Skipped.Count} failed={Failed.Count} targets={Targets} | scan: {Scan}";
    }

    /// <summary>Which entries can be worked on. Nothing on G: or a network path is ever opened (checked by string first).</summary>
    public static (List<SetEntry> ok, List<(SetEntry e, string reason)> skipped) Prepare(IEnumerable<SetEntry> all)
    {
        List<SetEntry> ok = [];
        List<(SetEntry, string)> skipped = [];
        foreach (var e in all)
        {
            if (Guard.IsForbidden(e.L.Folder) || Guard.IsForbidden(e.L.Real))
            {
                skipped.Add((e, "forbidden (drive G: or network path), not opened"));
                continue;
            }

            try
            {
                if (!Directory.Exists(e.L.Real))
                {
                    skipped.Add((e, "missing: the real folder / its drive is not there"));
                    continue;
                }

                Volumes.GuidPath(e.L.Real);
                var (_, conflict, _, _) = Latch1.Probe(e.L);
                if (conflict)
                {
                    skipped.Add((e, "something that is not our junction is at the old path"));
                    continue;
                }

                ok.Add(e);
            }
            catch (Exception ex)
            {
                skipped.Add((e, "error: " + ex.GetType().Name + " " + ex.Message));
            }
        }

        return (ok, skipped);
    }

    public static SetReport LockAll(IReadOnlyList<SetEntry> all, IReadOnlyList<string> sources, string scratch, bool singleVolumeLookup = false)
    {
        var rep = new SetReport();
        var total = Stopwatch.StartNew();
        var sw = Stopwatch.StartNew();
        var (ok, skipped) = Prepare(all);
        rep.Skipped.AddRange(skipped);
        rep.PrepareMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        rep.Found = ok.Count == 0
            ? []
            : Latch1.ScanMulti(ok.Select(e => e.L).ToList(), sources, scratch, rep.Scan, singleVolumeLookup: singleVolumeLookup);
        rep.ScanMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        foreach (var e in ok)
        {
            var r = new Latch1.Report();
            try
            {
                Latch1.LockTargets(e.L, rep.Found[e.L], r, (_, a) => a());
                rep.PerFolder[e.Name] = r;
                rep.Targets += r.Targets;
            }
            catch (Exception ex)
            {
                rep.Failed[e.Name] = ex.GetType().Name + " " + ex.Message;
            }
        }

        rep.LockMs = sw.Elapsed.TotalMilliseconds;
        rep.TotalMs = total.Elapsed.TotalMilliseconds;
        return rep;
    }

    public static SetReport UnlockAll(IReadOnlyList<SetEntry> all)
    {
        var rep = new SetReport();
        var total = Stopwatch.StartNew();
        var (ok, skipped) = Prepare(all);
        rep.Skipped.AddRange(skipped);
        foreach (var e in ok)
        {
            try
            {
                var r = Latch1.Unlock(e.L);
                rep.PerFolder[e.Name] = r;
                rep.Targets += r.Targets;
            }
            catch (Exception ex)
            {
                rep.Failed[e.Name] = ex.GetType().Name + " " + ex.Message;
            }
        }

        rep.TotalMs = total.Elapsed.TotalMilliseconds;
        return rep;
    }
}
