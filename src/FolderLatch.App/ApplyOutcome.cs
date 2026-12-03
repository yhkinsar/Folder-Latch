namespace FolderLatch.App;

/// <summary>Result of a <see cref="SettingsChange"/>.</summary>
/// <param name="Errors">One line per folder that could not be added or removed (names are fine: Settings needs the code).</param>
/// <param name="Unconfigured">The last folder was removed and the settings file deleted.</param>
/// <param name="SaveError">The settings could not be written or deleted, or null.</param>
internal sealed record ApplyOutcome(IReadOnlyList<string> Errors, bool Unconfigured, string? SaveError);
