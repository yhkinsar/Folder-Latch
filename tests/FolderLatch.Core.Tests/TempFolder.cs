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
            if (Directory.Exists(Private))
            {
                Latch.Unlock(Private);
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave it for manual cleanup (see docs/RECOVERY.md) rather than hide the real test failure.
        }
    }
}
