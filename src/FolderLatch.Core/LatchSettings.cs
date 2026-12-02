using System.Text.Json.Serialization;

namespace FolderLatch.Core;

/// <summary>Persisted options. Holds a hash of the unlock code, never the code itself.</summary>
public sealed class LatchSettings
{
    public const string DefaultTrayName = "FolderLatch";
    public const int DefaultAutoLockMinutes = 15;
    public const int MaxAutoLockMinutes = 24 * 60;

    /// <summary>
    /// Format of <see cref="SettingsStore"/>'s file. 1 = v0.1 (single <see cref="FolderPath"/>), 2 = v0.2–v1.0
    /// (<see cref="Folders"/>).
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>
    /// Format of <see cref="SettingsStoreV3"/>'s file (lock v2): entries also carry <see cref="FolderEntry.Id"/> (DPAPI) and
    /// <see cref="FolderEntry.Status"/>.
    /// </summary>
    public const int V3SchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>The latched folders (one unlock code for all of them).</summary>
    public List<FolderEntry> Folders { get; set; } = [];

    /// <summary>
    /// v0.1 only: the single latched folder. <see cref="MigrateLegacy"/> moves it into <see cref="Folders"/>;
    /// it is never written again.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FolderPath { get; set; }

    /// <summary>Tray tooltip and window title.</summary>
    public string TrayName { get; set; } = DefaultTrayName;

    /// <summary>Lock automatically after this many minutes unlocked (per folder). 0 = off.</summary>
    public int AutoLockMinutes { get; set; } = DefaultAutoLockMinutes;

    public bool LockOnWindowsLock { get; set; } = true;

    public bool LockOnStart { get; set; } = true;

    public bool HotkeyEnabled { get; set; } = true;

    /// <summary>Lock shortcut as text, e.g. "Ctrl+Alt+L". Missing or invalid values fall back to the default.</summary>
    public string LockHotkey { get; set; } = Hotkey.DefaultLock.ToString();

    /// <summary>Base64 PBKDF2 salt.</summary>
    public string? CodeSalt { get; set; }

    /// <summary>Base64 PBKDF2 hash.</summary>
    public string? CodeHash { get; set; }

    public int CodeIterations { get; set; } = UnlockCode.DefaultIterations;

    [JsonIgnore]
    public bool HasCode => !string.IsNullOrEmpty(CodeSalt) && !string.IsNullOrEmpty(CodeHash);

    /// <summary>False when a code is stored but damaged (not base64, wrong length, bad iteration count).</summary>
    [JsonIgnore]
    public bool HasReadableCode
    {
        get
        {
            try
            {
                return GetCode() is not null;
            }
            catch (FormatException)
            {
                return false;
            }
        }
    }

    /// <summary>True when at least one folder and a code are set, i.e. setup has finished.</summary>
    [JsonIgnore]
    public bool IsConfigured => HasCode && FolderPaths.Any();

    /// <summary>Paths of all latched folders (empty entries skipped).</summary>
    [JsonIgnore]
    public IEnumerable<string> FolderPaths =>
        Folders.Where(f => !string.IsNullOrWhiteSpace(f.Path)).Select(f => f.Path);

    /// <summary>Tray name with a fallback for empty values.</summary>
    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(TrayName) ? DefaultTrayName : TrayName.Trim();

    /// <summary>The parsed lock shortcut; <see cref="Hotkey.DefaultLock"/> if the stored text is invalid.</summary>
    public Hotkey GetLockHotkey() => Hotkey.Parse(LockHotkey) ?? Hotkey.DefaultLock;

    /// <summary>
    /// Upgrades a v0.1 settings object in place: moves <see cref="FolderPath"/> into <see cref="Folders"/>.
    /// Returns true if anything changed.
    /// </summary>
    public bool MigrateLegacy() => MigrateLegacy(CurrentSchemaVersion);

    /// <summary>As <see cref="MigrateLegacy()"/>, then sets <see cref="SchemaVersion"/> to <paramref name="targetSchemaVersion"/>.</summary>
    internal bool MigrateLegacy(int targetSchemaVersion)
    {
        var changed = false;
        Folders ??= [];
        Folders.RemoveAll(f => f is null); // "Folders": [null] in a hand-edited file

        if (!string.IsNullOrWhiteSpace(FolderPath))
        {
            if (!Folders.Any(f => FolderList.IsSamePath(f.Path, FolderPath)))
            {
                Folders.Insert(0, new FolderEntry(FolderPath));
            }

            changed = true;
        }

        if (FolderPath is not null)
        {
            FolderPath = null;
            changed = true;
        }

        if (SchemaVersion != targetSchemaVersion)
        {
            SchemaVersion = targetSchemaVersion;
            changed = true;
        }

        return changed;
    }

    public void SetCode(UnlockCode code)
    {
        ArgumentNullException.ThrowIfNull(code);
        CodeSalt = Convert.ToBase64String(code.Salt);
        CodeHash = Convert.ToBase64String(code.Hash);
        CodeIterations = code.Iterations;
    }

    /// <summary>Returns the stored code hash, or null if none is set.</summary>
    public UnlockCode? GetCode() =>
        HasCode ? UnlockCode.FromStored(CodeSalt!, CodeHash!, CodeIterations) : null;

    /// <summary>Checks a code against the stored hash. False if no code is set.</summary>
    public bool VerifyCode(string? code) => GetCode()?.Verify(code) ?? false;

    /// <summary>Copy with its own folder list.</summary>
    public LatchSettings Clone()
    {
        var copy = (LatchSettings)MemberwiseClone();
        copy.Folders = Folders.Select(f => f.Clone()).ToList();
        return copy;
    }
}
