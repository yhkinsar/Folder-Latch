namespace FolderLatch.Core;

/// <summary>Persisted options. Holds a hash of the unlock code, never the code itself.</summary>
public sealed class LatchSettings
{
    public const string DefaultTrayName = "FolderLatch";
    public const int DefaultAutoLockMinutes = 15;
    public const int MaxAutoLockMinutes = 24 * 60;

    /// <summary>Full path of the latched folder, or null before setup.</summary>
    public string? FolderPath { get; set; }

    /// <summary>Tray tooltip and window title.</summary>
    public string TrayName { get; set; } = DefaultTrayName;

    /// <summary>Lock automatically after this many minutes unlocked. 0 = off.</summary>
    public int AutoLockMinutes { get; set; } = DefaultAutoLockMinutes;

    public bool LockOnWindowsLock { get; set; } = true;

    public bool LockOnStart { get; set; } = true;

    public bool HotkeyEnabled { get; set; } = true;

    /// <summary>Lock shortcut as text, e.g. "Ctrl+Alt+L". Missing or invalid values fall back to the default.</summary>
    public string LockHotkey { get; set; } = Hotkey.DefaultLock.ToString();

    /// <summary>The parsed lock shortcut; <see cref="Hotkey.DefaultLock"/> if the stored text is invalid.</summary>
    public Hotkey GetLockHotkey() => Hotkey.Parse(LockHotkey) ?? Hotkey.DefaultLock;

    /// <summary>Base64 PBKDF2 salt.</summary>
    public string? CodeSalt { get; set; }

    /// <summary>Base64 PBKDF2 hash.</summary>
    public string? CodeHash { get; set; }

    public int CodeIterations { get; set; } = UnlockCode.DefaultIterations;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasCode => !string.IsNullOrEmpty(CodeSalt) && !string.IsNullOrEmpty(CodeHash);

    /// <summary>True when a folder and code are set, i.e. setup has finished.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsConfigured => HasCode && !string.IsNullOrWhiteSpace(FolderPath);

    /// <summary>Tray name with a fallback for empty values.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(TrayName) ? DefaultTrayName : TrayName.Trim();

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

    public LatchSettings Clone() => (LatchSettings)MemberwiseClone();
}
