using System.Text.Json.Serialization;

namespace FolderLatch.Core;

/// <summary>One latched folder in <see cref="LatchSettings.Folders"/>.</summary>
public sealed class FolderEntry
{
    public FolderEntry()
    {
    }

    public FolderEntry(string path) => Path = path;

    /// <summary>Full path of the folder.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>The folder's own name, e.g. "Photos" for D:\Private\Photos. No custom labels by design.</summary>
    [JsonIgnore]
    public string Name
    {
        get
        {
            var trimmed = Path.TrimEnd('\\', '/');
            var name = System.IO.Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? trimmed : name;
        }
    }

    public FolderEntry Clone() => new(Path);
}
