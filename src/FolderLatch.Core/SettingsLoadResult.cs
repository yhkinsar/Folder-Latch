namespace FolderLatch.Core;

/// <summary>Result of <see cref="SettingsLoader.Load"/>.</summary>
/// <param name="Settings">The settings, or null (no file, damaged or unreadable).</param>
/// <param name="Problem">What went wrong, if anything.</param>
/// <param name="Path">The file the problem is about (the v3 file, or the v0.1–v1.0 file it was reading).</param>
/// <param name="Error">The last exception.</param>
public sealed record SettingsLoadResult(LatchSettings? Settings, SettingsLoadProblem Problem, string? Path, Exception? Error);
