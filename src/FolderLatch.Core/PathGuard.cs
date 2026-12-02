namespace FolderLatch.Core;

/// <summary>
/// Rejects folders that must never be latched: relative or network paths, drive roots, and any folder that
/// is or contains a protected folder (Windows, Program Files, the user profile, the app's own folders, ...).
/// </summary>
public sealed class PathGuard
{
    private readonly List<string> _protected;

    public PathGuard(IEnumerable<string?> protectedPaths)
    {
        _protected = protectedPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p))
            .Select(p => Normalize(p!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<string> ProtectedPaths => _protected;

    /// <summary>System folders plus the app folder and settings folder.</summary>
    public static PathGuard CreateDefault(string? appDirectory, string? settingsDirectory)
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

        return new PathGuard(
        [
            F(Environment.SpecialFolder.Windows),
            F(Environment.SpecialFolder.System),
            F(Environment.SpecialFolder.SystemX86),
            F(Environment.SpecialFolder.ProgramFiles),
            F(Environment.SpecialFolder.ProgramFilesX86),
            F(Environment.SpecialFolder.CommonApplicationData),
            F(Environment.SpecialFolder.UserProfile),
            F(Environment.SpecialFolder.LocalApplicationData),
            F(Environment.SpecialFolder.ApplicationData),
            F(Environment.SpecialFolder.Desktop),
            F(Environment.SpecialFolder.DesktopDirectory),
            F(Environment.SpecialFolder.MyDocuments),
            Environment.GetEnvironmentVariable("SystemRoot"),
            Environment.GetEnvironmentVariable("ProgramW6432"),
            appDirectory,
            settingsDirectory,
        ]);
    }

    /// <summary>Returns null if the folder may be latched, else a reason suitable for the UI.</summary>
    public string? Check(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Choose a folder.";
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            return "Network and device paths are not supported. Choose a folder on a local NTFS drive.";
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return @"Use a full path such as D:\Private.";
        }

        string full;
        try
        {
            full = Normalize(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "The path is not valid.";
        }

        var root = Path.GetPathRoot(full);
        if (root is null || string.Equals(root.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase))
        {
            return "A whole drive can't be latched. Choose a folder.";
        }

        foreach (var p in _protected)
        {
            if (IsSameOrAncestor(full, p))
            {
                return $"This folder is or contains a system or app folder ({p}) and can't be latched.";
            }
        }

        return null;
    }

    public bool IsAllowed(string? path) => Check(path) is null;

    /// <summary>Full path without a trailing separator (a drive root becomes "C:").</summary>
    internal static string Normalize(string path) => Path.GetFullPath(path).TrimEnd('\\', '/');

    private static bool IsSameOrAncestor(string candidate, string protectedPath) =>
        string.Equals(candidate, protectedPath, StringComparison.OrdinalIgnoreCase)
        || protectedPath.StartsWith(candidate + "\\", StringComparison.OrdinalIgnoreCase);
}
