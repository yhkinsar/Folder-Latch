using System.ComponentModel;
using System.Text;

namespace FolderLatch.Core;

/// <summary>
/// Lock v2, "option 1": junction swap + targeted shortcut deny (docs/LOCK-V2-DESIGN.md, accepted 2026-12-02).
///
/// Adopt (once): rename the folder into <c>&lt;parent&gt;\.folderlatch-store\&lt;id&gt;</c>, leave a junction at the old path.
/// Lock ("hide first"): L1 record <c>state locking</c>, L2 deny the id folder, L3 remove the junction, L4 scan,
/// L5 record new targets, L6 deny each recorded target (path-checked), L7 record <c>state locked</c>.
/// Unlock: U1 record <c>state unlocking</c>, U2 remove the target denies, U3 recreate the junction, U4 delete the record,
/// U5 remove the id-folder deny (U3/U4 swapped against the design table, see the note in LOCK-V2-DESIGN.md §1).
///
/// Every step checks before it writes, so lock and unlock finish from any cut-off point. All ACEs are explicit and
/// never inherited, written to one object at a time (SetFileSecurity / a handle); nothing here walks a tree.
/// <see cref="GetState"/> is the only place that decides the state. The v0.1–v1.0 lock stays in <see cref="Latch"/>.
/// </summary>
public static class JunctionLatch
{
    public const string StoreName = ".folderlatch-store";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private enum AtOldPath
    {
        Nothing,
        OurJunction,
        RealFolder,
        Other,
    }

    // ---------------------------------------------------------------- checks

    /// <summary>
    /// The v2 checks before adopting (docs/LOCK-V2-DESIGN.md section 6; <see cref="PathGuard"/> and
    /// <see cref="FolderList.CheckCanAdd"/> run before this in the app). Null if the folder may be adopted, else a reason.
    /// </summary>
    public static string? CheckAdoptable(string path) => CheckAdoptable(path, FileIds.GetVolumeGuidPath);

    internal static string? CheckAdoptable(string path, Func<string, string> volumeOf, bool allowOldLock = false)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
        {
            return "Choose a folder on a local NTFS drive.";
        }

        var full = Path.GetFullPath(path).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(full);
        if (parent is null)
        {
            return "A whole drive can't be latched. Choose a folder.";
        }

        if (full.Split('\\').Any(s => s.Equals(StoreName, StringComparison.OrdinalIgnoreCase)))
        {
            return "This folder belongs to FolderLatch's storage.";
        }

        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(full);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return "Folder not found.";
        }

        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            return "Folder not found.";
        }

        if (attributes.HasFlag(FileAttributes.ReparsePoint) || HasLinkInParentChain(parent))
        {
            return "This folder is a link (or inside one). Choose the real folder.";
        }

        if (!string.Equals(volumeOf(full), volumeOf(parent), StringComparison.OrdinalIgnoreCase))
        {
            return "This folder is a different drive mounted in a folder. Choose a folder on a local NTFS drive.";
        }

        if (!VolumeInfo.IsLocalNtfs(full))
        {
            return "Only folders on a local NTFS drive can be latched.";
        }

        if (VolumeInfo.IsInCloudSyncRoot(full))
        {
            return "This folder is synced by OneDrive or another cloud app and can't be latched.";
        }

        if (Path.Exists(Path.Combine(full, StoreName)))
        {
            return "This folder contains FolderLatch storage. Remove the folders inside it first.";
        }

        if (!CanChangePermissions(full))
        {
            return CantChangePermissionsMessage;
        }

        if (!allowOldLock && DenyAce.HasOldStyle(FileIds.GetSecurity(full)))
        {
            return "This folder is latched by an earlier FolderLatch version.";
        }

        return null;
    }

    /// <summary>
    /// Shown when the user can't change the folder's permissions (no WRITE_DAC: it belongs to another account, e.g. it was
    /// created by an administrator on a drive that gives users "Modify"). Every lock would fail to hide it.
    /// </summary>
    public const string CantChangePermissionsMessage =
        "This folder belongs to another account (for example Administrators), so FolderLatch can't change its permissions. " +
        "Choose a folder you created yourself.";

    /// <summary>False if the folder can't be opened for WRITE_DAC (access denied); true otherwise (other errors decide later).</summary>
    private static bool CanChangePermissions(string path)
    {
        try
        {
            using var handle = FileIds.OpenForMetadata(path, writeDac: true);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == FileIds.AccessDenied)
        {
            return false;
        }
    }

    /// <summary>True if the folder carries a v0.1–v1.0 lock (explicit inheritable Deny Everyone). An unreadable ACL counts as locked.</summary>
    public static bool IsOldStyleLocked(string path)
    {
        try
        {
            return DenyAce.HasOldStyle(FileIds.GetSecurity(path));
        }
        catch (Win32Exception ex) when (!FileIds.IsNotFound(ex))
        {
            return true;
        }
    }

    /// <summary>A junction or symbolic link on the way to <paramref name="parent"/>, or a substituted/mapped drive.</summary>
    private static bool HasLinkInParentChain(string parent)
    {
        for (var dir = parent; Path.GetDirectoryName(dir) is not null; dir = Path.GetDirectoryName(dir)!)
        {
            if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }
        }

        using var handle = FileIds.OpenForMetadata(parent);
        return !string.Equals(Path.GetPathRoot(FileIds.GetFinalPath(handle)), Path.GetPathRoot(parent), StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- adopt / release

    /// <summary>
    /// Migration step M1 (docs/LOCK-V2-DESIGN.md section 7): adopts a folder that is still locked by v0.1–v1.0, WITHOUT
    /// making it visible: store, origin file, rename the hidden, denied folder to the id folder (the old ACE denies only
    /// ReadData | Execute, not Delete), then the v2 id-folder deny and clearing Hidden + System. No junction: the folder
    /// is then v2 <see cref="LatchState.Locked"/>; the old inherited deny stays inside until
    /// <see cref="FolderMigration.CompleteMigration"/> (M2) removes it. Resumable: if the id folder exists, only the
    /// steps after the rename run. The caller saves the entry as <see cref="FolderStatus.Migrating"/> before this.
    /// </summary>
    /// <exception cref="InvalidOperationException">A check in <see cref="CheckAdoptable(string)"/> (other than the old lock) failed.</exception>
    /// <exception cref="IOException">Something inside is open (nothing changed), or something else is at the old path.</exception>
    public static void AdoptLocked(AdoptedFolder folder) => AdoptLocked(folder, step: null);

    internal static void AdoptLocked(AdoptedFolder folder, Action<string>? step)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!Directory.Exists(folder.IdFolder))
        {
            if (CheckAdoptable(folder.Path, FileIds.GetVolumeGuidPath, allowOldLock: true) is { } reason)
            {
                throw new InvalidOperationException(reason);
            }

            var createdStore = EnsureStore(folder.Store);
            WriteOrigin(folder);
            step?.Invoke("M1:origin");
            try
            {
                Directory.Move(folder.Path, folder.IdFolder); // same volume: a rename; the folder stays denied and hidden
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(folder.OriginPath);
                if (createdStore)
                {
                    TryRemoveStoreIfEmpty(folder.Store);
                }

                throw new IOException(OpenInsideMessage, ex);
            }

            step?.Invoke("M1:rename");
        }
        else if (Probe(folder) is not (AtOldPath.Nothing or AtOldPath.OurJunction))
        {
            throw new IOException(ConflictMessage);
        }

        EnsureStore(folder.Store);
        if (!File.Exists(folder.OriginPath))
        {
            WriteOrigin(folder);
        }

        DenyAce.Set(folder.IdFolder, DenyAce.FolderMask, add: true);
        step?.Invoke("M1:deny");
        var attributes = File.GetAttributes(folder.IdFolder);
        const FileAttributes hidden = FileAttributes.Hidden | FileAttributes.System;
        if ((attributes & hidden) != 0)
        {
            File.SetAttributes(folder.IdFolder, attributes & ~hidden);
        }

        step?.Invoke("M1:attributes");
    }

    /// <summary>
    /// Adds or removes the deny of the recorded FOLDER targets only (shortcuts to subfolders), opened by file ID with the
    /// usual inside-the-id-folder check; file targets are left as they are. Migration M2 lifts them for the walk: a folder
    /// target denies List, and the forced-propagation walk must list it to reach the objects below (they would keep the
    /// stale v1 deny and M2 would fail on every run).
    /// </summary>
    /// <returns>Targets that could not be changed.</returns>
    internal static int SetFolderTargetDenies(AdoptedFolder folder, bool add)
    {
        var folders = (DenyRecord.Read(folder.RecordPath)?.Targets ?? []).Where(t => t.IsDirectory).ToList();
        if (folders.Count == 0)
        {
            return 0;
        }

        var report = new LatchReport();
        using var hint = FileIds.OpenForMetadata(folder.IdFolder);
        var root = FileIds.GetFinalPath(hint);
        foreach (var target in folders)
        {
            ApplyDeny(hint, root, target, add, report, step: null, stepPrefix: string.Empty);
        }

        return report.Errors;
    }

    /// <summary>
    /// Migration step M2 core: removes a v0.1–v1.0 lock from the id folder with forced propagation (the only tree walk;
    /// minutes for very big folders), then puts the v2 id-folder deny back if <paramref name="keepHidden"/>. While it runs
    /// the id folder has no deny (the walk must list it); the old path is absent and the store unlistable, so only someone
    /// who knows the id could list it.
    /// </summary>
    /// <returns>Objects visited and objects that could not be updated.</returns>
    internal static (long Objects, long Errors) RemoveOldLock(AdoptedFolder folder, bool keepHidden, Action<long>? onProgress,
        Action<string>? step, CancellationToken cancellationToken)
    {
        if (File.GetAttributes(folder.IdFolder).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("FolderLatch's storage folder is a link: " + folder.IdFolder);
        }

        var result = TreeSecurity.ResetRemovingOldLock(folder.IdFolder, onProgress, cancellationToken);
        step?.Invoke("M2:reset");
        if (keepHidden)
        {
            DenyAce.Set(folder.IdFolder, DenyAce.FolderMask, add: true);
        }

        step?.Invoke("M2:deny");
        return result;
    }

    /// <summary>
    /// Adopts the folder: A1 store (Hidden + System, non-inherited Deny Everyone ReadData), A3 origin file, A4 rename the
    /// folder to the id folder, A5 junction at the old path. Resumable: if the id folder already exists, only the
    /// missing junction is created. The caller saves the entry (Pending) before and (Adopted) after (A2, A6).
    /// </summary>
    /// <exception cref="InvalidOperationException">A check in <see cref="CheckAdoptable(string)"/> failed.</exception>
    /// <exception cref="IOException">Something inside is open (nothing changed), or something else is at the old path.</exception>
    public static void Adopt(AdoptedFolder folder) => Adopt(folder, step: null);

    internal static void Adopt(AdoptedFolder folder, Action<string>? step)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (Directory.Exists(folder.IdFolder))
        {
            switch (Probe(folder))
            {
                case AtOldPath.OurJunction:
                    CopyHidden(folder.IdFolder, folder.Path); // a junction made by 2.0.1 or earlier
                    return;
                case AtOldPath.Nothing:
                    EnsureStore(folder.Store);
                    if (!File.Exists(folder.OriginPath))
                    {
                        WriteOrigin(folder);
                    }

                    // Hidden since the cut (a repair locked it, e.g. while something else was at the path): adopted and
                    // Locked as it is. A junction now would only show it until the next repair.
                    if (File.Exists(folder.RecordPath) || DenyAce.Has(folder.IdFolder, DenyAce.FolderMask))
                    {
                        return;
                    }

                    CreateJunction(folder);
                    step?.Invoke("A5");
                    return;
                case AtOldPath.RealFolder when IsEmptyFolder(folder.IdFolder):
                    // The folder is at its path and our id folder is EMPTY (an empty folder whose adoption was cut off at
                    // A5, or a folder put back by hand): only FolderLatch's own leftovers go (empty id folder, record,
                    // origin, its denies; never anything at the path), then it is adopted as a new one (2.0.2).
                    ForgetPutBack(folder);
                    break;
                default:
                    throw new IOException(ConflictMessage);
            }
        }

        if (CheckAdoptable(folder.Path) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        var createdStore = EnsureStore(folder.Store);
        step?.Invoke("A1");
        WriteOrigin(folder);
        step?.Invoke("A3");
        try
        {
            Directory.Move(folder.Path, folder.IdFolder); // same volume: a rename; fails if anything inside is open
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(folder.OriginPath);
            if (createdStore)
            {
                TryRemoveStoreIfEmpty(folder.Store);
            }

            throw new IOException(OpenInsideMessage, ex);
        }

        step?.Invoke("A4");
        CreateJunction(folder);
        step?.Invoke("A5");
    }

    /// <summary>
    /// Removes the folder from FolderLatch: unlock (if needed), remove the junction, rename the id folder back to the old
    /// path, delete the origin file and record, delete the store if it is now empty. Fails while anything inside is
    /// open; the folder then stays adopted and unlocked.
    /// </summary>
    public static void Release(AdoptedFolder folder) => Release(folder, step: null);

    internal static void Release(AdoptedFolder folder, Action<string>? step)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var state = GetState(folder);
        if (state == LatchState.NotAdopted)
        {
            ForgetPutBack(folder); // put back by hand, an adoption that stopped before the rename, or a release after its move
            return;
        }

        ThrowIfUnusable(state);
        if (state != LatchState.Unlocked)
        {
            Unlock(folder, step);
        }

        foreach (var extra in FindExtraJunctions(folder))
        {
            Junction.Remove(extra, folder.IdFolder);
        }

        Junction.Remove(folder.Path, folder.IdFolder); // the id folder keeps the folder's own Hidden (independent review L18): kept by the move
        step?.Invoke("R1");
        try
        {
            Directory.Move(folder.IdFolder, folder.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CreateJunction(folder);
            throw new IOException(OpenInsideMessage, ex);
        }

        step?.Invoke("R2");
        TryDelete(folder.RecordPath);
        TryDelete(folder.OriginPath);
        TryRemoveStoreIfEmpty(folder.Store);
    }

    /// <summary>
    /// Release of a <see cref="LatchState.NotAdopted"/> folder: the real folder is at its path and the id folder is absent
    /// or empty (put back by hand, docs/RECOVERY.md 2.3 A; or an adoption cut off before the rename). Cleans up only what is
    /// FolderLatch's own and never moves or deletes the user's files: lifts each recorded target deny that still applies to
    /// a file now under the folder (opened by file ID, final path checked to be inside the folder), removes the id-folder
    /// deny if it came back with the folder, deletes an EMPTY leftover id folder (non-recursive), then the record, the
    /// origin file and the store if it is empty. Idempotent.
    /// </summary>
    /// <exception cref="IOException">A target deny could not be lifted, or the id folder is not empty (nothing deleted).</exception>
    private static void ForgetPutBack(AdoptedFolder folder)
    {
        if (DenyRecord.Read(folder.RecordPath) is { Targets.Count: > 0 } record)
        {
            var report = new LatchReport();
            using (var hint = FileIds.OpenForMetadata(folder.Path))
            {
                var root = FileIds.GetFinalPath(hint);
                foreach (var target in record.Targets)
                {
                    ApplyDeny(hint, root, target, add: false, report, step: null, stepPrefix: string.Empty);
                }
            }

            if (report.Errors > 0)
            {
                throw new IOException($"{report.Errors} file(s) in this folder could not be unblocked. Try again.");
            }
        }

        DenyAce.Set(folder.Path, DenyAce.FolderMask, add: false); // the id-folder deny, if it was moved back with the folder
        if (Directory.Exists(folder.IdFolder))
        {
            DenyAce.Set(folder.IdFolder, DenyAce.FolderMask, add: false);
            try
            {
                Directory.Delete(folder.IdFolder); // non-recursive: only an empty folder goes
            }
            catch (IOException ex)
            {
                DenyAce.Set(folder.IdFolder, DenyAce.FolderMask, add: true);
                throw new IOException(PartlyPutBackMessage, ex);
            }
        }

        TryDelete(folder.RecordPath);
        TryDelete(folder.OriginPath);
        TryRemoveStoreIfEmpty(folder.Store);
    }

    // ---------------------------------------------------------------- state

    /// <summary>The only place that decides a v2 folder's state. Reads disk only (docs/LOCK-V2-DESIGN.md section 3).</summary>
    public static LatchState GetState(AdoptedFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var root = Path.GetPathRoot(folder.Path);
        if (root is null || !Directory.Exists(root))
        {
            return LatchState.Missing;
        }

        var at = Probe(folder);
        if (!Directory.Exists(folder.IdFolder))
        {
            return at == AtOldPath.RealFolder ? LatchState.NotAdopted : LatchState.Missing;
        }

        if (at is AtOldPath.RealFolder or AtOldPath.Other)
        {
            // A real folder at the path and an EMPTY id folder: put back by hand by moving the contents (RECOVERY 2.3 A).
            // Anything else (also an EMPTY folder while the id folder holds the data, e.g. a junction whose creation was
            // cut off between CreateDirectoryW and the reparse write) is a conflict: FolderLatch never removes or changes
            // anything at the path; after the code the folder list says what is there and what to do.
            return at == AtOldPath.RealFolder && IsEmptyFolder(folder.IdFolder) ? LatchState.NotAdopted : LatchState.Conflict;
        }

        if (at == AtOldPath.OurJunction)
        {
            return !DenyAce.Has(folder.IdFolder, DenyAce.FolderMask) && DenyRecord.Read(folder.RecordPath) is null
                ? LatchState.Unlocked
                : LatchState.NeedsRepair;
        }

        return IsDataHidden(folder) ? LatchState.Locked : LatchState.NeedsRepair;
    }

    /// <summary>
    /// True if the id folder is fully locked, whatever is at the old path: id-folder deny, record finished (or none),
    /// store unlistable, no extra junction to the folder (e.g. a Recycle Bin restore with "rename on collision",
    /// docs/BENCHMARKS.md section 8a).
    /// </summary>
    private static bool IsDataHidden(AdoptedFolder folder) =>
        DenyAce.Has(folder.IdFolder, DenyAce.FolderMask)
        && DenyRecord.Read(folder.RecordPath) is null or { LastState: DenyRecord.Locked }
        && DenyAce.Has(folder.Store, DenyAce.FolderMask)
        && FindExtraJunctions(folder).Count == 0;

    /// <summary>
    /// True if the folder is a <see cref="LatchState.Conflict"/> whose data is not fully locked (e.g. an adoption, an
    /// unlock or a release roll-back cut off while making the junction, or the lock was removed from outside). The silent
    /// repair (<see cref="Repair"/>, Lock all) then locks the id folder and its targets without touching the path.
    /// </summary>
    public static bool NeedsHiding(AdoptedFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return GetState(folder) == LatchState.Conflict && !IsDataHidden(folder);
    }

    /// <summary>True if <see cref="GetState"/> reads Conflict because of an EMPTY real folder at the path (after the code the list says so).</summary>
    public static bool IsEmptyFolderAtPath(AdoptedFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return Probe(folder) == AtOldPath.RealFolder && IsEmptyFolder(folder.Path);
    }

    /// <summary>
    /// Junctions in the folder's parent, other than the old path, that point to its id folder (a Recycle Bin restore with
    /// rename-on-collision makes one). Junctions elsewhere (another folder, the Recycle Bin itself) are not searched.
    /// </summary>
    public static IReadOnlyList<string> FindExtraJunctions(AdoptedFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!Directory.Exists(folder.Parent))
        {
            return [];
        }

        var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true, RecurseSubdirectories = false };
        return new DirectoryInfo(folder.Parent).EnumerateDirectories("*", options)
            .Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint)
                        && !Junction.SamePath(d.FullName, folder.Path)
                        && SafePointsTo(d.FullName, folder.IdFolder))
            .Select(d => d.FullName)
            .ToList();
    }

    // ---------------------------------------------------------------- lock

    /// <summary>
    /// Locks the folder (hide first, then deny the shortcut targets). Locking a Locked folder reads its state and writes
    /// nothing (no scan). Also the repair for <see cref="LatchState.NeedsRepair"/>.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">Missing.</exception>
    /// <exception cref="IOException">Conflict, or the scan failed (the folder is hidden; the next lock rescans).</exception>
    /// <exception cref="InvalidOperationException">NotAdopted.</exception>
    public static LatchReport Lock(AdoptedFolder folder, IShortcutScanner scanner, CancellationToken cancellationToken = default) =>
        Lock(folder, scanner, step: null, cancellationToken);

    internal static LatchReport Lock(AdoptedFolder folder, IShortcutScanner scanner, Action<string>? step,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(scanner);
        var state = GetState(folder);
        if (state == LatchState.Conflict)
        {
            // Never touches the path. The data is locked where it is (if it is not yet); the owner moves the item away.
            if (!IsDataHidden(folder))
            {
                var hidden = Hide(folder, step);
                DenyTargets(folder, hidden, Scan(scanner, [folder], cancellationToken), step);
            }

            throw new IOException(ConflictMessage);
        }

        ThrowIfUnusable(state);
        if (state == LatchState.Locked)
        {
            return new LatchReport { NothingToDo = true };
        }

        var volume = Hide(folder, step);
        var scan = Scan(scanner, [folder], cancellationToken);
        step?.Invoke("L4");
        var report = DenyTargets(folder, volume, scan, step);
        ThrowIfScanFailed(scan.Error);
        if (GetState(folder) == LatchState.Conflict)
        {
            throw new IOException(ConflictMessage); // something appeared at the path meanwhile (left alone; data hidden)
        }

        return report;
    }

    /// <summary>
    /// Locks every folder: first hides each one that is not Locked (L1–L3, about a millisecond each), then scans ONCE for
    /// all of them, then denies each folder's targets (L5–L7). Locked folders cost a state read only, and no scan runs
    /// if all are Locked. One failure never stops the others; Missing folders are skipped.
    /// </summary>
    public static IReadOnlyList<LockResult> LockAll(IReadOnlyList<AdoptedFolder> folders, IShortcutScanner scanner,
        CancellationToken cancellationToken = default) => LockAll(folders, scanner, step: null, cancellationToken);

    internal static IReadOnlyList<LockResult> LockAll(IReadOnlyList<AdoptedFolder> folders, IShortcutScanner scanner,
        Action<string>? step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(scanner);
        var results = new LockResult[folders.Count];
        var hidden = new List<(int Index, string Volume)>();
        for (var i = 0; i < folders.Count; i++)
        {
            var folder = folders[i];
            try
            {
                var state = GetState(folder);
                switch (state)
                {
                    case LatchState.Locked or LatchState.Missing:
                        results[i] = new LockResult(folder.Path, state, null);
                        break;
                    case LatchState.Conflict when IsDataHidden(folder):
                        results[i] = new LockResult(folder.Path, state, ConflictMessage); // nothing written
                        break;
                    case LatchState.NotAdopted:
                        results[i] = new LockResult(folder.Path, state, NotAdoptedMessage);
                        break;
                    default:
                        hidden.Add((i, Hide(folder, step)));
                        break;
                }
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                results[i] = new LockResult(folder.Path, SafeState(folder), ex.Message);
            }
        }

        if (hidden.Count == 0)
        {
            return results;
        }

        var scan = Scan(scanner, hidden.Select(h => folders[h.Index]).ToList(), cancellationToken);
        step?.Invoke("L4");
        foreach (var (index, volume) in hidden)
        {
            var folder = folders[index];
            try
            {
                var report = DenyTargets(folder, volume, scan, step);
                var state = GetState(folder);
                var error = state == LatchState.Conflict ? ConflictMessage // data locked; the path is left alone
                    : scan.Error is not null ? ScanFailedMessage
                    : report.Errors > 0 ? $"{report.Errors} file(s) could not be blocked; locking again retries."
                    : report.SkippedSources > 0 ? ScanIncompleteMessage : null;
                results[index] = new LockResult(folder.Path, state, error);
            }
            catch (Exception ex) when (IsFileSystemError(ex))
            {
                results[index] = new LockResult(folder.Path, SafeState(folder), ex.Message);
            }
        }

        return results;
    }

    /// <summary>
    /// Repairs toward Locked only: locks a <see cref="LatchState.NeedsRepair"/> folder; locks the data of a
    /// <see cref="LatchState.Conflict"/> folder that is not fully hidden (<see cref="NeedsHiding"/>) without touching the
    /// path; else does nothing. Returns the state afterwards.
    /// </summary>
    public static LatchState Repair(AdoptedFolder folder, IShortcutScanner scanner, CancellationToken cancellationToken = default)
    {
        var state = GetState(folder);
        if (state == LatchState.NeedsRepair || (state == LatchState.Conflict && !IsDataHidden(folder)))
        {
            try
            {
                Lock(folder, scanner, cancellationToken);
            }
            catch (IOException) when (GetState(folder) == LatchState.Conflict)
            {
                // Expected: the data is locked, the item at the path stays where it is.
            }
        }

        return GetState(folder);
    }

    /// <summary>
    /// L1–L3. Returns the id folder's volume GUID path. Reads the path first and removes only OUR junction there: anything
    /// else at the path (a conflict) is never touched, but the data is still hidden (L1, L2), the safe direction.
    /// </summary>
    private static string Hide(AdoptedFolder folder, Action<string>? step)
    {
        var at = Probe(folder);
        var volume = FileIds.GetVolumeGuidPath(folder.IdFolder);
        EnsureStore(folder.Store);
        if (DenyRecord.Read(folder.RecordPath)?.LastState != DenyRecord.Locking)
        {
            DenyRecord.AppendState(folder.RecordPath, volume, DenyRecord.Locking);
        }

        step?.Invoke("L1");
        DenyAce.Set(folder.IdFolder, DenyAce.FolderMask, add: true);
        step?.Invoke("L2");
        if (at == AtOldPath.OurJunction)
        {
            Junction.Remove(folder.Path, folder.IdFolder); // the link only
        }

        foreach (var extra in FindExtraJunctions(folder))
        {
            Junction.Remove(extra, folder.IdFolder);
        }

        step?.Invoke("L3");
        return volume;
    }

    /// <summary>Outcome of L4: targets, source files that could not be read, or the exception that stopped the scan.</summary>
    private readonly record struct ScanOutcome(IReadOnlyList<ShortcutTarget> Targets, int SkippedSources, Exception? Error);

    /// <summary>
    /// L4, once for all <paramref name="folders"/>. A <see cref="ShortcutScanner"/> also gets each id folder's old path
    /// (the junctions are already gone, so links by old path resolve only through this map) and reports unreadable
    /// sources; any other <see cref="IShortcutScanner"/> (test fakes) is asked for targets only.
    /// </summary>
    private static ScanOutcome Scan(IShortcutScanner scanner, IReadOnlyList<AdoptedFolder> folders, CancellationToken cancellationToken)
    {
        var roots = folders.Select(f => f.IdFolder).ToList();
        try
        {
            if (scanner is ShortcutScanner real)
            {
                var oldPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var folder in folders)
                {
                    oldPaths[folder.IdFolder] = folder.Path;
                }

                var result = real.Scan(roots, oldPaths, cancellationToken);
                return new ScanOutcome(result.Targets, result.SkippedSources.Count, null);
            }

            return new ScanOutcome(scanner.FindTargets(roots, cancellationToken), 0, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new ScanOutcome([], 0, ex); // the folders are already hidden; recorded targets still get their denies below
        }
    }

    private static void ThrowIfScanFailed(Exception? error)
    {
        switch (error)
        {
            case null:
                return;
            case OperationCanceledException canceled:
                throw canceled;
            default:
                throw new IOException(ScanFailedMessage + " " + error.Message, error);
        }
    }

    /// <summary>
    /// L5–L7: record the new targets inside this folder (flushed), deny every recorded target, then <c>state locked</c>
    /// (or <c>scan incomplete &lt;n&gt;</c> and no state line, so the next lock rescans).
    /// </summary>
    private static LatchReport DenyTargets(AdoptedFolder folder, string volume, ScanOutcome scan, Action<string>? step)
    {
        var targets = scan.Targets;
        var report = new LatchReport { SkippedSources = scan.SkippedSources };
        var recorded = DenyRecord.Read(folder.RecordPath)?.Targets ?? [];
        var known = recorded.Select(t => t.FileId).ToHashSet();
        using var hint = FileIds.OpenForMetadata(folder.IdFolder);
        var root = FileIds.GetFinalPath(hint);

        var add = new List<RecordedTarget>();
        foreach (var target in targets)
        {
            if (!string.Equals(target.VolumeGuidPath, volume, StringComparison.OrdinalIgnoreCase)
                || !(IsInside(target.Path, folder.IdFolder) || IsInside(target.Path, root)))
            {
                continue; // another folder's target (Lock all), or not inside any id folder
            }

            report.Targets++;
            if (known.Contains(target.FileId))
            {
                continue;
            }

            if (!target.IsDirectory && HasOtherHardLinks(hint, target.FileId))
            {
                report.SkippedHardLinks++; // its deny would also block its names outside the folder: never recorded
                continue;
            }

            known.Add(target.FileId);
            add.Add(new RecordedTarget(target.FileId, target.IsDirectory, target.Path));
        }

        DenyRecord.AppendTargets(folder.RecordPath, volume, add); // flushed before any deny is written
        report.NewlyRecorded = add.Count;
        step?.Invoke("L5");

        foreach (var target in recorded.Concat(add))
        {
            ApplyDeny(hint, root, target, add: true, report, step, "L6:");
        }

        step?.Invoke("L6");
        if (scan.SkippedSources > 0)
        {
            DenyRecord.AppendScanIncomplete(folder.RecordPath, volume, scan.SkippedSources);
        }
        else if (report.Errors == 0 && scan.Error is null)
        {
            DenyRecord.AppendState(folder.RecordPath, volume, DenyRecord.Locked);
        }

        step?.Invoke("L7");
        return report;
    }

    /// <summary>Opens a recorded target by file ID and adds or removes its deny, but only if it is still inside the id folder.</summary>
    private static void ApplyDeny(Microsoft.Win32.SafeHandles.SafeFileHandle hint, string root, RecordedTarget target, bool add,
        LatchReport report, Action<string>? step, string stepPrefix)
    {
        try
        {
            using var handle = FileIds.OpenById(hint, target.FileId, writeDac: true);
            var isDirectory = FileIds.IsDirectory(handle);
            var linked = !isDirectory && Ownership.LinkCount(handle) > 1;
            var finalPath = FileIds.GetFinalPath(handle);
            if (!IsInside(finalPath, root) && !(linked && !add && HasNameInside(finalPath, root)))
            {
                // The ID now names something else (restore, clone, moved out): never touch it. Exception: REMOVING the
                // deny of a hard-linked file one of whose names is inside the id folder (recorded by 2.0.1 or earlier;
                // its final path may be the outside name).
                report.SkippedOutside++;
                return;
            }

            if (linked && add)
            {
                report.SkippedHardLinks++; // independent review L7: a deny would also block its names outside the folder
                return;
            }

            if (DenyAce.Set(handle, DenyAce.MaskFor(isDirectory), add))
            {
                report.DeniesWritten++;
                step?.Invoke(stepPrefix + report.DeniesWritten);
            }
            else
            {
                report.Unchanged++;
            }
        }
        catch (Win32Exception ex) when (FileIds.IsNotFound(ex))
        {
            report.Missing++; // deleted since it was recorded
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == FileIds.AccessDenied && AlreadyAsWanted(hint, root, target, add))
        {
            // Its permissions can't be changed (no WRITE_DAC, e.g. owned by Administrators), but it already is as wanted:
            // an unlock must not fail on a target that never got its deny.
            report.Unchanged++;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            report.Errors++;
        }
    }

    /// <summary>True if the file with this ID has more than one hard link. False if it can't be opened (decided later).</summary>
    private static bool HasOtherHardLinks(Microsoft.Win32.SafeHandles.SafeFileHandle hint, UInt128 fileId)
    {
        try
        {
            using var handle = FileIds.OpenById(hint, fileId, writeDac: false);
            return !FileIds.IsDirectory(handle) && Ownership.LinkCount(handle) > 1;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True if one of the names (hard links) of the file at <paramref name="finalPath"/> is inside <paramref name="root"/>.</summary>
    /// <exception cref="IOException">The names could not be read (any reason, not-found included): the caller counts an
    /// error and keeps the record, never "deleted since it was recorded" (the file is open, so it exists).</exception>
    private static bool HasNameInside(string finalPath, string root)
    {
        try
        {
            return FileIds.GetHardLinkNames(finalPath).Any(name => IsInside(name, root));
        }
        catch (Win32Exception ex)
        {
            throw new IOException(ex.Message, ex);
        }
    }

    /// <summary>Test seam: <see cref="HasNameInside"/>.</summary>
    internal static bool HasNameInsideForTest(string finalPath, string root) => HasNameInside(finalPath, root);

    /// <summary>
    /// For a target that can't be opened for WRITE_DAC: opens it read-only by file ID and checks whether its v2 deny is
    /// already present (<paramref name="add"/>) or absent (remove). False if that can't be read or the ID now names
    /// something outside the id folder.
    /// </summary>
    private static bool AlreadyAsWanted(Microsoft.Win32.SafeHandles.SafeFileHandle hint, string root, RecordedTarget target, bool add)
    {
        try
        {
            using var handle = FileIds.OpenById(hint, target.FileId, writeDac: false);
            return IsInside(FileIds.GetFinalPath(handle), root)
                   && DenyAce.Has(FileIds.GetSecurity(handle), DenyAce.MaskFor(FileIds.IsDirectory(handle))) == add;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- unlock

    /// <summary>
    /// Unlocks the folder: U1 <c>state unlocking</c>, U2 remove every recorded target deny, U3 recreate the junction,
    /// U4 delete the record, U5 remove the id-folder deny. If a target deny can't be removed, it stops after U2 and
    /// the folder stays hidden (retry unlocks it). Unlocking an Unlocked folder writes nothing.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">Missing.</exception>
    /// <exception cref="IOException">Conflict, or a target deny could not be removed.</exception>
    /// <exception cref="InvalidOperationException">NotAdopted.</exception>
    public static LatchReport Unlock(AdoptedFolder folder) => Unlock(folder, step: null);

    internal static LatchReport Unlock(AdoptedFolder folder, Action<string>? step)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var state = GetState(folder);
        ThrowIfUnusable(state);
        if (state == LatchState.Unlocked)
        {
            return new LatchReport { NothingToDo = true };
        }

        // The path must be free (nothing, or our junction) BEFORE anything changes: never half-unlocked behind a conflict.
        if (Probe(folder) is not (AtOldPath.Nothing or AtOldPath.OurJunction))
        {
            throw new IOException(ConflictMessage);
        }

        var volume = FileIds.GetVolumeGuidPath(folder.IdFolder);
        if (File.Exists(folder.RecordPath))
        {
            DenyRecord.AppendState(folder.RecordPath, volume, DenyRecord.Unlocking);
        }

        step?.Invoke("U1");
        var report = new LatchReport();
        var recorded = DenyRecord.Read(folder.RecordPath)?.Targets ?? [];
        report.Targets = recorded.Count;
        using (var hint = FileIds.OpenForMetadata(folder.IdFolder))
        {
            var root = FileIds.GetFinalPath(hint);
            foreach (var target in recorded)
            {
                ApplyDeny(hint, root, target, add: false, report, step, "U2:");
            }
        }

        step?.Invoke("U2");
        if (report.Errors > 0)
        {
            throw new IOException(
                $"{report.Errors} file(s) inside could not be unblocked, so the folder stays hidden. Try unlocking again.");
        }

        // A v0.1–v1.0 lock on the id folder (migration M2 not finished, or v1.0 locked it through the junction after a
        // downgrade): remove it with forced propagation before the folder becomes visible. Slow for big folders; the app
        // waits for M2 instead of getting here.
        if (IsOldStyleLocked(folder.IdFolder))
        {
            var (_, errors) = RemoveOldLock(folder, keepHidden: true, onProgress: null, step, CancellationToken.None);
            if (errors > 0)
            {
                throw new IOException($"{errors} item(s) inside could not be unblocked, so the folder stays hidden. Try unlocking again.");
            }

            File.SetAttributes(folder.IdFolder, File.GetAttributes(folder.IdFolder) & ~(FileAttributes.Hidden | FileAttributes.System));
        }

        switch (Probe(folder))
        {
            case AtOldPath.Nothing:
                CreateJunction(folder);
                break;
            case AtOldPath.OurJunction:
                break;
            default:
                // Something appeared at the path since the check above: left alone. The id folder keeps its deny and the
                // record says "unlocking", so the silent repair locks the targets again (Conflict, data hidden).
                throw new IOException(ConflictMessage);
        }

        step?.Invoke("U3");
        try
        {
            File.Delete(folder.RecordPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not "Unlocked" with the record left: the folder would read NeedsRepair and be locked again at once.
            throw new IOException("FolderLatch could not finish unlocking this folder (another program is using its files). " +
                                  "Try unlocking again.", ex);
        }

        step?.Invoke("U4");
        DenyAce.Set(folder.IdFolder, DenyAce.FolderMask, add: false);
        step?.Invoke("U5");
        return report;
    }

    // ---------------------------------------------------------------- helpers

    private const string ConflictMessage = "Something else is now at this path. Move or rename it, then try again.";
    /// <summary>Lock of a <see cref="LatchState.NotAdopted"/> folder (e.g. put back by hand, docs/RECOVERY.md 2.3 A).</summary>
    public const string NotAdoptedMessage =
        "This folder is a normal folder again (not in FolderLatch's storage), so it is not locked. Lock all in FolderLatch " +
        "sets it up again, or remove it in Settings.";

    /// <summary>Release refused: the folder is back at its path but its storage folder still holds something.</summary>
    public const string PartlyPutBackMessage =
        "FolderLatch's storage still holds files of this folder, so nothing was changed. Finish putting them back by hand " +
        "(docs/RECOVERY.md), then try again.";
    private const string OpenInsideMessage = "Close programs and File Explorer windows using this folder, then try again.";
    private const string ScanFailedMessage = "The folder is hidden, but looking for shortcuts to it failed; locking again retries.";
    private const string ScanIncompleteMessage =
        "The folder is hidden, but some lists of recent files could not be read; locking again retries.";

    private static void ThrowIfUnusable(LatchState state)
    {
        switch (state)
        {
            case LatchState.Missing:
                throw new DirectoryNotFoundException("Folder not found. Is the drive connected?");
            case LatchState.Conflict:
                throw new IOException(ConflictMessage);
            case LatchState.NotAdopted:
                throw new InvalidOperationException(NotAdoptedMessage);
        }
    }

    private static AtOldPath Probe(AdoptedFolder folder)
    {
        FileAttributes attributes;
        try
        {
            // The junction itself, not its target. Locked folders have nothing here: no first-chance exception for that.
            if (FileIds.GetAttributesOrNull(folder.Path) is not { } found)
            {
                return AtOldPath.Nothing;
            }

            attributes = found;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return AtOldPath.Nothing;
        }

        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return SafePointsTo(folder.Path, folder.IdFolder) ? AtOldPath.OurJunction : AtOldPath.Other;
        }

        return attributes.HasFlag(FileAttributes.Directory) ? AtOldPath.RealFolder : AtOldPath.Other;
    }

    /// <summary>
    /// <see cref="Junction.PointsTo"/>, but a link whose target can't be read (e.g. its permissions deny READ_CONTROL) is not
    /// ours: false instead of an exception that made the whole state read fail (independent review L6).
    /// </summary>
    private static bool SafePointsTo(string link, string target)
    {
        try
        {
            return Junction.PointsTo(link, target);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Creates the store if needed and makes sure it is Hidden + System and unlistable. True if it was created.</summary>
    private static bool EnsureStore(string store)
    {
        var created = false;
        if (!Directory.Exists(store))
        {
            Directory.CreateDirectory(store);
            created = true;
        }

        var attributes = File.GetAttributes(store);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("FolderLatch's storage folder is a link: " + store);
        }

        const FileAttributes hidden = FileAttributes.Hidden | FileAttributes.System;
        if ((attributes & hidden) != hidden)
        {
            File.SetAttributes(store, attributes | hidden);
        }

        DenyAce.Set(store, DenyAce.FolderMask, add: true);
        return created;
    }

    /// <summary>Deletes the store if nothing is left in it; otherwise puts its deny back.</summary>
    private static void TryRemoveStoreIfEmpty(string store)
    {
        try
        {
            if (!Directory.Exists(store))
            {
                return;
            }

            DenyAce.Set(store, DenyAce.FolderMask, add: false);
            if (Directory.EnumerateFileSystemEntries(store).Any())
            {
                DenyAce.Set(store, DenyAce.FolderMask, add: true);
                return;
            }

            File.SetAttributes(store, FileAttributes.Directory);
            Directory.Delete(store);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            // An empty store left behind is harmless.
        }
    }

    /// <summary>
    /// Creates the junction at the old path and gives it the folder's own Hidden attribute (independent review L18). The id
    /// folder IS the original folder, so it keeps its attributes through adopt, lock and release; nothing else is stored
    /// (stores of 2.0.0/2.0.1 work the same way, and their junctions get it at the next unlock). Hidden set or cleared on
    /// the junction itself while unlocked is not copied back: the id folder stays the folder's own attributes.
    /// </summary>
    private static void CreateJunction(AdoptedFolder folder)
    {
        Junction.Create(folder.Path, folder.IdFolder);
        CopyHidden(folder.IdFolder, folder.Path);
    }

    /// <summary>
    /// Sets or clears Hidden on <paramref name="to"/> (the junction or the id folder itself, never followed) to match
    /// <paramref name="from"/>. Writes only when it differs. System and the other attributes are left as they are.
    /// </summary>
    private static void CopyHidden(string from, string to)
    {
        var hidden = File.GetAttributes(from).HasFlag(FileAttributes.Hidden);
        var attributes = File.GetAttributes(to);
        if (attributes.HasFlag(FileAttributes.Hidden) != hidden)
        {
            File.SetAttributes(to, hidden ? attributes | FileAttributes.Hidden : attributes & ~FileAttributes.Hidden);
        }
    }

    /// <summary>True if the folder exists and can be listed and holds nothing. Unreadable counts as not empty.</summary>
    private static bool IsEmptyFolder(string path)
    {
        try
        {
            return !Directory.EnumerateFileSystemEntries(path).Any();
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return false;
        }
    }

    private static void WriteOrigin(AdoptedFolder folder)
    {
        using var stream = new FileStream(folder.OriginPath, FileMode.Create, FileAccess.Write, FileShare.Read);
        stream.Write(Utf8.GetBytes(folder.Path + "\r\n"));
        stream.Flush(flushToDisk: true);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next attempt or RECOVERY.
        }
    }

    private static LatchState SafeState(AdoptedFolder folder)
    {
        try
        {
            return GetState(folder);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return LatchState.Missing;
        }
    }

    private static bool IsFileSystemError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException;

    /// <summary>True if <paramref name="child"/> is strictly inside <paramref name="parent"/>.</summary>
    internal static bool IsInside(string child, string parent) =>
        child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
}
