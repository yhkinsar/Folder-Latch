using System.Security.Cryptography;

namespace FolderLatch.Core;

/// <summary>
/// A folder under lock v2: the old path the owner chose and its store id. The real folder lives in
/// <c>&lt;parent&gt;\.folderlatch-store\&lt;id&gt;</c> (docs/LOCK-V2-DESIGN.md, words table).
/// </summary>
public sealed record AdoptedFolder
{
    /// <param name="path">The old path (full path).</param>
    /// <param name="id">32 hex characters (store id).</param>
    /// <exception cref="ArgumentException">Not a full path below a drive root, or not a valid id.</exception>
    public AdoptedFolder(string path, string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!System.IO.Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("A full path is needed.", nameof(path));
        }

        if (!IsValidId(id))
        {
            throw new ArgumentException("The store id must be 32 hex characters.", nameof(id));
        }

        Path = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        Parent = System.IO.Path.GetDirectoryName(Path)
                 ?? throw new ArgumentException("A whole drive can't be latched.", nameof(path));
        Id = id.ToLowerInvariant();
    }

    /// <summary>The old path: a junction while unlocked, absent while locked.</summary>
    public string Path { get; }

    /// <summary>The store id (32 lowercase hex characters).</summary>
    public string Id { get; }

    /// <summary>The folder that holds the old path and the store.</summary>
    public string Parent { get; }

    /// <summary><c>&lt;parent&gt;\.folderlatch-store</c>.</summary>
    public string Store => System.IO.Path.Combine(Parent, JunctionLatch.StoreName);

    /// <summary>The real folder, <c>&lt;store&gt;\&lt;id&gt;</c>.</summary>
    public string IdFolder => System.IO.Path.Combine(Store, Id);

    /// <summary>The deny record, <c>&lt;store&gt;\&lt;id&gt;.denies</c>.</summary>
    public string RecordPath => System.IO.Path.Combine(Store, Id + ".denies");

    /// <summary>The origin file, <c>&lt;store&gt;\&lt;id&gt;.origin</c> (old path in plain text, for recovery).</summary>
    public string OriginPath => System.IO.Path.Combine(Store, Id + ".origin");

    /// <summary>A new entry with a random id. Nothing is written to disk.</summary>
    public static AdoptedFolder CreateNew(string path) =>
        new(path, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant());

    public static bool IsValidId(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigit);
}
