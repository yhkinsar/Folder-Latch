using System.Text.Json;

namespace FolderLatch.Core;

/// <summary>
/// Loads and saves <see cref="LatchSettings"/> as JSON. Portable location (next to the exe) when writable,
/// else %LOCALAPPDATA%\FolderLatch. Saves are atomic (temp file + move).
/// </summary>
public sealed class SettingsStore
{
    public const string FileName = "folderlatch.settings.json";
    public const string AppDataFolderName = "FolderLatch";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public SettingsStore(string settingsPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        SettingsPath = Path.GetFullPath(settingsPath);
    }

    public string SettingsPath { get; }

    public string SettingsDirectory => Path.GetDirectoryName(SettingsPath)!;

    /// <summary>
    /// Picks the settings file: next to the exe if it already exists there or that folder is writable,
    /// else under <paramref name="localAppData"/>\FolderLatch.
    /// </summary>
    public static SettingsStore CreateDefault(string exeDirectory, string? localAppData = null)
    {
        var portable = Path.Combine(exeDirectory, FileName);
        if (File.Exists(portable) || IsWritable(exeDirectory))
        {
            return new SettingsStore(portable);
        }

        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new SettingsStore(Path.Combine(localAppData, AppDataFolderName, FileName));
    }

    /// <summary>Returns the stored settings, or null if the file does not exist.</summary>
    /// <exception cref="InvalidDataException">The file exists but cannot be parsed.</exception>
    public LatchSettings? Load()
    {
        if (!File.Exists(SettingsPath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(SettingsPath);
            var settings = JsonSerializer.Deserialize<LatchSettings>(json, JsonOptions)
                ?? throw new InvalidDataException("Settings file is empty.");

            // v0.1 files have a single FolderPath; it becomes the first entry of Folders (written on next save).
            settings.MigrateLegacy();
            return settings;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Settings file is damaged: {SettingsPath}", ex);
        }
    }

    /// <summary>Deletes the settings file (used when the last folder is removed). No error if it doesn't exist.</summary>
    public void Delete()
    {
        File.Delete(SettingsPath);
        File.Delete(SettingsPath + ".tmp");
    }

    /// <summary>Writes the settings atomically: temp file, then move over the old file.</summary>
    public void Save(LatchSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Directory.CreateDirectory(SettingsDirectory);

        var temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temp, SettingsPath, overwrite: true);
    }

    internal static bool IsWritable(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            var probe = Path.Combine(directory, $".folderlatch-write-test-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
