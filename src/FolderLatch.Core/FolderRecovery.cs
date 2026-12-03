using System.ComponentModel;
using System.Security.Principal;

namespace FolderLatch.Core;

/// <summary>
/// "Recover folders", the part that runs WITHOUT elevation (docs/DESIGN.md, Reinstalling Windows; docs/LOCK-V2-DESIGN.md,
/// implementation notes 2026-12-03). A settings entry whose store id can't be read on this Windows account (DPAPI lost
/// after a reinstall or from another account; id missing or damaged) reads <see cref="LatchState.NeedsRecovery"/>. Recovery:
/// <list type="number">
/// <item><see cref="Analyze"/>: for each store in the parent of such an entry, list the <c>&lt;id&gt;.origin</c> files
/// (the store's deny is lifted for the listing and put back at once; only possible when this user owns the store), and
/// match each entry to the ONE origin that names exactly its path (<see cref="RecoveryPaths"/>). The store, the id folder
/// and every target in the record must belong to this user (its SID or an enabled group of its token, see
/// <see cref="Ownership.CurrentOwners"/>); otherwise the entry needs the elevated helper
/// (<see cref="OwnershipRepair"/>) first.</item>
/// <item><see cref="Apply"/>: protect the matched ids again with DPAPI for this user and save the settings once. Status,
/// code, shortcut, auto-lock and every other option stay as they are; the state (Locked, Unlocked, ...) is whatever
/// <see cref="FolderMigration.GetState"/> then reads from the disk.</item>
/// </list>
/// Never moves, deletes or reads the user's files; never changes an ACL except the store's own deny for the listing.
/// Not thread-safe: run it on the thread that owns the settings (the app's latch worker).
/// </summary>
public static class FolderRecovery
{
    /// <summary>
    /// True if the entry is set up for lock v2 (Adopted, Migrating, or Pending after the rename) and its store id can't be
    /// read on this Windows account.
    /// </summary>
    public static bool NeedsRecovery(FolderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.EffectiveStatus == FolderStatus.NotAdopted || RecoveryPaths.Normalize(entry.Path) is null
            || entry.GetStoreId() is not null)
        {
            return false;
        }

        // Pending with the folder still at its path: the adoption simply starts over (FolderMigration.Convert).
        return entry.EffectiveStatus != FolderStatus.Pending || !IsPlainDirectory(entry.Path);
    }

    /// <summary>Finds the ids of every entry that needs recovery. Writes nothing but the store's own deny (lifted, put back).</summary>
    public static RecoveryPlan Analyze(LatchSettings settings) => Analyze(settings, Ownership.CurrentOwners);

    /// <param name="owners">The SIDs whose ownership this process can use (<see cref="Ownership.CurrentOwners"/>).</param>
    internal static RecoveryPlan Analyze(LatchSettings settings, IReadOnlySet<SecurityIdentifier> owners)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(owners);
        var matches = new List<RecoveryMatch>();
        var needOwnership = new List<string>();
        var unmatched = new List<string>();
        var todo = settings.Folders.Where(NeedsRecovery).ToList();
        foreach (var group in todo.GroupBy(e => RecoveryPaths.StoreFor(e.Path)!, StringComparer.OrdinalIgnoreCase))
        {
            var entries = group.ToList();
            using var gate = StoreGate.TryEnter(entries.Select(e => e.Path), EntryLatch.UnlockWait);
            if (gate is null)
            {
                unmatched.AddRange(entries.Select(e => e.Path)); // busy: try again
                continue;
            }

            AnalyzeStore(group.Key, entries, owners, matches, needOwnership, unmatched);
        }

        // Two entries can't claim the same id (paths are unique), but never let one id serve two folders.
        foreach (var twice in matches.GroupBy(m => m.Id).Where(g => g.Count() > 1).SelectMany(g => g).ToList())
        {
            matches.Remove(twice);
            unmatched.Add(twice.Path);
        }

        return new RecoveryPlan(matches, needOwnership, unmatched);
    }

    /// <summary>
    /// Protects the ids of <paramref name="plan"/>'s matches again for this user (DPAPI) and saves the settings ONCE (not at
    /// all if nothing changed). Entries that no longer need recovery are left alone. If the save fails, the entries are
    /// put back as they were and the exception is thrown.
    /// </summary>
    public static RecoveryResult Apply(LatchSettings settings, RecoveryPlan plan, SettingsStoreV3 store)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(store);
        var changed = new List<(FolderEntry Entry, string? OldId)>();
        foreach (var match in plan.Matches)
        {
            var entry = settings.Folders.FirstOrDefault(f => RecoveryPaths.IsSameFolder(f.Path, match.Path));
            if (entry is null || !NeedsRecovery(entry) || !AdoptedFolder.IsValidId(match.Id))
            {
                continue;
            }

            changed.Add((entry, entry.Id));
            entry.SetStoreId(match.Id);
        }

        if (changed.Count > 0)
        {
            try
            {
                store.Save(settings);
            }
            catch
            {
                foreach (var (entry, oldId) in changed)
                {
                    entry.Id = oldId;
                }

                throw;
            }
        }

        return new RecoveryResult(changed.Count, settings.Folders.Count(NeedsRecovery));
    }

    private static void AnalyzeStore(string store, List<FolderEntry> entries, IReadOnlySet<SecurityIdentifier> owners, List<RecoveryMatch> matches,
        List<string> needOwnership, List<string> unmatched)
    {
        var paths = entries.Select(e => e.Path).ToList();
        if (!IsPlainDirectory(store))
        {
            unmatched.AddRange(paths); // no store (or a link): nothing to find
            return;
        }

        Dictionary<string, List<string>> origins;
        try
        {
            if (!owners.Contains(Ownership.GetOwner(store)))
            {
                needOwnership.AddRange(paths);
                return;
            }

            origins = ReadOrigins(store);
        }
        catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
        {
            needOwnership.AddRange(paths); // can't read the owner, lift the deny or list: the helper can
            return;
        }
        catch (IOException)
        {
            unmatched.AddRange(paths); // an origin file that can't be read: a duplicate can't be ruled out
            return;
        }

        foreach (var entry in entries)
        {
            try
            {
                if (!origins.TryGetValue(RecoveryPaths.Normalize(entry.Path)!, out var ids) || ids.Count != 1)
                {
                    unmatched.Add(entry.Path); // none, or several origins name this path: never guess
                    continue;
                }

                var folder = new AdoptedFolder(entry.Path, ids[0]);
                if (!IsPlainDirectory(folder.IdFolder) || !OldPathFits(folder))
                {
                    unmatched.Add(entry.Path);
                    continue;
                }

                if (OwnedBy(folder, owners))
                {
                    matches.Add(new RecoveryMatch(entry.Path, folder.Id));
                }
                else
                {
                    needOwnership.Add(entry.Path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
            {
                unmatched.Add(entry.Path);
            }
        }
    }

    /// <summary>
    /// Every origin file in the store: normalized old path → ids that name it. The store's deny is lifted for the listing
    /// only and always put back (the store must stay unlistable). An origin that can't be read makes the whole store
    /// unusable (<see cref="IOException"/>), because it could name the same path as another one.
    /// </summary>
    internal static Dictionary<string, List<string>> ReadOrigins(string store) =>
        ReadOrigins(store, ListOriginNames(store), (file, max) => Ownership.ReadSmallFile(file, max));

    /// <summary>Shared by the helper: the origin files among <paramref name="names"/>, read with <paramref name="read"/>.</summary>
    internal static Dictionary<string, List<string>> ReadOrigins(string store, IEnumerable<string> names, Func<string, int, byte[]> read)
    {
        var origins = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (!RecoveryPaths.IsOriginFileName(name, out var id))
            {
                continue;
            }

            byte[] bytes;
            try
            {
                bytes = read(Path.Combine(store, name), RecoveryPaths.MaxOriginBytes);
            }
            catch (Exception ex) when (ex is Win32Exception or UnauthorizedAccessException)
            {
                throw new IOException("An origin file in FolderLatch's storage can't be read.", ex);
            }

            if (RecoveryPaths.ParseOrigin(bytes) is not { } origin)
            {
                continue; // damaged: names no folder
            }

            var key = RecoveryPaths.Normalize(origin)!;
            if (!origins.TryGetValue(key, out var ids))
            {
                origins[key] = ids = [];
            }

            if (!ids.Contains(id))
            {
                ids.Add(id);
            }
        }

        return origins;
    }

    /// <summary>The file names in the store (the deny lifted for the listing, put back at once). Needs WRITE_DAC (owner).</summary>
    private static List<string> ListOriginNames(string store)
    {
        DenyAce.Set(store, DenyAce.FolderMask, add: false);
        try
        {
            return Directory.EnumerateFiles(store, "*.origin", ListOptions).Select(f => Path.GetFileName(f)).ToList();
        }
        finally
        {
            DenyAce.Set(store, DenyAce.FolderMask, add: true);
        }
    }

    internal static readonly EnumerationOptions ListOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        MatchCasing = MatchCasing.CaseInsensitive,
    };

    /// <summary>Nothing at the old path, our junction, or something that <see cref="JunctionLatch.GetState"/> reports itself; not a link to elsewhere.</summary>
    private static bool OldPathFits(AdoptedFolder folder)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(folder.Path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }

        return !attributes.HasFlag(FileAttributes.ReparsePoint) || Junction.PointsTo(folder.Path, folder.IdFolder);
    }

    /// <summary>True if one of <paramref name="owners"/> owns the id folder and every recorded target that is still inside it.</summary>
    private static bool OwnedBy(AdoptedFolder folder, IReadOnlySet<SecurityIdentifier> owners)
    {
        using var hint = Ownership.OpenNoFollow(folder.IdFolder, writeOwner: false);
        if (!owners.Contains(Ownership.GetOwner(hint)))
        {
            return false;
        }

        var targets = DenyRecord.Read(folder.RecordPath)?.Targets ?? [];
        if (targets.Count == 0)
        {
            return true;
        }

        var root = FileIds.GetFinalPath(hint);
        foreach (var target in targets)
        {
            try
            {
                using var handle = Ownership.OpenByIdNoFollow(hint, target.FileId, writeOwner: false);
                if (JunctionLatch.IsInside(FileIds.GetFinalPath(handle), root) && !owners.Contains(Ownership.GetOwner(handle)))
                {
                    return false;
                }
            }
            catch (Win32Exception ex) when (FileIds.IsNotFound(ex))
            {
                // deleted since it was recorded: nothing to own
            }
            catch (Win32Exception)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A real folder (not a junction or symbolic link), read without following links.</summary>
    internal static bool IsPlainDirectory(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
