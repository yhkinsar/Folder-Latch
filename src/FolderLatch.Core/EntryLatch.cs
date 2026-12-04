using System.ComponentModel;

namespace FolderLatch.Core;

/// <summary>
/// Lock, unlock and state for settings entries of any status (v2 adopted folders and v0.1–v1.0 entries not converted
/// yet), WITHOUT writing settings. Safe to call from several threads and processes for different folders: every call
/// that writes enters the <see cref="StoreGate"/> of the folders it touches. Used by the app's latch worker, the
/// sign-out/shutdown lock (SystemEvents thread) and <c>--lock</c> (second process).
/// </summary>
public static class EntryLatch
{
    /// <summary>How long a lock waits for another operation on the same store before it goes ahead anyway (lock wins).</summary>
    public static readonly TimeSpan LockWait = TimeSpan.FromSeconds(5);

    /// <summary>How long an unlock or release waits for another operation on the same store before it gives up.</summary>
    public static readonly TimeSpan UnlockWait = TimeSpan.FromSeconds(10);

    /// <summary>Shown when another operation holds the folder's store for too long.</summary>
    public const string BusyMessage = "FolderLatch is busy with this folder. Try again in a moment.";

    /// <summary><see cref="FolderMigration.GetState"/>; an error while reading counts as <see cref="LatchState.Missing"/>.</summary>
    public static LatchState GetState(FolderEntry entry)
    {
        try
        {
            return FolderMigration.GetState(entry);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return LatchState.Missing;
        }
    }

    /// <summary>
    /// What the UI shows AFTER the code for a state (docs/LOCK-V2-DESIGN.md section 3): <see cref="LatchState.NeedsRepair"/>
    /// reads as Unlocked while something is at the old path (our junction) and as Locked while the folder is hidden; every
    /// other state is shown as it is (Conflict, NotAdopted and NeedsRecovery as "needs attention").
    /// </summary>
    public static LatchState ToDisplay(LatchState state, string path) =>
        state == LatchState.NeedsRepair ? (PathExists(path) ? LatchState.Unlocked : LatchState.Locked) : state;

    /// <summary>
    /// What the UI shows BEFORE the code (tray icon, tooltip, menu, balloons, the status window's start screen): only
    /// Unlocked, Locked or Missing. Unlocked if the folder's data is reachable at its path (our junction, a folder put back
    /// by hand, a NeedsRepair or NeedsRecovery folder with its junction there); Locked otherwise (also a Conflict: the item at
    /// the path is not the folder). Missing (drive not there) stays Missing. Details and fixes show after the code
    /// (<see cref="ToDisplay"/>).
    /// </summary>
    public static LatchState ToPublic(LatchState state, string path) => state switch
    {
        LatchState.Unlocked or LatchState.Locked or LatchState.Missing => state,
        LatchState.NotAdopted => LatchState.Unlocked,
        LatchState.Conflict => LatchState.Locked,
        LatchState.NeedsRecovery => FolderMigration.IsStoreJunction(path) ? LatchState.Unlocked : LatchState.Locked,
        _ => ToDisplay(state, path),
    };

    /// <summary>
    /// The state of several folders in one (tray icon, start screen): Unlocked if any is unlocked; else "needs attention"
    /// (reported as <see cref="LatchState.Conflict"/>) if any needs it; else Locked if any is locked; else Missing. With
    /// <see cref="ToPublic"/> states it is only ever Unlocked, Locked or Missing.
    /// </summary>
    public static LatchState Combine(IEnumerable<LatchState> states)
    {
        ArgumentNullException.ThrowIfNull(states);
        var list = states.ToList();
        if (list.Contains(LatchState.Unlocked))
        {
            return LatchState.Unlocked;
        }

        if (list.Any(NeedsAttention))
        {
            return LatchState.Conflict;
        }

        return list.Contains(LatchState.Locked) ? LatchState.Locked : LatchState.Missing;
    }

    /// <summary>
    /// True if Lock all has something to do (its tray item and button are enabled): the combined display state is not
    /// Locked or Missing, or some folder's raw state is <see cref="LatchState.NeedsRepair"/> although it shows as Locked
    /// (independent review L11: e.g. hidden, but a cut-off lock left its targets without their deny). Before the code
    /// the caller passes the combined <see cref="ToPublic"/> state and false: enabled exactly when a folder shows Unlocked.
    /// </summary>
    public static bool CanLockAll(LatchState overallDisplayState, bool anyNeedsRepair) =>
        anyNeedsRepair || overallDisplayState is not (LatchState.Locked or LatchState.Missing);

    /// <summary>
    /// Lock all failures that may be reported BEFORE the code ("Could not lock N folder(s)"): only folders that still show
    /// Unlocked (<see cref="ToPublic"/>). A folder that shows Locked (e.g. a Conflict whose data is locked, or a lock whose
    /// shortcut scan failed) is not counted; its details show in the folder list after the code.
    /// </summary>
    public static int CountVisibleFailures(IEnumerable<LockResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return results.Count(r => r.Error is not null && ToPublic(r.State, r.Path) == LatchState.Unlocked);
    }

    /// <summary>
    /// True for a NotAdopted or Pending entry whose folder is still (or again) a real folder at its path and not in the
    /// store: no id folder, or an EMPTY one (an empty folder whose adoption was cut off). The app adopts it (again) with
    /// <see cref="FolderMigration.Convert(LatchSettings, FolderEntry, SettingsStoreV3)"/> before locking or unlocking it.
    /// </summary>
    public static bool NeedsAdoption(FolderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.EffectiveStatus is not (FolderStatus.NotAdopted or FolderStatus.Pending))
        {
            return false;
        }

        try
        {
            return FolderMigration.ResolveFolder(entry) is not { } folder || !Directory.Exists(folder.IdFolder)
                   || JunctionLatch.GetState(folder) == LatchState.NotAdopted;
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Row note (after the code only; nothing is shown before it) for a folder whose conversion to the 2.0 lock failed.
    /// It stays locked the old way, or as it is, and the next start tries again.
    /// </summary>
    public static string NotUpdatedNote(string error) =>
        $"Not updated to the new lock yet (FolderLatch tries again at the next start): {error}";

    /// <summary>
    /// Row note (after the code only) for a folder whose one-time conversion (migration M2) did not finish. It stays
    /// locked; the next start tries again.
    /// </summary>
    public static string UpdateNotFinishedNote(string error) =>
        $"Updating this folder did not finish; it stays locked and FolderLatch tries again at the next start: {error}";

    /// <summary>
    /// The app's silent repair (toward Locked only, once per folder until its state changes; the caller keeps that count):
    /// a NeedsRepair folder, or a Conflict whose data is not fully locked (<see cref="NeedsHiding"/>; the path is never
    /// touched). Never while the folder is being converted (Migrating) or when its last scan was incomplete (no loop).
    /// </summary>
    public static bool NeedsSilentRepair(FolderEntry entry, LatchState raw)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return raw is LatchState.NeedsRepair or LatchState.Conflict && entry.EffectiveStatus != FolderStatus.Migrating
               && !IsScanIncomplete(entry) && (raw == LatchState.NeedsRepair || NeedsHiding(entry));
    }

    /// <summary>A Conflict entry whose data is not fully locked (<see cref="JunctionLatch.NeedsHiding"/>): the app repairs it silently.</summary>
    public static bool NeedsHiding(FolderEntry entry)
    {
        try
        {
            return entry.EffectiveStatus != FolderStatus.Migrating && FolderMigration.ResolveFolder(entry) is { } folder
                                                                    && JunctionLatch.NeedsHiding(folder);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    /// <summary>True if an EMPTY real folder is at the path of this entry's adopted folder (a Conflict the owner can simply delete).</summary>
    public static bool IsEmptyFolderAtPath(FolderEntry entry)
    {
        try
        {
            return FolderMigration.ResolveFolder(entry) is { } folder && JunctionLatch.IsEmptyFolderAtPath(folder);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    /// <summary>True for the states the UI shows as "needs attention" (after the code only).</summary>
    public static bool NeedsAttention(LatchState displayState) =>
        displayState is LatchState.Conflict or LatchState.NotAdopted or LatchState.NeedsRepair or LatchState.NeedsRecovery;

    /// <summary>
    /// True if the folder's last lock could not read every shortcut source (<c>scan incomplete &lt;n&gt;</c> in the record).
    /// Such a folder reads NeedsRepair but is hidden; it is rescanned at the next lock, never repaired in a loop.
    /// </summary>
    public static bool IsScanIncomplete(FolderEntry entry)
    {
        try
        {
            return FolderMigration.ResolveFolder(entry) is { } folder && DenyRecord.Read(folder.RecordPath)?.ScanIncomplete is not null;
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Locks every entry: v2 folders hide first, then one shortcut scan for all of them (<see cref="JunctionLatch.LockAll"/>);
    /// then entries still at their path (not converted yet) get the v0.1–v1.0 lock (<see cref="Latch.Lock"/>; slow for big
    /// folders, but fails closed), so a slow old lock never delays hiding the v2 folders. <see cref="FolderStatus.Migrating"/> entries are skipped (hidden while M2 runs; locking
    /// them would put the id deny back in the middle of the walk). Locked folders cost a state read. Never writes settings.
    /// One failure never stops the others. Error texts never name a folder.
    /// </summary>
    public static IReadOnlyList<LockResult> LockEntries(IReadOnlyList<FolderEntry> entries, IShortcutScanner scanner,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(scanner);
        var usable = entries.Where(e => !string.IsNullOrWhiteSpace(e.Path) && Path.IsPathFullyQualified(e.Path)).ToList();
        using var gate = StoreGate.EnterOrProceed(usable.Select(e => e.Path), LockWait);

        var results = new List<LockResult>();
        var v2 = new List<AdoptedFolder>();
        var old = new List<string>();
        foreach (var entry in usable)
        {
            if (entry.EffectiveStatus == FolderStatus.Migrating)
            {
                results.Add(new LockResult(entry.Path, GetState(entry), null));
                continue;
            }

            var folder = SafeResolve(entry);
            if (folder is not null && SafeDirectoryExists(folder.IdFolder))
            {
                v2.Add(folder);
                continue;
            }

            // Not moved into the store yet (v1 entry, or an adoption cut off before the rename): the old lock. An adopted
            // entry whose storage is not there (drive missing, or the id can't be read while hidden) is left alone; one put
            // back by hand (NotAdopted) is reported as not locked: only the app can set it up again (it writes settings).
            if (entry.EffectiveStatus is FolderStatus.NotAdopted or FolderStatus.Pending)
            {
                old.Add(entry.Path); // after the v2 folders: the old lock walks the whole tree (minutes for a big folder)
                continue;
            }

            var state = GetState(entry);
            results.Add(new LockResult(entry.Path, state, state == LatchState.NotAdopted ? JunctionLatch.NotAdoptedMessage : null));
        }

        if (v2.Count > 0)
        {
            results.AddRange(JunctionLatch.LockAll(v2, scanner, cancellationToken));
        }

        results.AddRange(old.Select(LockOld));

        // In the order of the entries.
        return usable.Select(e => results.First(r => string.Equals(r.Path, Path.GetFullPath(e.Path).TrimEnd('\\', '/'),
                                                         StringComparison.OrdinalIgnoreCase)
                                                     || string.Equals(r.Path, e.Path, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>
    /// Unlocks one adopted folder (<see cref="JunctionLatch.Unlock(AdoptedFolder)"/>) inside its store gate. The caller
    /// converts v0.1–v1.0 entries first and waits for migration (M2).
    /// </summary>
    /// <param name="entry">The folder.</param>
    /// <param name="proceed">
    /// Asked once the gate is held: false drops the unlock (nothing changed). Lock wins: a sign-out lock that ran while
    /// this unlock waited for the gate must not be undone right after it.
    /// </param>
    /// <returns>False if <paramref name="proceed"/> dropped it.</returns>
    /// <exception cref="IOException">Busy, conflict, or something inside could not be unblocked.</exception>
    /// <exception cref="InvalidOperationException">The entry has no usable v2 folder (not converted, or id unreadable while hidden).</exception>
    public static bool Unlock(FolderEntry entry, Func<bool>? proceed = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.EffectiveStatus == FolderStatus.Migrating)
        {
            throw new InvalidOperationException("This folder is being updated. It can be unlocked when the update has finished.");
        }

        var folder = FolderMigration.ResolveFolder(entry)
                     ?? throw new InvalidOperationException(
                         "FolderLatch can't find this folder's storage on this Windows account (see docs/RECOVERY.md).");
        using var gate = StoreGate.TryEnter([entry.Path], UnlockWait) ?? throw new IOException(BusyMessage);
        if (proceed is not null && !proceed())
        {
            return false;
        }

        JunctionLatch.Unlock(folder);
        return true;
    }

    /// <summary>
    /// Removes the folder from FolderLatch on disk: an adopted folder is released (moved back, <see cref="JunctionLatch.Release(AdoptedFolder)"/>);
    /// an adopted folder put back by hand (<see cref="LatchState.NotAdopted"/>) only loses FolderLatch's own leftovers
    /// (record, origin file, empty id folder, store if empty, any FolderLatch deny on it or on files in it); a folder still
    /// at its path loses a v0.1–v1.0 lock (<see cref="Latch.Unlock"/>). Missing folders are left alone.
    /// </summary>
    /// <exception cref="IOException">
    /// Busy, the state can't be read, something inside is open (nothing changed), or a conflict at the path (also a folder put back while its storage
    /// still holds files: nothing is deleted).
    /// </exception>
    /// <exception cref="InvalidOperationException">Migrating, or the storage id can't be read while the folder is hidden.</exception>
    public static void Release(FolderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.EffectiveStatus == FolderStatus.Migrating)
        {
            throw new InvalidOperationException("This folder is being updated. Remove it again when the update has finished.");
        }

        using var gate = StoreGate.TryEnter([entry.Path], UnlockWait) ?? throw new IOException(BusyMessage);
        var state = FolderMigration.GetState(entry); // a read error throws: never forget a folder because of it
        if (state == LatchState.Missing)
        {
            return;
        }

        if (state == LatchState.Conflict)
        {
            throw new IOException(ConflictReleaseMessage);
        }

        if (FolderMigration.ResolveFolder(entry) is { } folder && (state == LatchState.NotAdopted || Directory.Exists(folder.IdFolder)))
        {
            JunctionLatch.Release(folder);
            return;
        }

        if (entry.EffectiveStatus is not (FolderStatus.NotAdopted or FolderStatus.Pending))
        {
            throw new InvalidOperationException(
                "FolderLatch can't find this folder's storage on this Windows account (see docs/RECOVERY.md).");
        }

        if (Latch.GetState(entry.Path) == LatchState.Locked)
        {
            Latch.Unlock(entry.Path);
        }
    }

    /// <summary>Remove refused for a <see cref="LatchState.Conflict"/> (also a partly put back folder).</summary>
    public const string ConflictReleaseMessage =
        "Something else is now at this path while FolderLatch's storage still holds this folder. Move or rename it, then try " +
        "again. If you were putting the folder back by hand, finish that first (docs/RECOVERY.md).";

    private static LockResult LockOld(string path)
    {
        try
        {
            if (Latch.GetState(path) is var state && state != LatchState.Unlocked)
            {
                return new LockResult(path, state, null); // Locked, or Missing (skipped)
            }

            Latch.Lock(path);
            return new LockResult(path, LatchState.Locked, null);
        }
        catch (Exception ex) when (IsFileSystemError(ex) || ex is System.Security.SecurityException)
        {
            return new LockResult(path, SafeOldState(path), ex.Message);
        }
    }

    private static LatchState SafeOldState(string path)
    {
        try
        {
            return Latch.GetState(path);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return LatchState.Missing;
        }
    }

    private static AdoptedFolder? SafeResolve(FolderEntry entry)
    {
        try
        {
            return FolderMigration.ResolveFolder(entry);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return null;
        }
    }

    private static bool SafeDirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    private static bool PathExists(string path)
    {
        try
        {
            return Path.Exists(path);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    private static bool IsFileSystemError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException;
}
