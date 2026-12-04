namespace FolderLatch.Core;

/// <summary>Why <see cref="SettingsLoader.Load"/> returned no usable settings.</summary>
public enum SettingsLoadProblem
{
    /// <summary>Loaded (or there is no settings file at all).</summary>
    None,

    /// <summary>The file was read but can't be understood (invalid JSON or data, a damaged code): Setup may set it aside.</summary>
    Damaged,

    /// <summary>The file could not be read (in use, access denied), also after a few tries: it may be intact, never set aside.</summary>
    Unreadable,
}
