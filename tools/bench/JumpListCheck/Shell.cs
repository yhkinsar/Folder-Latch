using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace ShortcutLatch;

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9")]
internal interface IObjectArray
{
    void GetCount(out uint n);
    void GetAt(uint i, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("5632B1A4-E38A-400A-928A-D4CD63230295")]
internal interface IObjectCollection
{
    void GetCount(out uint n);
    void GetAt(uint i, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    void AddObject([MarshalAs(UnmanagedType.IUnknown)] object o);
    void AddFromArray(IObjectArray a);
    void RemoveObjectAt(uint i);
    void Clear();
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("6332DEBF-87B5-4670-90C0-5E57B408A49E")]
internal interface ICustomDestinationList
{
    void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string id);
    void BeginList(out uint minSlots, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object removed);
    void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string name, IObjectArray items);
    void AppendKnownCategory(int category);
    void AddUserTasks(IObjectArray items);
    void CommitList();
    void GetRemovedDestinations(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string? id);
    void AbortList();
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("12337D35-94C6-48A0-BCE7-6A9C69D4D600")]
internal interface IApplicationDestinations
{
    void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string id);
    void RemoveDestination([MarshalAs(UnmanagedType.IUnknown)] object o);
    void RemoveAllDestinations();
}

[StructLayout(LayoutKind.Sequential)]
internal struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
internal interface IPropertyStore
{
    void GetCount(out uint n);
    void GetAt(uint i, out PROPERTYKEY key);
    void GetValue(ref PROPERTYKEY key, IntPtr pv);
    void SetValue(ref PROPERTYKEY key, IntPtr pv);
    void Commit();
}

[ComImport, Guid("77F10CF0-3DB5-4966-B520-B7C54FD35ED6")] internal class CDestinationList;
[ComImport, Guid("86C14003-4D6B-4EF3-A7B4-0506663B2E68")] internal class CApplicationDestinations;
[ComImport, Guid("2D3468C1-36A7-43B6-AC24-D3F02FD9607A")] internal class CEnumerableObjectCollection;

/// <summary>Makes Windows write the test AppID's jump lists, and removes them again.</summary>
internal static class Shell
{
    private const uint SHARD_APPIDINFO = 4;
    private static readonly Guid IID_IShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IntPtr item);

    [DllImport("shell32.dll")]
    private static extern void SHAddToRecentDocs(uint flags, IntPtr pv);

    [StructLayout(LayoutKind.Sequential)]
    private struct SHARDAPPIDINFO
    {
        public IntPtr psi;
        public IntPtr pszAppID;
    }

    public static void AddToRecent(string path, string appId)
    {
        Guard.ThrowIfForbidden(path);
        var iid = IID_IShellItem;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var psi));
        var id = Marshal.StringToCoTaskMemUni(appId);
        var info = Marshal.AllocHGlobal(Marshal.SizeOf<SHARDAPPIDINFO>());
        try
        {
            Marshal.StructureToPtr(new SHARDAPPIDINFO { psi = psi, pszAppID = id }, info, false);
            SHAddToRecentDocs(SHARD_APPIDINFO, info);
        }
        finally
        {
            Marshal.FreeHGlobal(info);
            Marshal.FreeCoTaskMem(id);
            Marshal.Release(psi);
        }
    }

    private static object Link(string title, string target)
    {
        Guard.ThrowIfForbidden(target);
        var l = (IShellLinkW)new CShellLink();
        l.SetPath(target);
        var ps = (IPropertyStore)l;
        var key = new PROPERTYKEY { fmtid = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), pid = 2 }; // PKEY_Title
        var pv = Marshal.AllocHGlobal(24);
        var s = Marshal.StringToCoTaskMemUni(title);
        try
        {
            for (var i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0);
            Marshal.WriteInt16(pv, 0, 31); // VT_LPWSTR
            Marshal.WriteIntPtr(pv, 8, s);
            ps.SetValue(ref key, pv);
            ps.Commit();
        }
        finally
        {
            Marshal.FreeCoTaskMem(s);
            Marshal.FreeHGlobal(pv);
        }

        return l;
    }

    private static IObjectArray Collection(IEnumerable<(string title, string target)> items)
    {
        var c = (IObjectCollection)new CEnumerableObjectCollection();
        foreach (var (t, p) in items) c.AddObject(Link(t, p));
        return (IObjectArray)c;
    }

    public static void CommitCustomList(string appId, (string, string)[] category, (string, string)[] tasks)
    {
        var l = (ICustomDestinationList)new CDestinationList();
        l.SetAppID(appId);
        var iid = typeof(IObjectArray).GUID;
        l.BeginList(out var slots, ref iid, out _);
        Console.WriteLine($"BeginList: {slots} min slots");
        try
        {
            l.AppendCategory("FolderLatch test", Collection(category));
        }
        catch (COMException e)
        {
            Console.WriteLine($"AppendCategory failed 0x{e.HResult:X8} (0x80070005 = recent items off in Settings)");
        }

        l.AddUserTasks(Collection(tasks));
        l.CommitList();
        Marshal.ReleaseComObject(l);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SetCurrentProcessExplicitAppUserModelID(string id);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHAddToRecentDocs")]
    private static extern void SHAddToRecentDocsPath(uint flags, string path);

    public static void SetProcessAppId(string id) => SetCurrentProcessExplicitAppUserModelID(id);

    public static void AddToRecentPath(string path)
    {
        Guard.ThrowIfForbidden(path);
        SHAddToRecentDocsPath(3 /* SHARD_PATHW */, path);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr a, IntPtr b);

    /// <summary>SHCNE_ASSOCCHANGED: tells the shell a file-type registration changed (used after adding/removing the test ProgID).</summary>
    public static void AssocChanged() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    [return: MarshalAs(UnmanagedType.Interface)]
    private static extern object SHCreateItemFromParsingName(string path, IntPtr bc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid);

    public static void RemoveDestination(string appId, string path)
    {
        Guard.ThrowIfForbidden(path);
        var item = SHCreateItemFromParsingName(path, IntPtr.Zero, IID_IShellItem);
        var d = (IApplicationDestinations)new CApplicationDestinations();
        try
        {
            d.SetAppID(appId);
            d.RemoveDestination(item);
        }
        finally
        {
            Marshal.ReleaseComObject(d);
            Marshal.ReleaseComObject(item);
        }
    }

    public static void RemoveAllDestinations(string appId)
    {
        var d = (IApplicationDestinations)new CApplicationDestinations();
        d.SetAppID(appId);
        d.RemoveAllDestinations();
        Marshal.ReleaseComObject(d);
    }

    public static void DeleteCustomList(string appId)
    {
        var l = (ICustomDestinationList)new CDestinationList();
        l.DeleteList(appId);
        Marshal.ReleaseComObject(l);
    }
}
