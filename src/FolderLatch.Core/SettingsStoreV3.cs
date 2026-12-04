using System.Text;
using System.Text.Json;

namespace FolderLatch.Core;

/// <summary>
/// The lock v2 settings file <c>folderlatch2.settings.json</c> (schema 3; docs/LOCK-V2-DESIGN.md sections 4 and 7):
/// the options and code hash as before, plus per folder the DPAPI-protected store id and the adoption status.
/// <para>
/// Next to the exe or in %LOCALAPPDATA%\FolderLatch (<see cref="CreateDefault"/>).
/// On the first <see cref="Load"/> without a v3 file, the v0.1–v1.0 file <c>folderlatch.settings.json</c> in the same
/// folder is read, written as v3 (every folder <see cref="FolderStatus.NotAdopted"/>) and then deleted. A new file name,
/// because v1.0 would drop the unknown fields (store ids) if it ever saved this file; v1.0 finds no settings and fails
/// safe (Setup; <c>--lock</c> exits with 2).
/// </para>
/// Saves are atomic (temp file flushed to disk, then moved over the old file), so a status written before a disk step
/// survives a crash.
/// </summary>
public sealed class SettingsStoreV3
{
    public const string FileName = "folderlatch2.settings.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public SettingsStoreV3(string settingsPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        SettingsPath = Path.GetFullPath(settingsPath);
    }

    public string SettingsPath { get; }

    public string SettingsDirectory => Path.GetDirectoryName(SettingsPath)!;

    /// <summary>The v0.1–v1.0 file in the same folder (read once for migration, then deleted).</summary>
    public string LegacySettingsPath => Path.Combine(SettingsDirectory, SettingsStore.FileName);

    /// <summary>
    /// Picks the settings folder (2.0.2, independent review M4), first match wins: (1) next to the exe if a v3 or a v1 file
    /// is already there; (2) <paramref name="localAppData"/>\FolderLatch if a v3 or a v1 file is already there (a new exe in
    /// a writable folder keeps using the settings an earlier copy wrote there); (3) next to the exe if that folder is
    /// writable; (4) <paramref name="localAppData"/>\FolderLatch.
    /// </summary>
    public static SettingsStoreV3 CreateDefault(string exeDirectory, string? localAppData = null)
    {
        var portable = Path.Combine(exeDirectory, FileName);
        if (HasSettingsFile(exeDirectory))
        {
            return new SettingsStoreV3(portable);
        }

        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Path.Combine(localAppData, SettingsStore.AppDataFolderName);
        if (!HasSettingsFile(appData) && SettingsStore.IsWritable(exeDirectory))
        {
            return new SettingsStoreV3(portable);
        }

        return new SettingsStoreV3(Path.Combine(appData, FileName));
    }

    /// <summary>True if <paramref name="directory"/> holds a v3 or a v0.1–v1.0 settings file.</summary>
    private static bool HasSettingsFile(string directory) =>
        File.Exists(Path.Combine(directory, FileName)) || File.Exists(Path.Combine(directory, SettingsStore.FileName));

    /// <summary>
    /// Returns the v3 settings; migrates the v0.1–v1.0 file if there is no v3 file yet; null if neither exists.
    /// A v1 file left next to an existing v3 file (crash between writing v3 and deleting v1) is deleted, unless it is
    /// newer than the v3 file (an older FolderLatch wrote it after a downgrade): then it is left alone and ignored.
    /// </summary>
    /// <exception cref="InvalidDataException">A file exists but cannot be parsed, or it was written by a newer version.</exception>
    public LatchSettings? Load()
    {
        if (File.Exists(SettingsPath))
        {
            var settings = Parse(SettingsPath);
            if (settings.SchemaVersion > LatchSettings.V3SchemaVersion)
            {
                throw new InvalidDataException($"Settings file was written by a newer FolderLatch: {SettingsPath}");
            }

            settings.MigrateLegacy(LatchSettings.V3SchemaVersion);
            TryCleanUp(DeleteLegacyIfNotNewer); // best effort: a leftover v1 file never stops the app (tried again next start)
            return settings;
        }

        if (!File.Exists(LegacySettingsPath))
        {
            return null;
        }

        // v0.1 / v0.2 / v1.0 file: read with the old rules (v0.1 FolderPath → Folders), then convert.
        var legacy = new SettingsStore(LegacySettingsPath).Load() ?? throw new InvalidDataException("Settings file is empty.");
        legacy.MigrateLegacy(LatchSettings.V3SchemaVersion);
        foreach (var entry in legacy.Folders)
        {
            entry.Id = null;
            entry.Status = FolderStatus.NotAdopted;
        }

        // Best effort (2.0.2): the v1 file was read; if the v3 file can't be written or the v1 file can't be deleted now,
        // the app still starts with these settings (the next save writes v3; the v1 file is deleted at a later start).
        TryCleanUp(() =>
        {
            Save(legacy);
            DeleteLegacy();
        });
        return legacy;
    }

    private static void TryCleanUp(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for a later start.
        }
    }

    /// <summary>
    /// Writes the settings atomically as schema 3. Writes nothing when the file already holds exactly these settings
    /// (Settings → Save without a change, repeated saves of the same state): the app writes only on real changes.
    /// </summary>
    public void Save(LatchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.SchemaVersion = LatchSettings.V3SchemaVersion;
        var bytes = Utf8.GetBytes(JsonSerializer.Serialize(settings, JsonOptions));
        if (IsUnchanged(bytes))
        {
            return;
        }

        Directory.CreateDirectory(SettingsDirectory);

        var temp = SettingsPath + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, SettingsPath, overwrite: true);
    }

    private bool IsUnchanged(byte[] bytes)
    {
        try
        {
            var info = new FileInfo(SettingsPath);
            return info.Exists && info.Length == bytes.Length && File.ReadAllBytes(SettingsPath).AsSpan().SequenceEqual(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // write it
        }
    }

    /// <summary>Where <see cref="SetAsideDamaged"/> keeps a damaged v3 file: <c>folderlatch2.settings.damaged.json</c>.</summary>
    public string DamagedPath => Path.Combine(SettingsDirectory, Path.GetFileNameWithoutExtension(FileName) + ".damaged.json");

    /// <summary>Where <see cref="SetAsideDamaged"/> keeps a damaged v0.1–v1.0 file: <c>folderlatch.settings.damaged.json</c>.</summary>
    public string LegacyDamagedPath =>
        Path.Combine(SettingsDirectory, Path.GetFileNameWithoutExtension(SettingsStore.FileName) + ".damaged.json");

    /// <summary>
    /// Before Setup's first save over settings that could not be read (independent review L17): renames the v3 file (or,
    /// if there is none, the v0.1–v1.0 file) to <see cref="DamagedPath"/> (<see cref="LegacyDamagedPath"/>), so the damaged
    /// file is kept for the owner and RECOVERY. An older damaged copy is never overwritten (2.0.2): a different one goes to
    /// the next free name <c>….damaged-2.json</c>, <c>-3</c>, …; an identical one is kept and the current file deleted.
    /// Returns the kept copy, or null if there was no file.
    /// </summary>
    /// <exception cref="IOException">The file could not be renamed (nothing was lost; Setup must not save over it).</exception>
    public string? SetAsideDamaged()
    {
        var (source, first) = File.Exists(SettingsPath) ? (SettingsPath, DamagedPath)
            : File.Exists(LegacySettingsPath) ? (LegacySettingsPath, LegacyDamagedPath)
            : (null, null);
        if (source is null || first is null)
        {
            return null;
        }

        var bytes = File.ReadAllBytes(source);
        for (var n = 1; ; n++)
        {
            var target = n == 1 ? first : Path.Combine(SettingsDirectory, $"{Path.GetFileNameWithoutExtension(first)}-{n}.json");
            if (!File.Exists(target))
            {
                File.Move(source, target, overwrite: false);
                return target;
            }

            if (File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
            {
                File.Delete(source); // the same bytes are already kept
                return target;
            }
        }
    }

    /// <summary>
    /// The damaged copies kept by <see cref="SetAsideDamaged"/> (v3 and v0.1–v1.0, every number). They hold folder paths
    /// in plain text and an old code hash.
    /// </summary>
    public IReadOnlyList<string> DamagedCopies()
    {
        if (!Directory.Exists(SettingsDirectory))
        {
            return [];
        }

        var v3 = Path.GetFileNameWithoutExtension(DamagedPath);
        var v1 = Path.GetFileNameWithoutExtension(LegacyDamagedPath);
        return Directory.EnumerateFiles(SettingsDirectory, "*.json")
            .Where(f => IsCopyName(Path.GetFileNameWithoutExtension(f), v3) || IsCopyName(Path.GetFileNameWithoutExtension(f), v1))
            .ToList();

        static bool IsCopyName(string name, string stem) =>
            string.Equals(name, stem, StringComparison.OrdinalIgnoreCase)
            || (name.StartsWith(stem + "-", StringComparison.OrdinalIgnoreCase) && name.Length > stem.Length + 1
                && name.AsSpan(stem.Length + 1).IndexOfAnyExceptInRange('0', '9') < 0); // digits only, like the script
    }

    /// <summary>Deletes the settings (used when the last folder is removed), and a leftover v1 file. No error if missing.</summary>
    public void Delete()
    {
        File.Delete(SettingsPath);
        File.Delete(SettingsPath + ".tmp");
        DeleteLegacy();
    }

    /// <summary>Deletes every <see cref="DamagedCopies"/> (the last folder was removed in Settings). No error if there is none.</summary>
    public void DeleteDamagedCopies()
    {
        foreach (var copy in DamagedCopies())
        {
            File.Delete(copy);
        }
    }

    private static LatchSettings Parse(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<LatchSettings>(File.ReadAllText(path), JsonOptions)
                   ?? throw new InvalidDataException("Settings file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Settings file is damaged: {path}", ex);
        }
    }

    private void DeleteLegacyIfNotNewer()
    {
        if (File.Exists(LegacySettingsPath) && File.GetLastWriteTimeUtc(LegacySettingsPath) <= File.GetLastWriteTimeUtc(SettingsPath))
        {
            DeleteLegacy();
        }
    }

    private void DeleteLegacy()
    {
        File.Delete(LegacySettingsPath);
        File.Delete(LegacySettingsPath + ".tmp");
    }
}
