using System.Diagnostics;
using System.Security.AccessControl;

namespace FolderLatch.Core.Tests;

/// <summary>
/// A throw-away adopted-folder layout for scanner tests: <c>&lt;root&gt;\.folderlatch-store\&lt;id&gt;</c> (the real folder),
/// <c>&lt;root&gt;\Visible</c> (a junction to it, as while unlocked), <c>&lt;root&gt;\links</c> (synthetic shortcut sources)
/// and <c>&lt;root&gt;\outside</c>. Everything is deleted afterwards (the junction first, as a link only).
/// </summary>
internal sealed class ScannerTree : IDisposable
{
    public ScannerTree(string? baseDirectory = null)
    {
        Root = Path.Combine(baseDirectory ?? Path.Combine(Path.GetTempPath(), "FolderLatchTests"), Guid.NewGuid().ToString("N"));
        Real = Path.Combine(Root, ".folderlatch-store", Guid.NewGuid().ToString("N"));
        Visible = Path.Combine(Root, "Visible");
        Links = Path.Combine(Root, "links");
        Outside = Path.Combine(Root, "outside");
        Directory.CreateDirectory(Real);
        Directory.CreateDirectory(Links);
        Directory.CreateDirectory(Outside);
        CreateJunction(Visible, Real);
    }

    public string Root { get; }

    /// <summary>The real (store) folder: the root passed to the scanner.</summary>
    public string Real { get; }

    /// <summary>The old visible path: a junction to <see cref="Real"/>.</summary>
    public string Visible { get; }

    /// <summary>Source directory for synthetic shortcuts and jump lists.</summary>
    public string Links { get; }

    public string Outside { get; }

    /// <summary>Creates a file under the real folder; returns its real path.</summary>
    public string WriteFile(string relativePath, string content = "x")
    {
        var path = Path.Combine(Real, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public string InVisible(string relativePath) => Path.Combine(Visible, relativePath);

    public string LinkPath(string name) => Path.Combine(Links, name);

    /// <summary>Adds or removes the v2 id-folder deny (explicit, non-inherited Deny Everyone ReadData) on the real folder.</summary>
    public void SetRealDeny(bool deny)
    {
        var dir = new DirectoryInfo(Real);
        var security = dir.GetAccessControl(AccessControlSections.Access);
        var rule = new FileSystemAccessRule(Latch.Everyone, FileSystemRights.ReadData, InheritanceFlags.None, PropagationFlags.None,
            AccessControlType.Deny);
        if (deny)
        {
            security.AddAccessRule(rule);
        }
        else
        {
            security.RemoveAccessRuleSpecific(rule);
        }

        dir.SetAccessControl(security);
    }

    public static void CreateJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !Directory.Exists(link))
        {
            throw new InvalidOperationException("mklink /J failed: " + process.StandardError.ReadToEnd());
        }
    }

    public void Dispose()
    {
        try
        {
            SetRealDeny(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SystemException)
        {
            // Best effort; the delete below reports nothing either.
        }

        try
        {
            if (Directory.Exists(Visible))
            {
                Directory.Delete(Visible); // a junction: removes the link only
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave it for manual cleanup rather than hide the real test failure.
        }
    }
}
