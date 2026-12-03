using System.Text;

namespace FolderLatch.Core;

/// <summary>
/// The matching rules of "Recover folders" (<see cref="FolderRecovery"/>, <see cref="OwnershipRepair"/>): which folder
/// paths count, how a settings path and an <c>&lt;id&gt;.origin</c> file are compared, and which store belongs to a path.
/// A match must be exact: same full path after normalization (<see cref="Path.GetFullPath(string)"/>, no trailing
/// separator), compared case-insensitively like Windows does. Nothing else is folded (no Unicode normalization, no short
/// names, no "close enough"): an origin that is not exactly the settings path is never used.
/// </summary>
public static class RecoveryPaths
{
    /// <summary>The largest origin file accepted (a path is at most 32,767 UTF-16 characters).</summary>
    public const int MaxOriginBytes = 32_767 * 3 + 2;

    private const string OriginExtension = ".origin";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// The normalized form of a latched folder's path: full path without a trailing separator. Null if it can't be a
    /// latched folder: empty, relative, a network or device path (<c>\\server</c>, <c>\\?\</c>), not on a drive letter, a
    /// drive root, a path with a control character, or a path inside a <c>.folderlatch-store</c>.
    /// </summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || !IsDriveLetterPath(path))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path).TrimEnd('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!IsDriveLetterPath(full + "\\") || Path.GetDirectoryName(full) is null
            || full.Split('\\').Any(s => s.Equals(JunctionLatch.StoreName, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return full;
    }

    /// <summary>True if both are valid folder paths (<see cref="Normalize"/>) and name the same folder, ignoring case.</summary>
    public static bool IsSameFolder(string? a, string? b) =>
        Normalize(a) is { } x && Normalize(b) is { } y && string.Equals(x, y, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>&lt;parent&gt;\.folderlatch-store</c> of a valid folder path, or null.</summary>
    public static string? StoreFor(string? path) =>
        Normalize(path) is { } full ? Path.Combine(Path.GetDirectoryName(full)!, JunctionLatch.StoreName) : null;

    /// <summary>
    /// The old path written in an origin file: strict UTF-8, one line (an optional final CR LF or LF), a valid folder path
    /// (<see cref="Normalize"/>). Null for anything else (empty, damaged, several lines, a byte order mark, a relative or
    /// network path, too long).
    /// </summary>
    public static string? ParseOrigin(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || bytes.Length > MaxOriginBytes)
        {
            return null;
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        if (text.EndsWith("\r\n", StringComparison.Ordinal))
        {
            text = text[..^2];
        }
        else if (text.EndsWith('\n'))
        {
            text = text[..^1];
        }

        return Normalize(text) is not null ? text : null;
    }

    /// <summary>True for <c>&lt;32 hex&gt;.origin</c> (any case), with the id in lower case.</summary>
    public static bool IsOriginFileName(string? name, out string id)
    {
        id = string.Empty;
        if (name is null || name.Length != 32 + OriginExtension.Length
            || !name.EndsWith(OriginExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = name[..32];
        if (!AdoptedFolder.IsValidId(candidate))
        {
            return false;
        }

        id = candidate.ToLowerInvariant();
        return true;
    }

    private static bool IsDriveLetterPath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
}
