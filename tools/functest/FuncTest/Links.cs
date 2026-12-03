using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace FuncTest;

/// <summary>
/// Creates SYNTHETIC test shortcuts and jump-list files the way apps do (IShellLink + IPersistFile.Save on an STA
/// thread; the shell adds the tracker block itself), and resolves links the way the shell does (tracking on, no UI, no
/// update). Copied from tests/FolderLatch.Core.Tests/TestShellLinks.cs. Only ever used on the test roots.
/// </summary>
internal static partial class Links
{
    private const uint SldfForceNoLinkInfo = 0x00000100;
    private const uint SldfForceNoLinkTrack = 0x00040000;
    private const uint StgmReadWrite = 0x2;
    private const uint StgmShareExclusive = 0x10;
    private const uint StgmCreate = 0x1000;
    private const uint StgfmtDocfile = 5;

    /// <summary>Creates <paramref name="linkPath"/> pointing at <paramref name="target"/> and returns its bytes.</summary>
    public static byte[] Create(string linkPath, string target, bool noTracker = false, bool noLinkInfo = false)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var link = (IShellLinkW)new CShellLink();
                try
                {
                    if (noTracker || noLinkInfo)
                    {
                        var dataList = (IShellLinkDataList)link;
                        dataList.GetFlags(out var flags);
                        dataList.SetFlags(flags | (noTracker ? SldfForceNoLinkTrack : 0) | (noLinkInfo ? SldfForceNoLinkInfo : 0));
                    }

                    link.SetPath(target);
                    ((IPersistFile)link).Save(linkPath, true);
                }
                finally
                {
                    Marshal.ReleaseComObject(link);
                }
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null)
        {
            throw new InvalidOperationException("Creating test link failed: " + linkPath, error);
        }

        return File.ReadAllBytes(linkPath);
    }

    /// <summary>
    /// Resolves an existing link like the shell when it is opened (link tracking on, no UI, the link file is NOT updated):
    /// returns the resolved path, or "error 0x..." when it can't be resolved.
    /// </summary>
    public static string Resolve(string linkPath)
    {
        string result = "";
        var thread = new Thread(() =>
        {
            try
            {
                var link = (IShellLinkW)new CShellLink();
                try
                {
                    ((IPersistFile)link).Load(linkPath, 0);
                    link.Resolve(IntPtr.Zero, 0x1 /*NO_UI*/ | 0x8 /*NOUPDATE*/ | (3000u << 16));
                    var sb = new StringBuilder(1024);
                    link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                    result = sb.ToString();
                }
                finally
                {
                    Marshal.ReleaseComObject(link);
                }
            }
            catch (Exception e)
            {
                result = $"error 0x{e.HResult:X8}";
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(30_000);
        return result;
    }

    /// <summary>Writes a SYNTHETIC automaticDestinations-ms: streams "1", "2", ... holding the links, plus a dummy DestList.</summary>
    public static void WriteAutomatic(string path, IReadOnlyList<byte[]> links)
    {
        var iid = typeof(IStorage).GUID;
        Marshal.ThrowExceptionForHR(StgCreateStorageEx(path, StgmCreate | StgmReadWrite | StgmShareExclusive, StgfmtDocfile, 0,
            IntPtr.Zero, IntPtr.Zero, ref iid, out var created));
        var storage = (IStorage)created;
        try
        {
            for (var i = 0; i < links.Count; i++)
            {
                storage.CreateStream((i + 1).ToString("x"), StgmCreate | StgmReadWrite | StgmShareExclusive, 0, 0, out var stream);
                stream.Write(links[i], links[i].Length, IntPtr.Zero);
                Marshal.ReleaseComObject(stream);
            }

            storage.CreateStream("DestList", StgmCreate | StgmReadWrite | StgmShareExclusive, 0, 0, out var destList);
            var header = new byte[32];
            BitConverter.GetBytes(4).CopyTo(header, 0);
            BitConverter.GetBytes(links.Count).CopyTo(header, 4);
            destList.Write(header, header.Length, IntPtr.Zero);
            Marshal.ReleaseComObject(destList);
            storage.Commit(0);
        }
        finally
        {
            Marshal.ReleaseComObject(storage);
        }
    }

    /// <summary>Writes a SYNTHETIC customDestinations-ms: a small header, then CLSID_ShellLink + link bytes per entry.</summary>
    public static void WriteCustom(string path, IReadOnlyList<byte[]> links)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(2u);
        writer.Write(1u);
        writer.Write(0u);
        writer.Write(2u);
        writer.Write((uint)links.Count);
        var clsid = new Guid("00021401-0000-0000-C000-000000000046").ToByteArray();
        foreach (var link in links)
        {
            writer.Write(clsid);
            writer.Write(link);
        }

        writer.Write(0xBABFFBABu);
    }

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int StgCreateStorageEx(string name, uint mode, uint format, uint attributes, IntPtr options, IntPtr reserved,
        ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object storage);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int length, IntPtr findData, uint flags);

        void GetIDList(out IntPtr idList);

        void SetIDList(IntPtr idList);

        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int length);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int length);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);

        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int length);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);

        void GetHotkey(out short key);

        void SetHotkey(short key);

        void GetShowCmd(out int command);

        void SetShowCmd(int command);

        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, out int index);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);

        void Resolve(IntPtr window, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("45e2b4ae-b1c3-11d0-b92f-00a0c90312e1")]
    private interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr block);

        void CopyDataBlock(uint signature, out IntPtr block);

        void RemoveDataBlock(uint signature);

        void GetFlags(out uint flags);

        void SetFlags(uint flags);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000000b-0000-0000-C000-000000000046")]
    private interface IStorage
    {
        void CreateStream([MarshalAs(UnmanagedType.LPWStr)] string name, uint mode, uint reserved1, uint reserved2, out IStream stream);

        void OpenStream(IntPtr name, IntPtr reserved1, uint mode, uint reserved2, IntPtr stream);

        void CreateStorage(IntPtr name, uint mode, uint reserved1, uint reserved2, IntPtr storage);

        void OpenStorage(IntPtr name, IntPtr priority, uint mode, IntPtr exclude, uint reserved, IntPtr storage);

        void CopyTo(uint excludeCount, IntPtr excludeIids, IntPtr exclude, IntPtr destination);

        void MoveElementTo(IntPtr name, IntPtr destination, IntPtr newName, uint flags);

        void Commit(uint flags);
    }
}
