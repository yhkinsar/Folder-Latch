using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;

namespace FolderLatch.Core;

/// <summary>
/// Read-only access to jump-list files. Each file is read once; nothing is ever written to it.
/// <list type="bullet">
/// <item>*.automaticDestinations-ms: an OLE compound file whose numbered streams are serialized shell links (plus a
/// <c>DestList</c> stream, skipped).</item>
/// <item>*.customDestinations-ms: shell links concatenated with a small framing; links are found by their header.</item>
/// </list>
/// </summary>
internal static class JumpListFile
{
    // A plain STGM_READ | STGM_SHARE_DENY_NONE open always fails with STG_E_INVALIDFLAG; TRANSACTED works, also while
    // Explorer has the file open for writing (docs/BENCHMARKS.md section 8). But TRANSACTED with DENY_NONE alone makes
    // OLE copy the whole file to a ~DF*.TMP snapshot in %TEMP% (measured: 4.9 MB written for a 4.9 MB list) on every
    // read. NOSNAPSHOT avoids the copy (only a 512-byte scratch file); a concurrent writer may then show us a
    // half-written list, which the parser tolerates (bad streams are skipped, errors make the file "skipped").
    private const uint StgmRead = 0x0;
    private const uint StgmShareDenyNone = 0x40;
    private const uint StgmShareExclusive = 0x10;
    private const uint StgmTransacted = 0x10000;
    private const uint StgmNoSnapshot = 0x200000;
    private const uint StgfmtAny = 4;
    private const int StgtyStream = 2;
    private const int StgEInvalidFlag = unchecked((int)0x800300FF);
    private const int StgEInvalidParameter = unchecked((int)0x80030057);

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int StgOpenStorageEx(string name, uint mode, uint format, uint attributes, IntPtr options,
        IntPtr reserved, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? storage);

    /// <summary>
    /// The raw bytes of every link stream in an automaticDestinations-ms file, or null (with the HRESULT) if the file
    /// can't be opened, e.g. while another process holds it with FileShare.None.
    /// </summary>
    public static List<byte[]>? ReadAutomatic(string path, out int hresult)
    {
        var iid = typeof(IStorage).GUID;
        const uint mode = StgmRead | StgmShareDenyNone | StgmTransacted;
        hresult = StgOpenStorageEx(path, mode | StgmNoSnapshot, StgfmtAny, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out var storage);
        if (hresult is StgEInvalidFlag or StgEInvalidParameter)
        {
            hresult = StgOpenStorageEx(path, mode, StgfmtAny, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out storage);
        }

        if (hresult != 0 || storage is not IStorage root)
        {
            return null;
        }

        try
        {
            return ReadStreams(root);
        }
        catch (COMException e)
        {
            hresult = e.HResult;
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(root);
        }
    }

    /// <summary>Links found in the bytes of a customDestinations-ms file.</summary>
    public static List<ShellLinkData> ParseCustom(byte[] bytes) => ShellLinkFile.ScanBlob(bytes);

    private static List<byte[]> ReadStreams(IStorage storage)
    {
        var list = new List<byte[]>();
        storage.EnumElements(0, IntPtr.Zero, 0, out var elements);
        try
        {
            var one = new STATSTG[1];
            while (elements.Next(1, one, out var fetched) == 0 && fetched == 1)
            {
                var stat = one[0];
                if (stat.type != StgtyStream || stat.pwcsName == "DestList" || stat.cbSize is <= 0 or > int.MaxValue)
                {
                    continue;
                }

                storage.OpenStream(stat.pwcsName, IntPtr.Zero, StgmRead | StgmShareExclusive, 0, out var stream);
                try
                {
                    var bytes = new byte[stat.cbSize];
                    var read = Marshal.AllocHGlobal(sizeof(int));
                    try
                    {
                        stream.Read(bytes, bytes.Length, read);
                        var count = Marshal.ReadInt32(read);
                        list.Add(count == bytes.Length ? bytes : bytes[..count]);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(read);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(stream);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(elements);
        }

        return list;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000000b-0000-0000-C000-000000000046")]
    private interface IStorage
    {
        void CreateStream([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint reserved1, uint reserved2, out IStream stream);

        void OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr reserved1, uint mode, uint reserved2, out IStream stream);

        void CreateStorage([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint reserved1, uint reserved2, out IStorage storage);

        void OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr priority, uint mode, IntPtr exclude, uint reserved,
            out IStorage storage);

        void CopyTo(uint excludeCount, IntPtr excludeIids, IntPtr exclude, IStorage destination);

        void MoveElementTo([MarshalAs(UnmanagedType.LPWStr)] string name, IStorage destination,
            [MarshalAs(UnmanagedType.LPWStr)] string newName, uint flags);

        void Commit(uint flags);

        void Revert();

        void EnumElements(uint reserved1, IntPtr reserved2, uint reserved3, out IEnumStatStg elements);

        void DestroyElement([MarshalAs(UnmanagedType.LPWStr)] string name);

        void RenameElement([MarshalAs(UnmanagedType.LPWStr)] string oldName, [MarshalAs(UnmanagedType.LPWStr)] string newName);

        void SetElementTimes([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr created, IntPtr accessed, IntPtr modified);

        void SetClass(ref Guid clsid);

        void SetStateBits(uint bits, uint mask);

        void Stat(out STATSTG stat, uint flags);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000000d-0000-0000-C000-000000000046")]
    private interface IEnumStatStg
    {
        [PreserveSig]
        int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray)] STATSTG[] elements, out uint fetched);

        void Skip(uint count);

        void Reset();

        void Clone(out IEnumStatStg clone);
    }
}
