using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;

namespace ShortcutLatch;

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000000b-0000-0000-C000-000000000046")]
internal interface IStorage
{
    void CreateStream([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint r1, uint r2, out IStream stm);
    void OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr r1, uint mode, uint r2, out IStream stm);
    void CreateStorage([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint r1, uint r2, out IStorage stg);
    void OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr prio, uint mode, IntPtr snb, uint r, out IStorage stg);
    void CopyTo(uint ciid, IntPtr rgiid, IntPtr snb, IStorage dest);
    void MoveElementTo([MarshalAs(UnmanagedType.LPWStr)] string name, IStorage dest, [MarshalAs(UnmanagedType.LPWStr)] string newName, uint flags);
    void Commit(uint flags);
    void Revert();
    void EnumElements(uint r1, IntPtr r2, uint r3, out IEnumSTATSTG e);
    void DestroyElement([MarshalAs(UnmanagedType.LPWStr)] string name);
    void RenameElement([MarshalAs(UnmanagedType.LPWStr)] string oldName, [MarshalAs(UnmanagedType.LPWStr)] string newName);
    void SetElementTimes([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr c, IntPtr a, IntPtr m);
    void SetClass(ref Guid clsid);
    void SetStateBits(uint bits, uint mask);
    void Stat(out STATSTG st, uint flag);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000000d-0000-0000-C000-000000000046")]
internal interface IEnumSTATSTG
{
    [PreserveSig]
    int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray)] STATSTG[] rgelt, out uint fetched);
    void Skip(uint celt);
    void Reset();
    void Clone(out IEnumSTATSTG e);
}

/// <summary>Read-only access to jump-list files, plus writers for SYNTHETIC test files.</summary>
internal static class JumpLists
{
    private const uint STGM_READ = 0x0, STGM_READWRITE = 0x2, STGM_SHARE_DENY_NONE = 0x40, STGM_SHARE_EXCLUSIVE = 0x10,
        STGM_CREATE = 0x1000, STGM_TRANSACTED = 0x10000;
    private const uint STGFMT_ANY = 4, STGFMT_DOCFILE = 5;

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int StgOpenStorageEx(string name, uint mode, uint fmt, uint attrs, IntPtr opts, IntPtr sd,
        ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object stg);

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int StgCreateStorageEx(string name, uint mode, uint fmt, uint attrs, IntPtr opts, IntPtr sd,
        ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object stg);

    /// <summary>
    /// Links in an *.automaticDestinations-ms (OLE compound file: numbered streams = serialized shell links, plus DestList).
    /// Tries a direct read-only, deny-none open; if that fails, copies the file to <paramref name="scratchDir"/> first.
    /// </summary>
    public static List<byte[]> ReadAutomatic(string path, string scratchDir, out string how)
    {
        Guard.ThrowIfForbidden(path);
        var iid = typeof(IStorage).GUID;
        var hr = StgOpenStorageEx(path, STGM_READ | STGM_SHARE_DENY_NONE, STGFMT_ANY, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out var o);
        if (hr == 0)
        {
            how = "direct(READ|DENY_NONE)";
            return ReadStreams((IStorage)o);
        }

        var hr1 = hr;
        hr = StgOpenStorageEx(path, STGM_READ | STGM_SHARE_DENY_NONE | STGM_TRANSACTED, STGFMT_ANY, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out o);
        if (hr == 0)
        {
            how = $"direct(READ|DENY_NONE|TRANSACTED) after 0x{hr1:X8}";
            return ReadStreams((IStorage)o);
        }

        var hr2 = hr;
        Directory.CreateDirectory(scratchDir);
        var copy = Path.Combine(scratchDir, Guid.NewGuid().ToString("N") + ".jl");
        try
        {
            using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = File.Create(copy))
            {
                src.CopyTo(dst);
            }

            hr = StgOpenStorageEx(copy, STGM_READ | STGM_SHARE_EXCLUSIVE, STGFMT_ANY, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out o);
            Marshal.ThrowExceptionForHR(hr);
            how = $"copy (direct failed 0x{hr1:X8}, transacted 0x{hr2:X8})";
            return ReadStreams((IStorage)o);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    private static List<byte[]> ReadStreams(IStorage stg)
    {
        var list = new List<byte[]>();
        try
        {
            stg.EnumElements(0, IntPtr.Zero, 0, out var e);
            var one = new STATSTG[1];
            while (e.Next(1, one, out var got) == 0 && got == 1)
            {
                var st = one[0];
                if (st.type != 2 /* STGTY_STREAM */ || st.pwcsName == "DestList")
                {
                    continue;
                }

                stg.OpenStream(st.pwcsName, IntPtr.Zero, STGM_READ | STGM_SHARE_EXCLUSIVE, 0, out var s);
                try
                {
                    var b = new byte[st.cbSize];
                    s.Read(b, b.Length, IntPtr.Zero);
                    list.Add(b);
                }
                finally
                {
                    Marshal.ReleaseComObject(s);
                }
            }

            Marshal.ReleaseComObject(e);
        }
        finally
        {
            Marshal.ReleaseComObject(stg);
        }

        return list;
    }

    /// <summary>Writes a SYNTHETIC automaticDestinations-ms: streams "1", "2", ... with the links and a dummy DestList.</summary>
    public static void WriteAutomatic(string path, IList<byte[]> links)
    {
        Guard.ThrowIfForbidden(path);
        var iid = typeof(IStorage).GUID;
        var hr = StgCreateStorageEx(path, STGM_CREATE | STGM_READWRITE | STGM_SHARE_EXCLUSIVE, STGFMT_DOCFILE, 0,
            IntPtr.Zero, IntPtr.Zero, ref iid, out var o);
        Marshal.ThrowExceptionForHR(hr);
        var stg = (IStorage)o;
        try
        {
            for (var i = 0; i < links.Count; i++)
            {
                stg.CreateStream((i + 1).ToString("x"), STGM_CREATE | STGM_READWRITE | STGM_SHARE_EXCLUSIVE, 0, 0, out var s);
                s.Write(links[i], links[i].Length, IntPtr.Zero);
                Marshal.ReleaseComObject(s);
            }

            stg.CreateStream("DestList", STGM_CREATE | STGM_READWRITE | STGM_SHARE_EXCLUSIVE, 0, 0, out var d);
            var header = new byte[32];
            BitConverter.GetBytes(4).CopyTo(header, 0);           // version
            BitConverter.GetBytes(links.Count).CopyTo(header, 4); // entries
            d.Write(header, header.Length, IntPtr.Zero);
            Marshal.ReleaseComObject(d);
            stg.Commit(0);
        }
        finally
        {
            Marshal.ReleaseComObject(stg);
        }
    }

    /// <summary>Writes a SYNTHETIC customDestinations-ms: a small header, then CLSID_ShellLink + link bytes per entry.</summary>
    public static void WriteCustom(string path, IList<byte[]> links)
    {
        Guard.ThrowIfForbidden(path);
        using var w = new BinaryWriter(File.Create(path));
        w.Write(2u);           // format version
        w.Write(1u);           // one category
        w.Write(0u);
        w.Write(2u);           // category type: tasks
        w.Write((uint)links.Count);
        var clsid = new Guid("00021401-0000-0000-C000-000000000046").ToByteArray();
        foreach (var l in links)
        {
            w.Write(clsid);
            w.Write(l);
        }

        w.Write(0xBABFFBABu); // footer
    }

    /// <summary>Links in an *.customDestinations-ms (read-only, share-all; links found by their header signature).</summary>
    public static List<LinkData> ReadCustom(string path)
    {
        Guard.ThrowIfForbidden(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var b = new byte[fs.Length];
        fs.ReadExactly(b);
        return LinkParser.ScanBlob(b);
    }
}
