using System.Globalization;
using System.Text;

namespace FolderLatch.Core;

/// <summary>
/// The write-ahead deny record <c>&lt;store&gt;\&lt;id&gt;.denies</c>: UTF-8 lines, append-only, every append flushed to disk
/// before the caller writes any deny. Format (docs/LOCK-V2-DESIGN.md section 4; RECOVERY reads it with <c>for /f</c>):
/// <code>
/// FLDENY 1
/// volume \\?\Volume{...}\
/// state locking
/// T F 00000000000000000000000000012a4f D:\.folderlatch-store\&lt;id&gt;\photos\a.jpg
/// T D 0000000000000000000000000000b311 D:\.folderlatch-store\&lt;id&gt;\videos
/// state locked
/// </code>
/// Unknown or damaged lines (e.g. a line cut off by a crash) are ignored when read.
/// </summary>
public sealed class DenyRecord
{
    public const string Header = "FLDENY 1";
    public const string Locking = "locking";
    public const string Locked = "locked";
    public const string Unlocking = "unlocking";

    /// <summary>Prefix of the line written when a lock's scan skipped unreadable sources: <c>scan incomplete &lt;n&gt;</c>.</summary>
    public const string ScanIncompletePrefix = "scan incomplete ";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private DenyRecord(string? volume, string? lastState, IReadOnlyList<RecordedTarget> targets, int? scanIncomplete)
    {
        Volume = volume;
        LastState = lastState;
        Targets = targets;
        ScanIncomplete = scanIncomplete;
    }

    /// <summary>The volume GUID path written when the record was created. A hint only: a mismatch never blocks unlock.</summary>
    public string? Volume { get; }

    /// <summary>The last <c>state</c> line, or null if none.</summary>
    public string? LastState { get; }

    /// <summary>Every recorded target, first occurrence of each file ID only.</summary>
    public IReadOnlyList<RecordedTarget> Targets { get; }

    /// <summary>
    /// The number of skipped sources from a <c>scan incomplete &lt;n&gt;</c> line written after the last <c>state</c> line,
    /// or null if there is none. Diagnostics only: the state stays <c>locking</c>, so the next lock rescans.
    /// </summary>
    public int? ScanIncomplete { get; }

    /// <summary>
    /// Reads a record. Null if the file does not exist. Shares read, write and delete, so it never fails because another
    /// thread or process is appending (a line still being written is ignored like a cut-off one).
    /// </summary>
    public static DenyRecord? Read(string recordPath)
    {
        if (FileIds.IsMissing(recordPath))
        {
            return null; // the usual case while unlocked: no first-chance exception
        }

        var lines = new List<string>();
        try
        {
            using var stream = new FileStream(recordPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        return Parse(lines);
    }

    /// <summary>Parses the lines of a record (unknown or damaged lines are ignored).</summary>
    internal static DenyRecord Parse(IEnumerable<string> lines)
    {
        string? volume = null, state = null;
        int? incomplete = null;
        var targets = new List<RecordedTarget>();
        var seen = new HashSet<UInt128>();
        foreach (var line in lines)
        {
            if (line.StartsWith("volume ", StringComparison.Ordinal))
            {
                volume ??= line[7..];
            }
            else if (line.StartsWith("state ", StringComparison.Ordinal))
            {
                state = line[6..];
                incomplete = null;
            }
            else if (line.StartsWith(ScanIncompletePrefix, StringComparison.Ordinal)
                     && int.TryParse(line.AsSpan(ScanIncompletePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                incomplete = n;
            }
            else if (TryParseTarget(line, out var target) && seen.Add(target.FileId))
            {
                targets.Add(target);
            }
        }

        return new DenyRecord(volume, state, targets, incomplete);
    }

    /// <summary>Appends a <c>state</c> line (creating the record with its header if needed) and flushes it to disk.</summary>
    public static void AppendState(string recordPath, string volume, string state)
    {
        if (string.IsNullOrWhiteSpace(state) || state.Contains('\n') || state.Contains('\r'))
        {
            throw new ArgumentException("Invalid state.", nameof(state));
        }

        Append(recordPath, volume, ["state " + state]);
    }

    /// <summary>Appends <c>scan incomplete &lt;n&gt;</c> (creating the record if needed) and flushes it to disk.</summary>
    public static void AppendScanIncomplete(string recordPath, string volume, int skippedSources)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(skippedSources);
        Append(recordPath, volume, [ScanIncompletePrefix + skippedSources.ToString(CultureInfo.InvariantCulture)]);
    }

    /// <summary>Appends target lines (creating the record with its header if needed) and flushes them to disk.</summary>
    public static void AppendTargets(string recordPath, string volume, IEnumerable<RecordedTarget> targets) =>
        Append(recordPath, volume, targets.Select(FormatTarget).ToList());

    internal static string FormatTarget(RecordedTarget target) =>
        string.Create(CultureInfo.InvariantCulture,
            $"T {(target.IsDirectory ? 'D' : 'F')} {target.FileId:x32} {target.Path.Replace('\r', ' ').Replace('\n', ' ')}");

    internal static bool TryParseTarget(string line, out RecordedTarget target)
    {
        target = null!;
        var parts = line.Split(' ', 4);
        if (parts.Length != 4 || parts[0] != "T" || parts[1] is not ("F" or "D") || parts[2].Length != 32
            || !UInt128.TryParse(parts[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id))
        {
            return false;
        }

        target = new RecordedTarget(id, parts[1] == "D", parts[3]);
        return true;
    }

    private static void Append(string recordPath, string volume, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        using var stream = new FileStream(recordPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        var text = new StringBuilder();
        if (stream.Length == 0)
        {
            text.Append(Header).Append("\r\n").Append("volume ").Append(volume).Append("\r\n");
        }
        else
        {
            // A line cut off by a crash must not swallow the next one.
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
            {
                text.Append("\r\n");
            }
        }

        foreach (var line in lines)
        {
            text.Append(line).Append("\r\n");
        }

        stream.Seek(0, SeekOrigin.End);
        var bytes = Utf8.GetBytes(text.ToString());
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }
}
