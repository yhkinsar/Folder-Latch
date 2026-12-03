using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace FuncTest;

/// <summary>Independent disk checks (plain .NET, not FolderLatch.Core): junction, deny entries, listability, counts.</summary>
internal static class Disk
{
    private static readonly SecurityIdentifier Everyone = new(WellKnownSidType.WorldSid, null);

    /// <summary>id folder per old path, learned while the folder was unlocked (junction target).</summary>
    public static readonly Dictionary<string, string> IdFolders = new(StringComparer.OrdinalIgnoreCase);

    public static string StoreOf(string folder) => Path.Combine(Path.GetDirectoryName(folder)!, ".folderlatch-store");

    public static FileAttributes? Attr(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool Exists(string path) => Attr(path) is not null;

    public static bool IsJunction(string path) => Attr(path) is { } a && a.HasFlag(FileAttributes.ReparsePoint);

    public static string? JunctionTarget(string path)
    {
        try
        {
            return new DirectoryInfo(path).LinkTarget;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Explicit (and inherited) Deny Everyone entries: "flags" text, empty when none. "unreadable" if the ACL can't be read.</summary>
    public static string Denies(string path)
    {
        try
        {
            var dir = Directory.Exists(path);
            FileSystemSecurity sec = dir ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
            var rules = sec.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Equals(Everyone))
                .Select(r => $"{(r.IsInherited ? "inh" : "exp")}:0x{(int)r.FileSystemRights:X}:{r.InheritanceFlags}")
                .ToList();
            return string.Join(";", rules);
        }
        catch (UnauthorizedAccessException)
        {
            return "unreadable";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return "error:" + ex.GetType().Name;
        }
    }

    /// <summary>An explicit, non-inherited Deny Everyone with ReadData (List folder) — the v2 id-folder / store deny.</summary>
    public static bool HasReadDeny(string path) =>
        Denies(path).Split(';').Any(d => d.StartsWith("exp:", StringComparison.Ordinal) && d.EndsWith(":None", StringComparison.Ordinal)
                                         && (Convert.ToInt32(d.Split(':')[1], 16) & 1) != 0);

    /// <summary>True if the folder can be listed.</summary>
    public static bool Listable(string path)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool CanRead(string file)
    {
        try
        {
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            f.ReadByte();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static string ReadError(string file)
    {
        try
        {
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            f.ReadByte();
            return "read";
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }

    /// <summary>"Unlocked" (our junction, id folder listable), "Locked" (absent, store unlistable), else a description.</summary>
    public static string State(string folder)
    {
        var store = StoreOf(folder);
        if (IsJunction(folder))
        {
            var t = JunctionTarget(folder);
            if (t is not null && t.StartsWith(store + "\\", StringComparison.OrdinalIgnoreCase))
            {
                IdFolders[folder] = t;
                var idDeny = Denies(t);
                return idDeny.Length == 0 && Listable(folder) ? "Unlocked" : "Junction+deny(" + idDeny + ")";
            }

            return "JunctionElsewhere(" + t + ")";
        }

        if (Exists(folder))
        {
            var d = Denies(folder);
            return d.Length > 0 ? "RealFolder+deny(" + d + ")" : "RealFolder";
        }

        if (!Exists(store))
        {
            return "Absent,no-store";
        }

        var storeOk = !Listable(store);
        if (IdFolders.TryGetValue(folder, out var id))
        {
            var idDeny = Denies(id);
            var listable = Listable(id);
            if (!Exists(id))
            {
                return "Absent,id-missing";
            }

            return storeOk && !listable && HasReadDeny(id) ? "Locked" : $"Absent(store-unlistable={storeOk},id-listable={listable},id-deny={idDeny})";
        }

        return storeOk ? "Locked" : "Absent,store-listable";
    }

    public static string States() => string.Join("; ", App.Folders.Select(f => $"{Path.GetFileName(f)}={State(f)}"));

    public static bool AllState(string s) => App.Folders.All(f => State(f) == s);

    /// <summary>Settings Status per folder ("Adopted", ...), from the v3 file.</summary>
    public static Dictionary<string, string> SettingsStatus()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(App.Settings))
        {
            return d;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(App.Settings));
            foreach (var f in doc.RootElement.GetProperty("Folders").EnumerateArray())
            {
                var p = f.GetProperty("Path").GetString() ?? "";
                d[p] = f.TryGetProperty("Status", out var s) ? s.GetString() ?? "" : "(none)";
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            d["error"] = ex.Message;
        }

        return d;
    }

    public static string StatusText() => string.Join("; ", SettingsStatus().Select(kv => $"{Path.GetFileName(kv.Key)}={kv.Value}"));

    /// <summary>Counts files and folders (not following junctions) under a listable folder.</summary>
    public static (long Files, long Dirs, long Errors) Count(string root)
    {
        long files = 0, dirs = 0, errors = 0;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            try
            {
                foreach (var e in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if (e.Attributes.HasFlag(FileAttributes.Directory))
                    {
                        dirs++;
                        if (!e.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            stack.Push(e.FullName);
                        }
                    }
                    else
                    {
                        files++;
                    }
                }
            }
            catch (Exception)
            {
                errors++;
            }
        }

        return (files, dirs, errors);
    }

    /// <summary>Every object with any Deny Everyone entry (explicit or inherited) under root, incl. root. Returns the count and up to 5 examples.</summary>
    public static (long Checked, long WithDeny, List<string> Examples) DenyScan(string root, int sampleEvery = 1)
    {
        long n = 0, bad = 0;
        var ex = new List<string>();
        var stack = new Stack<string>();
        void Check(string p)
        {
            n++;
            if (sampleEvery > 1 && n % sampleEvery != 0 && n > 1)
            {
                return;
            }

            var d = Denies(p);
            if (d.Length > 0)
            {
                bad++;
                if (ex.Count < 5)
                {
                    ex.Add(p + " " + d);
                }
            }
        }

        Check(root);
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            try
            {
                foreach (var e in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    Check(e.FullName);
                    if (e.Attributes.HasFlag(FileAttributes.Directory) && !e.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        stack.Push(e.FullName);
                    }
                }
            }
            catch (Exception)
            {
                bad++;
                if (ex.Count < 5)
                {
                    ex.Add(d + " (not listable)");
                }
            }
        }

        return (n, bad, ex);
    }

    public static string RunKey()
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return k?.GetValue("FolderLatch") as string ?? "(absent)";
    }

    public static string Sha(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))[..16];
}
