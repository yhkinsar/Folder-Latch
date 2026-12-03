using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace ShortcutLatch;

/// <summary>What a shell link says about its target. Parsed from bytes only: nothing is opened or resolved.</summary>
internal sealed record LinkData(
    string? LinkInfoPath,
    string? IdListPath,
    string? EnvPath,
    bool IsNetwork,
    string? Machine,
    Guid? DroidVolume,
    Guid? DroidObject,
    Guid? BirthVolume,
    Guid? BirthObject,
    int Length,
    byte[] Bytes)
{
    public IEnumerable<string> Paths()
    {
        foreach (var p in new[] { LinkInfoPath, IdListPath, EnvPath })
        {
            if (!string.IsNullOrEmpty(p))
            {
                yield return p;
            }
        }
    }
}

/// <summary>Minimal MS-SHLLINK reader (header, IDList, LinkInfo, StringData, ExtraData: tracker + env blocks).</summary>
internal static class LinkParser
{
    private static readonly byte[] Header =
        [0x4C, 0, 0, 0, 0x01, 0x14, 0x02, 0, 0, 0, 0, 0, 0xC0, 0, 0, 0, 0, 0, 0, 0x46];

    public const uint TrackerSig = 0xA0000003;
    private static readonly Encoding Ansi;

    static LinkParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Ansi = Encoding.GetEncoding(0); // system ANSI code page (950 on the owner's PC)
    }

    public static bool IsHeader(ReadOnlySpan<byte> b, int off) =>
        off >= 0 && off + Header.Length <= b.Length && b.Slice(off, Header.Length).SequenceEqual(Header);

    /// <summary>Every shell link embedded in a blob (customDestinations-ms is links concatenated with a small framing).</summary>
    public static List<LinkData> ScanBlob(byte[] b)
    {
        var list = new List<LinkData>();
        var i = 0;
        while (true)
        {
            var at = b.AsSpan(i).IndexOf(Header);
            if (at < 0)
            {
                break;
            }

            at += i;
            var l = Parse(b, at);
            if (l is not null)
            {
                list.Add(l);
                i = at + Math.Max(l.Length, Header.Length);
            }
            else
            {
                i = at + Header.Length;
            }
        }

        return list;
    }

    public static LinkData? Parse(byte[] b, int off = 0)
    {
        try
        {
            if (!IsHeader(b, off))
            {
                return null;
            }

            var flags = U32(b, off + 0x14);
            var p = off + 0x4C;
            string? idPath = null, liPath = null, envPath = null, machine = null;
            var net = false;
            Guid? dv = null, dobj = null, bv = null, bo = null;

            if ((flags & 0x1) != 0) // HasLinkTargetIDList
            {
                var size = U16(b, p);
                idPath = PathFromIdList(b, p + 2, size);
                p += 2 + size;
            }

            if ((flags & 0x2) != 0) // HasLinkInfo
            {
                var liSize = (int)U32(b, p);
                var hdr = (int)U32(b, p + 4);
                var liFlags = U32(b, p + 8);
                var lbp = (int)U32(b, p + 16);
                var cps = (int)U32(b, p + 24);
                string? basePath = null, suffix = null;
                if (hdr >= 0x24)
                {
                    var lbpu = (int)U32(b, p + 28);
                    var cpsu = (int)U32(b, p + 32);
                    if ((liFlags & 1) != 0 && lbpu != 0)
                    {
                        basePath = WStr(b, p + lbpu);
                    }

                    if (cpsu != 0)
                    {
                        suffix = WStr(b, p + cpsu);
                    }
                }

                if ((liFlags & 1) != 0 && basePath is null && lbp != 0)
                {
                    basePath = AStr(b, p + lbp);
                }

                if (suffix is null && cps != 0)
                {
                    suffix = AStr(b, p + cps);
                }

                net = (liFlags & 2) != 0;
                if (basePath is not null)
                {
                    liPath = string.IsNullOrEmpty(suffix) ? basePath : basePath.TrimEnd('\\') + "\\" + suffix;
                }

                p += liSize;
            }

            var unicode = (flags & 0x80) != 0;
            foreach (var bit in new uint[] { 0x4, 0x8, 0x10, 0x20, 0x40 })
            {
                if ((flags & bit) != 0)
                {
                    var cc = U16(b, p);
                    p += 2 + cc * (unicode ? 2 : 1);
                }
            }

            while (p + 4 <= b.Length)
            {
                var bs = (int)U32(b, p);
                if (bs < 4)
                {
                    p += 4; // TerminalBlock
                    break;
                }

                if (p + bs > b.Length)
                {
                    break;
                }

                var sig = U32(b, p + 4);
                if (sig == TrackerSig && bs >= 0x60)
                {
                    machine = AStr(b, p + 16, 16);
                    dv = new Guid(b.AsSpan(p + 32, 16));
                    dobj = new Guid(b.AsSpan(p + 48, 16));
                    bv = new Guid(b.AsSpan(p + 64, 16));
                    bo = new Guid(b.AsSpan(p + 80, 16));
                }
                else if (sig == 0xA0000001 && bs >= 0x314) // EnvironmentVariableDataBlock
                {
                    envPath = WStr(b, p + 268, 260) ?? AStr(b, p + 8, 260);
                    envPath = string.IsNullOrEmpty(envPath) ? null : Environment.ExpandEnvironmentVariables(envPath);
                }

                p += bs;
            }

            return new LinkData(liPath, idPath, envPath, net, machine, dv, dobj, bv, bo, p - off, b[off..Math.Min(p, b.Length)]);
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static uint U32(byte[] b, int o) => BitConverter.ToUInt32(b, o);

    private static int U16(byte[] b, int o) => BitConverter.ToUInt16(b, o);

    private static string? WStr(byte[] b, int o, int maxChars = 32767)
    {
        var end = o;
        while (end + 1 < b.Length && (end - o) / 2 < maxChars && (b[end] != 0 || b[end + 1] != 0))
        {
            end += 2;
        }

        return end == o ? null : Encoding.Unicode.GetString(b, o, end - o);
    }

    private static string? AStr(byte[] b, int o, int max = 32767)
    {
        var end = o;
        while (end < b.Length && end - o < max && b[end] != 0)
        {
            end++;
        }

        return end == o ? null : Ansi.GetString(b, o, end - o);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHGetPathFromIDListEx(IntPtr pidl, char[] path, uint cch, int opts);

    /// <summary>File-system path of an absolute IDList (string conversion only; nothing is opened).</summary>
    private static unsafe string? PathFromIdList(byte[] b, int off, int size)
    {
        if (size < 2 || off + size > b.Length)
        {
            return null;
        }

        var copy = b[off..(off + size)];
        var buf = new char[32768];
        fixed (byte* p = copy)
        {
            return SHGetPathFromIDListEx((IntPtr)p, buf, (uint)buf.Length, 0) ? new string(buf).TrimEnd('\0') : null;
        }
    }
}

// ---------------- Shell link COM (create test links; read and resolve without UI and without updating) ----------------

[ComImport, Guid("00021401-0000-0000-C000-000000000046")]
internal class CShellLink;

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
internal interface IShellLinkW
{
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr pfd, uint flags);
    void GetIDList(out IntPtr pidl);
    void SetIDList(IntPtr pidl);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
    void GetHotkey(out short key);
    void SetHotkey(short key);
    void GetShowCmd(out int cmd);
    void SetShowCmd(int cmd);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int index);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
    void Resolve(IntPtr hwnd, uint flags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("45e2b4ae-b1c3-11d0-b92f-00a0c90312e1")]
internal interface IShellLinkDataList
{
    void AddDataBlock(IntPtr block);
    void CopyDataBlock(uint sig, out IntPtr block);
    void RemoveDataBlock(uint sig);
    void GetFlags(out uint flags);
    void SetFlags(uint flags);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00000109-0000-0000-C000-000000000046")]
internal interface IPersistStream
{
    void GetClassID(out Guid clsid);
    [PreserveSig] int IsDirty();
    void Load(IStream stm);
    void Save(IStream stm, [MarshalAs(UnmanagedType.Bool)] bool clearDirty);
    void GetSizeMax(out long size);
}

internal static class ShellLinkCom
{
    private const uint SLDF_FORCE_NO_LINKTRACK = 0x00040000;
    private const uint SLR_NO_UI = 0x1, SLR_NOUPDATE = 0x8;
    private const uint SLGP_RAWPATH = 0x4;

    [DllImport("shlwapi.dll")]
    private static extern IStream SHCreateMemStream(byte[] init, uint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr p);

    /// <summary>Creates a .lnk the way apps do (IShellLink + IPersistFile.Save). The shell adds tracker data itself.</summary>
    public static void Create(string lnkPath, string target, bool noTrack = false)
    {
        Guard.ThrowIfForbidden(lnkPath);
        Guard.ThrowIfForbidden(target);
        var link = (IShellLinkW)new CShellLink();
        try
        {
            if (noTrack)
            {
                var dl = (IShellLinkDataList)link;
                dl.GetFlags(out var f);
                dl.SetFlags(f | SLDF_FORCE_NO_LINKTRACK);
            }

            link.SetPath(target);
            ((IPersistFile)link).Save(lnkPath, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    /// <summary>Reads a .lnk through the shell without resolving: raw path + tracker block (IShellLinkDataList).</summary>
    public static (string? rawPath, byte[]? tracker) Read(string lnkPath)
    {
        Guard.ThrowIfForbidden(lnkPath);
        var link = (IShellLinkW)new CShellLink();
        try
        {
            ((IPersistFile)link).Load(lnkPath, 0 /* STGM_READ */);
            var sb = new StringBuilder(32768);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, SLGP_RAWPATH);
            byte[]? tracker = null;
            try
            {
                ((IShellLinkDataList)link).CopyDataBlock(LinkParser.TrackerSig, out var p);
                if (p != IntPtr.Zero)
                {
                    var size = Marshal.ReadInt32(p);
                    tracker = new byte[size];
                    Marshal.Copy(p, tracker, 0, size);
                    LocalFree(p);
                }
            }
            catch (COMException)
            {
                // no tracker block
            }

            return (sb.Length > 0 ? sb.ToString() : null, tracker);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    /// <summary>What Windows opens for this link: Resolve(NO_UI | NOUPDATE), link tracking allowed. Never writes the link.</summary>
    public static string? Resolve(string lnkPath, int timeoutMs = 2000)
    {
        Guard.ThrowIfForbidden(lnkPath);
        var link = (IShellLinkW)new CShellLink();
        try
        {
            ((IPersistFile)link).Load(lnkPath, 0 /* STGM_READ */);
            return ResolveLoaded(link, timeoutMs);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    public static string? Resolve(byte[] lnkBytes, int timeoutMs = 2000)
    {
        var link = (IShellLinkW)new CShellLink();
        try
        {
            ((IPersistStream)link).Load(SHCreateMemStream(lnkBytes, (uint)lnkBytes.Length));
            return ResolveLoaded(link, timeoutMs);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    private static string? ResolveLoaded(IShellLinkW link, int timeoutMs)
    {
        // Pre-check: never let the shell resolve a link whose stored path is on G:.
        var raw = new StringBuilder(32768);
        link.GetPath(raw, raw.Capacity, IntPtr.Zero, SLGP_RAWPATH);
        if (raw.Length > 0 && Guard.IsForbidden(raw.ToString()))
        {
            return "SKIPPED(G:/network)";
        }

        try
        {
            link.Resolve(IntPtr.Zero, SLR_NO_UI | SLR_NOUPDATE | ((uint)timeoutMs << 16));
        }
        catch (COMException e)
        {
            return "resolve-failed:0x" + e.HResult.ToString("X8");
        }

        var sb = new StringBuilder(32768);
        link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
        return sb.Length > 0 ? sb.ToString() : null;
    }
}
