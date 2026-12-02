namespace FolderLatch.Core.Tests;

/// <summary>A throw-away folder under %TEMP% that is always unlocked and deleted afterwards.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "FolderLatchTests", Guid.NewGuid().ToString("N"));
        Private = Path.Combine(Root, "Private");
        Directory.CreateDirectory(Private);
    }

    /// <summary>Parent folder (never latched).</summary>
    public string Root { get; }

    /// <summary>The folder the tests latch.</summary>
    public string Private { get; }

    public string WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(Private, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Private) && !File.GetAttributes(Private).HasFlag(FileAttributes.ReparsePoint))
            {
                Latch.Unlock(Private);
            }

            RemoveV2Denies(Root);

            // Remove junctions as links first: .NET's recursive delete treats a junction like a volume mount point
            // (DeleteVolumeMountPoint), which fails with access denied.
            foreach (var link in Directory.EnumerateDirectories(Root, "*", new EnumerationOptions { AttributesToSkip = 0 }))
            {
                if (File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint))
                {
                    Directory.Delete(link);
                }
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Leave it for manual cleanup (see docs/RECOVERY.md) rather than hide the real test failure.
        }
    }

    /// <summary>Removes every v2 deny (store, id folders, targets) below <paramref name="folder"/>, top-down.</summary>
    internal static void RemoveV2Denies(string folder)
    {
        DenyAce.Set(folder, DenyAce.FolderMask, add: false);
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*",
                     new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }

            if (entry.Attributes.HasFlag(FileAttributes.Directory))
            {
                RemoveV2Denies(entry.FullName);
            }
            else
            {
                DenyAce.Set(entry.FullName, DenyAce.FileMask, add: false);
            }
        }
    }
}
