namespace FolderLatch.Core;

/// <summary>
/// Turns settings entries into lock v2 folders and keeps the saved <see cref="FolderEntry.Status"/> in step with the
/// disk (docs/LOCK-V2-DESIGN.md sections 1 and 7). Every status is saved BEFORE the disk step it announces, so each step
/// resumes after a crash:
/// <list type="bullet">
/// <item>Unlocked folder (v1 entry or new): <c>Pending</c> + id saved → <see cref="JunctionLatch.Adopt(AdoptedFolder)"/> → <c>Adopted</c>.</item>
/// <item>Folder locked by v0.1–v1.0: <c>Migrating</c> + id saved → M1 <see cref="JunctionLatch.AdoptLocked(AdoptedFolder)"/>
/// (hidden throughout) → M2 <see cref="CompleteMigration"/> in the background (old inherited deny removed with forced
/// propagation; resumes from the start after a restart; no Cancel) → <c>Adopted</c>.</item>
/// </list>
/// Not thread-safe: the app's latch worker runs one operation at a time and owns <paramref name="settings"/> while it does.
/// </summary>
public static class FolderMigration
{
    /// <summary>
    /// Adopts one entry that is not <see cref="FolderStatus.Adopted"/> yet, or resumes its adoption. Returns the status
    /// afterwards: <c>Adopted</c>, <c>Migrating</c> (M1 done: hidden, v2 Locked; run <see cref="CompleteMigration"/>), or
    /// <c>NotAdopted</c> if the folder is not there (missing drive: nothing changed, try again later).
    /// </summary>
    /// <exception cref="IOException">
    /// Something inside is open (the entry goes back to <c>NotAdopted</c>, nothing on disk changed), or a conflict at the old path.
    /// </exception>
    /// <exception cref="InvalidOperationException">The folder can't be adopted (see <see cref="JunctionLatch.CheckAdoptable(string)"/>).</exception>
    public static FolderStatus Convert(LatchSettings settings, FolderEntry entry, SettingsStoreV3 store) =>
        Convert(settings, entry, store, step: null);

    internal static FolderStatus Convert(LatchSettings settings, FolderEntry entry, SettingsStoreV3 store, Action<string>? step)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(store);
        if (entry.EffectiveStatus == FolderStatus.Adopted)
        {
            return FolderStatus.Adopted;
        }

        var folder = entry.ToAdoptedFolder();
        var idFolderExists = folder is not null && Directory.Exists(folder.IdFolder);
        if (!idFolderExists && !IsRealFolder(entry.Path))
        {
            return entry.EffectiveStatus; // not there (drive missing?) or something else at the path: nothing to do now
        }

        if (folder is null)
        {
            // No id yet (v1 entry), or the saved one is unreadable while the folder is still at its path: start over.
            folder = AdoptedFolder.CreateNew(entry.Path);
            entry.SetStoreId(folder.Id);
        }

        // Pick the path once, from the disk: a folder still at its path that carries an old lock is migrated while locked.
        var migrate = entry.EffectiveStatus == FolderStatus.Migrating
                      || (!idFolderExists && JunctionLatch.IsOldStyleLocked(entry.Path));
        var status = migrate ? FolderStatus.Migrating : FolderStatus.Pending;
        if (entry.Status != status)
        {
            entry.Status = status;
            store.Save(settings); // A2 / "Migrating" before the rename
        }

        step?.Invoke("C:saved");
        try
        {
            if (migrate)
            {
                JunctionLatch.AdoptLocked(folder, step);
                return FolderStatus.Migrating;
            }

            JunctionLatch.Adopt(folder, step);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!Directory.Exists(folder.IdFolder))
            {
                entry.Status = FolderStatus.NotAdopted; // nothing moved: the app asks again later
                store.Save(settings);
            }

            throw;
        }

        entry.Status = FolderStatus.Adopted; // A6
        store.Save(settings);
        return FolderStatus.Adopted;
    }

    /// <summary>
    /// Migration step M2 for a <see cref="FolderStatus.Migrating"/> entry whose rename (M1) is done: records
    /// <c>state locking</c> and locks the folder again (scan + deny shortcut targets, explicit ACEs that survive the reset),
    /// removes the old inherited deny with forced propagation (one tree walk: about the old unlock time, once), puts the
    /// id-folder deny back, then saves <see cref="FolderStatus.Adopted"/> (M3). The folder stays hidden throughout. If
    /// cut off (crash, shutdown, <paramref name="cancellationToken"/>) the entry stays <c>Migrating</c> and the next call
    /// starts again from the beginning (every step is idempotent).
    /// </summary>
    /// <param name="onProgress">Objects done so far (no names, total unknown), for an "Updating…" display. On this thread.</param>
    /// <returns>Objects visited by the walk.</returns>
    /// <exception cref="InvalidOperationException">The entry is not Migrating, has no readable id, or M1 has not run.</exception>
    /// <exception cref="IOException">Some objects inside could not be updated (stays Migrating; the next start retries).</exception>
    /// <exception cref="OperationCanceledException">Cancelled (stays Migrating).</exception>
    public static long CompleteMigration(LatchSettings settings, FolderEntry entry, SettingsStoreV3 store, IShortcutScanner scanner,
        Action<long>? onProgress = null, CancellationToken cancellationToken = default) =>
        CompleteMigration(settings, entry, store, scanner, onProgress, step: null, cancellationToken);

    internal static long CompleteMigration(LatchSettings settings, FolderEntry entry, SettingsStoreV3 store, IShortcutScanner scanner,
        Action<long>? onProgress, Action<string>? step, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(store);
        var objects = RunMigrationWalk(entry, scanner, onProgress, step, cancellationToken);
        entry.Status = FolderStatus.Adopted; // M3
        store.Save(settings);
        return objects;
    }

    /// <summary>
    /// M2 of <see cref="CompleteMigration(LatchSettings, FolderEntry, SettingsStoreV3, IShortcutScanner, Action{long}, CancellationToken)"/>
    /// without M3: does not change <paramref name="entry"/> and writes no settings, so it can run on its own thread (with a
    /// copy of the entry) while the owner of the settings keeps working. The caller sets <see cref="FolderStatus.Adopted"/>
    /// and saves afterwards; a crash before that save only repeats M2 at the next start.
    /// </summary>
    /// <inheritdoc cref="CompleteMigration(LatchSettings, FolderEntry, SettingsStoreV3, IShortcutScanner, Action{long}, CancellationToken)"/>
    public static long RunMigrationWalk(FolderEntry entry, IShortcutScanner scanner, Action<long>? onProgress = null,
        CancellationToken cancellationToken = default) =>
        RunMigrationWalk(entry, scanner, onProgress, step: null, cancellationToken);

    internal static long RunMigrationWalk(FolderEntry entry, IShortcutScanner scanner, Action<long>? onProgress, Action<string>? step,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(scanner);
        if (entry.EffectiveStatus != FolderStatus.Migrating)
        {
            throw new InvalidOperationException("This folder is not being converted.");
        }

        var folder = entry.ToAdoptedFolder() ?? throw new InvalidOperationException("The folder's storage id can't be read.");
        if (!Directory.Exists(folder.IdFolder))
        {
            throw new InvalidOperationException("The folder has not been moved into FolderLatch's storage yet.");
        }

        JunctionLatch.AdoptLocked(folder, step); // finishes M1 if it was cut off after the rename (no-op otherwise)
        if (DenyRecord.Read(folder.RecordPath)?.LastState != DenyRecord.Locking)
        {
            DenyRecord.AppendState(folder.RecordPath, FileIds.GetVolumeGuidPath(folder.IdFolder), DenyRecord.Locking);
        }

        step?.Invoke("M2:locking");
        JunctionLatch.Lock(folder, scanner, step, cancellationToken); // targets get explicit denies before the old ones go
        step?.Invoke("M2:targets");
        cancellationToken.ThrowIfCancellationRequested();

        // Folder targets deny List, and the walk must list them: lift their deny for the walk (file targets keep theirs) and
        // put it back afterwards. A cut in between is repaired by the next run's lock, which re-applies every recorded deny.
        var errors = (long)JunctionLatch.SetFolderTargetDenies(folder, add: false);
        step?.Invoke("M2:open");
        var (objects, walkErrors) = JunctionLatch.RemoveOldLock(folder, keepHidden: true, onProgress, step, cancellationToken);
        errors += walkErrors + JunctionLatch.SetFolderTargetDenies(folder, add: true);
        step?.Invoke("M2:folders");
        if (errors > 0)
        {
            throw new IOException($"{errors} item(s) inside could not be updated; FolderLatch tries again at the next start.");
        }

        return objects;
    }

    /// <summary>
    /// The state of any settings entry, whatever its status. Adopted (and Pending/Migrating after the rename) folders use
    /// <see cref="JunctionLatch.GetState"/>; folders still at their path use <see cref="Latch.GetState"/> (Locked /
    /// Unlocked). A <c>Migrating</c> folder whose old path is gone reads <see cref="LatchState.Locked"/> while M2 runs
    /// (the id-folder deny is off during the walk). Without a readable id (DPAPI lost after a reinstall or from another
    /// account, id missing or damaged) an adopted entry reads <see cref="LatchState.NeedsRecovery"/>
    /// (<see cref="FolderRecovery.NeedsRecovery"/>), or Missing if its drive is not there.
    /// </summary>
    public static LatchState GetState(FolderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Path) || !Path.IsPathFullyQualified(entry.Path))
        {
            return LatchState.Missing;
        }

        if (entry.EffectiveStatus == FolderStatus.NotAdopted)
        {
            return OldState(entry.Path);
        }

        var adopted = entry.ToAdoptedFolder(); // one DPAPI decrypt per read; with a readable id NeedsRecovery is false
        if (adopted is null && FolderRecovery.NeedsRecovery(entry))
        {
            // The id can't be read on this Windows account: "needs attention" until Recover folders finds it again.
            var drive = Path.GetPathRoot(entry.Path);
            return drive is null || !Directory.Exists(drive) ? LatchState.Missing : LatchState.NeedsRecovery;
        }

        var folder = adopted ?? FromJunction(entry.Path);
        if (folder is null)
        {
            var root = Path.GetPathRoot(entry.Path);
            return root is null || !Directory.Exists(root) ? LatchState.Missing
                : Path.Exists(entry.Path) ? OldState(entry.Path)
                : LatchState.Locked;
        }

        var state = JunctionLatch.GetState(folder);
        return state switch
        {
            // An adopted folder put back by hand (docs/RECOVERY.md 2.3 A) is not locked and not set up: "needs attention".
            LatchState.NotAdopted when entry.EffectiveStatus == FolderStatus.Adopted => LatchState.NotAdopted,
            LatchState.NotAdopted => OldState(entry.Path),
            LatchState.NeedsRepair when entry.EffectiveStatus == FolderStatus.Migrating && !Path.Exists(entry.Path) => LatchState.Locked,
            _ => state,
        };
    }

    /// <summary>
    /// For an <see cref="FolderStatus.Adopted"/> entry whose folder was put back by hand (state <see cref="LatchState.NotAdopted"/>):
    /// cleans up FolderLatch's own leftovers (<see cref="JunctionLatch.Release(AdoptedFolder)"/>, which never moves or deletes
    /// the user's files) and saves the entry as <see cref="FolderStatus.NotAdopted"/>, so <see cref="Convert(LatchSettings, FolderEntry, SettingsStoreV3)"/>
    /// adopts it again. The app does this when the owner locks or unlocks such a folder. False (nothing changed) for any
    /// other entry. Idempotent: a crash before the save only repeats the clean-up.
    /// </summary>
    /// <exception cref="IOException">A deny could not be lifted, or the storage still holds files (nothing deleted).</exception>
    public static bool ResetPutBack(LatchSettings settings, FolderEntry entry, SettingsStoreV3 store)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(store);
        if (entry.EffectiveStatus != FolderStatus.Adopted || GetState(entry) != LatchState.NotAdopted
            || ResolveFolder(entry) is not { } folder)
        {
            return false;
        }

        JunctionLatch.Release(folder);
        entry.Status = FolderStatus.NotAdopted;
        store.Save(settings);
        return true;
    }

    /// <summary>True if any entry still needs <see cref="Convert(LatchSettings, FolderEntry, SettingsStoreV3)"/> or <see cref="CompleteMigration"/>.</summary>
    public static bool HasPendingWork(LatchSettings settings) =>
        settings.Folders.Any(f => f.EffectiveStatus != FolderStatus.Adopted);

    private static LatchState OldState(string path)
    {
        try
        {
            return Latch.GetState(path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return LatchState.Locked; // an unreadable ACL counts as latched
        }
    }

    /// <summary>
    /// The v2 view of an entry: from its saved id, or (id unreadable, e.g. DPAPI lost) from a junction at its path that
    /// points into its own parent's store. Null for a folder still at its path (v1 entry) or a hidden folder without id.
    /// </summary>
    public static AdoptedFolder? ResolveFolder(FolderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Path) || !Path.IsPathFullyQualified(entry.Path))
        {
            return null;
        }

        return entry.ToAdoptedFolder() ?? FromJunction(entry.Path);
    }

    /// <summary>True if a junction at <paramref name="path"/> points to an id folder in its own parent's store (the data is reachable there).</summary>
    public static bool IsStoreJunction(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && FromJunction(path) is not null;

    /// <summary>The adopted folder named by a junction at <paramref name="path"/> into its own parent's store, or null.</summary>
    private static AdoptedFolder? FromJunction(string path)
    {
        try
        {
            if (Junction.GetTarget(path) is not { } target)
            {
                return null;
            }

            var id = Path.GetFileName(target.TrimEnd('\\'));
            if (!AdoptedFolder.IsValidId(id))
            {
                return null;
            }

            var folder = new AdoptedFolder(path, id);
            return Junction.SamePath(target, folder.IdFolder) ? folder : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool IsRealFolder(string path)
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
