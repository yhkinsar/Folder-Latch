namespace FolderLatch.Core;

/// <summary>What one <see cref="JunctionLatch"/> lock or unlock did. For tests and diagnostics; the state comes from GetState.</summary>
public sealed class LatchReport
{
    /// <summary>True if the folder was already in the wanted state and nothing was read or written beyond GetState.</summary>
    public bool NothingToDo { get; internal init; }

    /// <summary>Targets the scanner returned for this folder (lock) or recorded targets (unlock).</summary>
    public int Targets { get; internal set; }

    /// <summary>Targets newly appended to the record.</summary>
    public int NewlyRecorded { get; internal set; }

    /// <summary>Per-file denies written (lock: added; unlock: removed).</summary>
    public int DeniesWritten { get; internal set; }

    /// <summary>Recorded targets that already had (lock) or no longer had (unlock) the deny.</summary>
    public int Unchanged { get; internal set; }

    /// <summary>Recorded targets whose file ID no longer exists (deleted since).</summary>
    public int Missing { get; internal set; }

    /// <summary>Recorded file IDs that now name something outside the id folder: never written.</summary>
    public int SkippedOutside { get; internal set; }

    /// <summary>
    /// File targets with more than one hard link (2.0.2, independent review L7): never recorded and never denied, because
    /// the deny would also block the file's other names outside the folder. Unlock still removes a deny that an older
    /// version wrote to one.
    /// </summary>
    public int SkippedHardLinks { get; internal set; }

    /// <summary>Recorded targets whose deny could not be written.</summary>
    public int Errors { get; internal set; }

    /// <summary>
    /// Lock: shortcut source files the scan could not read (e.g. a jump list held open with no sharing). When above 0 the
    /// record gets <c>scan incomplete &lt;n&gt;</c>, <c>state locked</c> is not written, and the next lock rescans.
    /// </summary>
    public int SkippedSources { get; internal set; }
}
