using System.ComponentModel;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace FolderLatch.Core;

/// <summary>
/// The ELEVATED part of "Recover folders" (<c>FolderLatch.exe --recover-ownership --sid &lt;SID&gt; --settings &lt;file&gt;</c>,
/// started once with the "runas" verb by <see cref="FolderRecovery"/>'s caller; docs/LOCK-V2-DESIGN.md, implementation
/// notes 2026-12-03). After a Windows reinstall (or from another account) the store, the id folders and the denied shortcut
/// targets belong to the old account's SID, so the new user can't change their denies. This gives exactly those objects
/// to the invoking user and does nothing else:
/// <list type="bullet">
/// <item>Scope is re-derived from the settings file, never taken from the command line: for each v2 entry, only
/// <c>&lt;parent&gt;\.folderlatch-store</c>, the id folder <c>&lt;store&gt;\&lt;id&gt;</c> whose ONE <c>&lt;id&gt;.origin</c>
/// names exactly that entry's path, and the targets listed in <c>&lt;id&gt;.denies</c> (opened by file ID, only if still
/// inside that id folder, never a link, never a file with more than one hard link).</item>
/// <item>The owner becomes the invoking user's SID (checked to be a real user account), never Administrators.</item>
/// <item>Only the owner is written (OWNER_SECURITY_INFORMATION; no DACL is read or changed, nothing propagates), only where
/// it differs. Nothing is moved, deleted or created; no file content is read except FolderLatch's own settings, origin
/// and record files.</item>
/// <item>Every object is opened itself (no-follow) and its final path is checked, so a junction in the path can't send it
/// elsewhere.</item>
/// </list>
/// The non-elevated app then does all the rest (<see cref="FolderRecovery"/>). Run non-elevated (tests), it does the same
/// checks; an owner that is already the user is left alone, and a store it can't list counts as an error.
/// </summary>
public static class OwnershipRepair
{
    /// <summary>The hidden command-line switch of the elevated helper.</summary>
    public const string Switch = "--recover-ownership";

    /// <summary>Exit codes of the helper.</summary>
    public const int ExitDone = 0, ExitPartly = 1, ExitRefused = 2, ExitFailed = 3;

    private const int MaxSettingsBytes = 1024 * 1024;
    private const int MaxRecordBytes = 64 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// The command line for the helper (after the exe): the switch, the invoking user's SID and the settings file. The
    /// helper takes nothing else from it, and checks both.
    /// </summary>
    public static string Arguments(SecurityIdentifier user, string settingsPath)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        if (settingsPath.Contains('"'))
        {
            throw new ArgumentException("Invalid settings path.", nameof(settingsPath));
        }

        return $"{Switch} --sid {user.Value} --settings \"{settingsPath}\"";
    }

    /// <summary>
    /// Parses the helper's command line: exactly <c>--recover-ownership --sid &lt;SID&gt; --settings &lt;file&gt;</c>.
    /// </summary>
    /// <exception cref="RecoveryRefusedException">Anything else.</exception>
    public static (string Sid, string SettingsPath) ParseArguments(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count != 5 || args[0] != Switch || args[1] != "--sid" || args[3] != "--settings"
            || string.IsNullOrWhiteSpace(args[2]) || string.IsNullOrWhiteSpace(args[4]))
        {
            throw new RecoveryRefusedException("Usage: " + Switch + " --sid <SID> --settings <file>");
        }

        return (args[2], args[4]);
    }

    /// <summary>
    /// Where a settings file may be for <paramref name="user"/>: next to the exe, or in that user's
    /// <c>%LOCALAPPDATA%\FolderLatch</c> (from the profile list; the helper may run as another account).
    /// </summary>
    public static IReadOnlyList<string> AllowedSettingsDirectories(string exeDirectory, SecurityIdentifier user)
    {
        var list = new List<string> { exeDirectory };
        if (Ownership.ProfileDirectory(user) is { } profile)
        {
            list.Add(Path.Combine(profile, "AppData", "Local", SettingsStore.AppDataFolderName));
        }

        return list;
    }

    /// <summary>Checks the invoking user's SID: a real user account, not a group or a well-known SID.</summary>
    /// <exception cref="RecoveryRefusedException">Not a valid user SID.</exception>
    public static SecurityIdentifier ValidateUser(string sid)
    {
        SecurityIdentifier parsed;
        try
        {
            parsed = new SecurityIdentifier(sid);
        }
        catch (ArgumentException ex)
        {
            throw new RecoveryRefusedException("Not a valid SID.", ex);
        }

        if (!string.Equals(parsed.Value, sid, StringComparison.OrdinalIgnoreCase) || !Ownership.IsUserAccount(parsed))
        {
            throw new RecoveryRefusedException("The SID is not a user account of this PC.");
        }

        return parsed;
    }

    /// <summary>
    /// Checks the settings file path: named <c>folderlatch2.settings.json</c>, in one of <paramref name="allowedDirectories"/>,
    /// a plain file (not a link). Returns the full path.
    /// </summary>
    /// <exception cref="RecoveryRefusedException">Anything else.</exception>
    public static string ValidateSettingsPath(string settingsPath, IEnumerable<string> allowedDirectories)
    {
        ArgumentNullException.ThrowIfNull(allowedDirectories);
        if (string.IsNullOrWhiteSpace(settingsPath) || settingsPath.Any(char.IsControl) || settingsPath.StartsWith(@"\\", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(settingsPath))
        {
            throw new RecoveryRefusedException("The settings path is not a full local path.");
        }

        var full = Path.GetFullPath(settingsPath);
        var directory = Path.GetDirectoryName(full);
        if (!string.Equals(Path.GetFileName(full), SettingsStoreV3.FileName, StringComparison.OrdinalIgnoreCase)
            || directory is null
            || !allowedDirectories.Any(d => !string.IsNullOrWhiteSpace(d)
                                           && string.Equals(Path.GetFullPath(d).TrimEnd('\\', '/'), directory.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)))
        {
            throw new RecoveryRefusedException("This is not FolderLatch's settings file.");
        }

        return full;
    }

    /// <summary>
    /// Validates the input, then gives the in-scope objects (see the class summary) to <paramref name="user"/>. Turns on
    /// the backup and restore privileges when the token has them (elevated).
    /// </summary>
    /// <param name="listStore">The file names in a store; null = list it with backup semantics (needs the elevated token).
    /// Tests pass a listing they made themselves.</param>
    /// <exception cref="RecoveryRefusedException">Invalid settings file (nothing was changed).</exception>
    public static OwnershipReport Run(string settingsPath, SecurityIdentifier user, IEnumerable<string> allowedSettingsDirectories,
        Func<string, IEnumerable<string>>? listStore = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!Ownership.IsUserAccount(user))
        {
            throw new RecoveryRefusedException("The SID is not a user account of this PC.");
        }

        var settings = ReadSettings(ValidateSettingsPath(settingsPath, allowedSettingsDirectories));
        Ownership.EnableBackupAndRestore();
        listStore ??= store => Directory.EnumerateFiles(store, "*.origin", FolderRecovery.ListOptions).Select(f => Path.GetFileName(f));

        var counts = new Counts();
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in settings.Folders.Where(f => f.EffectiveStatus != FolderStatus.NotAdopted))
        {
            if (RecoveryPaths.StoreFor(entry.Path) is not { } store)
            {
                counts.Skipped++;
                continue;
            }

            if (!groups.TryGetValue(store, out var paths))
            {
                groups[store] = paths = [];
            }

            paths.Add(RecoveryPaths.Normalize(entry.Path)!);
        }

        foreach (var (store, paths) in groups)
        {
            RepairStore(store, paths, user, listStore, counts);
        }

        return new OwnershipReport(counts.Changed, counts.Unchanged, counts.Skipped, counts.Errors);
    }

    /// <summary>The settings file, parsed only (no migration, nothing written). Schema 3 and at most 10 folders.</summary>
    internal static LatchSettings ReadSettings(string settingsPath)
    {
        LatchSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<LatchSettings>(Utf8.GetString(Ownership.ReadSmallFile(settingsPath, MaxSettingsBytes)));
        }
        catch (Exception ex) when (ex is JsonException or IOException or Win32Exception or UnauthorizedAccessException or NotSupportedException)
        {
            throw new RecoveryRefusedException("The settings file can't be read.", ex);
        }

        if (settings is null || settings.SchemaVersion != LatchSettings.V3SchemaVersion || settings.Folders is null
            || settings.Folders.Count > FolderList.MaxFolders)
        {
            throw new RecoveryRefusedException("The settings file is not a FolderLatch 2.0 settings file.");
        }

        settings.Folders.RemoveAll(f => f is null);
        return settings;
    }

    private sealed class Counts
    {
        public int Changed;
        public int Unchanged;
        public int Skipped;
        public int Errors;

        public void Count(bool written)
        {
            if (written)
            {
                Changed++;
            }
            else
            {
                Unchanged++;
            }
        }
    }

    private static void RepairStore(string store, List<string> paths, SecurityIdentifier user, Func<string, IEnumerable<string>> listStore,
        Counts counts)
    {
        Dictionary<string, List<string>> origins;
        try
        {
            using (var handle = OpenChecked(store, isDirectory: true))
            {
                if (handle is null)
                {
                    counts.Skipped++;
                    return;
                }

                if (!VolumeInfo.IsLocalNtfs(store))
                {
                    counts.Skipped++;
                    return;
                }

                counts.Count(Ownership.SetOwner(handle, user));
            }

            origins = FolderRecovery.ReadOrigins(store, listStore(store), Ownership.ReadSmallFile);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            counts.Errors++;
            return;
        }

        foreach (var path in paths)
        {
            if (!origins.TryGetValue(path, out var ids) || ids.Count != 1)
            {
                counts.Skipped++; // none, or several: never guess
                continue;
            }

            try
            {
                RepairFolder(Path.Combine(store, ids[0]), user, counts);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
            {
                counts.Errors++;
            }
        }
    }

    private static void RepairFolder(string idFolder, SecurityIdentifier user, Counts counts)
    {
        using var hint = OpenChecked(idFolder, isDirectory: true);
        if (hint is null)
        {
            counts.Skipped++;
            return;
        }

        counts.Count(Ownership.SetOwner(hint, user));

        DenyRecord? record;
        try
        {
            record = DenyRecord.Parse(Utf8.GetString(Ownership.ReadSmallFile(idFolder + ".denies", MaxRecordBytes))
                .Split('\n').Select(l => l.TrimEnd('\r')));
        }
        catch (Win32Exception ex) when (FileIds.IsNotFound(ex))
        {
            return; // no record: no targets
        }

        var root = FileIds.GetFinalPath(hint);
        foreach (var target in record.Targets)
        {
            try
            {
                using var handle = Ownership.OpenByIdNoFollow(hint, target.FileId, writeOwner: true);
                var attributes = FileIds.TryGetAttributes(handle) ?? throw FileIds.LastError("Could not read the attributes");
                if (!JunctionLatch.IsInside(FileIds.GetFinalPath(handle), root)
                    || attributes.HasFlag(FileAttributes.ReparsePoint)
                    || (!attributes.HasFlag(FileAttributes.Directory) && Ownership.LinkCount(handle) != 1))
                {
                    counts.Skipped++; // outside the id folder (the ID names something else), a link, or a file with another name elsewhere
                    continue;
                }

                counts.Count(Ownership.SetOwner(handle, user));
            }
            catch (Win32Exception ex) when (FileIds.IsNotFound(ex))
            {
                counts.Skipped++; // deleted since it was recorded
            }
            catch (Win32Exception)
            {
                counts.Errors++;
            }
        }
    }

    /// <summary>
    /// Opens a store or id folder itself (no-follow) for WRITE_OWNER and checks it: a real folder, not a link, and its final
    /// path is exactly <paramref name="path"/> (so no junction on the way). Null if it is not there or fails a check.
    /// </summary>
    private static SafeFileHandle? OpenChecked(string path, bool isDirectory)
    {
        SafeFileHandle handle;
        try
        {
            handle = Ownership.OpenNoFollow(path, writeOwner: true);
        }
        catch (Win32Exception ex) when (FileIds.IsNotFound(ex))
        {
            return null;
        }

        var attributes = FileIds.TryGetAttributes(handle);
        if (attributes is not { } a || a.HasFlag(FileAttributes.ReparsePoint) || a.HasFlag(FileAttributes.Directory) != isDirectory
            || !string.Equals(FileIds.TryGetFinalPath(handle), path, StringComparison.OrdinalIgnoreCase))
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }
}
