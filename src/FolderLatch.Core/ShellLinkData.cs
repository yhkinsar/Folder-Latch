namespace FolderLatch.Core;

/// <summary>What a shell link says about its target, parsed from bytes only (nothing is opened or resolved).</summary>
/// <param name="LinkInfoPath">Local base path (+ suffix) from the LinkInfo structure.</param>
/// <param name="IdList">The raw LinkTargetIDList (without its size field), or null.</param>
/// <param name="EnvironmentPath">Expanded target from an EnvironmentVariableDataBlock.</param>
/// <param name="IsNetwork">The LinkInfo names a network share.</param>
/// <param name="DroidObject">Current object ID from the TrackerDataBlock (distributed link tracking).</param>
/// <param name="BirthObject">Birth object ID from the TrackerDataBlock.</param>
/// <param name="Length">Bytes the link occupies from its header to its terminal block.</param>
internal sealed record ShellLinkData(
    string? LinkInfoPath,
    byte[]? IdList,
    string? EnvironmentPath,
    bool IsNetwork,
    Guid? DroidObject,
    Guid? BirthObject,
    int Length)
{
    private string? _idListPath;
    private bool _idListConverted;

    /// <summary>File-system path of the IDList (converted on first use: the shell call costs ~0.25 ms).</summary>
    public string? IdListPath
    {
        get
        {
            if (!_idListConverted)
            {
                _idListPath = IdList is { Length: >= 2 } ? ScannerNative.PathFromIdList(IdList) : null;
                _idListConverted = true;
            }

            return _idListPath;
        }
    }

    /// <summary>
    /// Distinct non-empty stored paths. The IDList path is only used when there is no LinkInfo path: both are written
    /// from the same target by the shell, and converting the IDList is most of the parse cost.
    /// </summary>
    public IEnumerable<string> Paths() =>
        new[] { LinkInfoPath, EnvironmentPath, LinkInfoPath is null ? IdListPath : null }
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Distinct non-empty tracker object IDs.</summary>
    public IEnumerable<Guid> ObjectIds() =>
        new[] { DroidObject, BirthObject }
            .Where(g => g is { } v && v != Guid.Empty)
            .Select(g => g!.Value)
            .Distinct();
}
