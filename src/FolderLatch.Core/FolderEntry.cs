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

    /// <summary>
    /// v3 settings only: the store id, protected with DPAPI for the current user (<see cref="Dpapi.ProtectStoreId"/>,
    /// base64). Never the id in plain text. Null in v0.1–v1.0 files (and never written there).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; set; }

    /// <summary>v3 settings only: adoption status. Null in v0.1–v1.0 files (read as <see cref="FolderStatus.NotAdopted"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(JsonStringEnumConverter<FolderStatus>))]
    public FolderStatus? Status { get; set; }

    /// <summary><see cref="Status"/>, with a missing value read as <see cref="FolderStatus.NotAdopted"/>.</summary>
    [JsonIgnore]
    public FolderStatus EffectiveStatus => Status ?? FolderStatus.NotAdopted;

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

    /// <summary>The store id in plain text (memory only), or null if none is saved or this Windows account can't read it.</summary>
    public string? GetStoreId() => Dpapi.TryUnprotectStoreId(Id) is { } id && AdoptedFolder.IsValidId(id) ? id : null;

    /// <summary>Saves <paramref name="id"/> protected with DPAPI (in memory; the caller saves the settings).</summary>
    public void SetStoreId(string id)
    {
        if (!AdoptedFolder.IsValidId(id))
        {
            throw new ArgumentException("The store id must be 32 hex characters.", nameof(id));
        }

        Id = Dpapi.ProtectStoreId(id.ToLowerInvariant());
    }

    /// <summary>The v2 view of this folder, or null if no readable id is saved.</summary>
    public AdoptedFolder? ToAdoptedFolder() => GetStoreId() is { } id ? new AdoptedFolder(Path, id) : null;

    public FolderEntry Clone() => new(Path) { Id = Id, Status = Status };
}
