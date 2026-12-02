using System.Runtime.InteropServices;

namespace ShortcutLatch;

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
internal interface IShellItem
{
    void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    void GetParent(out IShellItem parent);
    void GetDisplayName(uint sigdn, out IntPtr name);
    void GetAttributes(uint mask, out uint attrs);
    void Compare(IShellItem other, uint hint, out int order);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
internal interface IFileOperationProgressSink
{
    void StartOperations();
    void FinishOperations(int hr);
    void PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName);
    void PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, int hr, IShellItem created);
    void PreMoveItem(uint flags, IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string newName);
    void PostMoveItem(uint flags, IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string newName, int hr, IShellItem created);
    void PreCopyItem(uint flags, IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string newName);
    void PostCopyItem(uint flags, IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string newName, int hr, IShellItem created);
    void PreDeleteItem(uint flags, IShellItem item);
    void PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem? created);
    void PreNewItem(uint flags, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string newName);
    void PostNewItem(uint flags, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string newName,
        [MarshalAs(UnmanagedType.LPWStr)] string template, uint attrs, int hr, IShellItem created);
    void UpdateProgress(uint total, uint sofar);
    void ResetTimer();
    void PauseTimer();
    void ResumeTimer();
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
internal interface IFileOperation
{
    void Advise(IFileOperationProgressSink sink, out uint cookie);
    void Unadvise(uint cookie);
    void SetOperationFlags(uint flags);
    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string msg);
    void SetProgressDialog(IntPtr dlg);
    void SetProperties(IntPtr props);
    void SetOwnerWindow(IntPtr hwnd);
    void ApplyPropertiesToItem(IShellItem item);
    void ApplyPropertiesToItems(IntPtr items);
    void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IFileOperationProgressSink? sink);
    void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
    void MoveItem(IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);
    void MoveItems(IntPtr items, IShellItem dest);
    void CopyItem(IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);
    void CopyItems(IntPtr items, IShellItem dest);
    void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
    void DeleteItems(IntPtr items);
    void NewItem(IShellItem dest, uint attrs, [MarshalAs(UnmanagedType.LPWStr)] string name,
        [MarshalAs(UnmanagedType.LPWStr)] string? template, IFileOperationProgressSink? sink);
    void PerformOperations();
    void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
}

[ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
internal class CFileOperation;

/// <summary>Deletes one item the way Explorer does (IFileOperation), reporting where the Recycle Bin put it.</summary>
[ComVisible(true)]
internal sealed class ShellDelete : IFileOperationProgressSink
{
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    public const uint FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400,
        FOFX_RECYCLEONDELETE = 0x00080000;

    public string? RecycledAs { get; private set; }
    public int DeleteHr { get; private set; } = int.MinValue;
    public bool Aborted { get; private set; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem item);

    public static ShellDelete Run(string path, bool recycle)
    {
        Guard.ThrowIfForbidden(path);
        var sink = new ShellDelete();
        var iid = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
        var op = (IFileOperation)new CFileOperation();
        try
        {
            var flags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI;
            if (recycle)
            {
                flags |= FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE;
            }

            op.SetOperationFlags(flags);
            op.DeleteItem(item, sink);
            op.PerformOperations();
            op.GetAnyOperationsAborted(out var aborted);
            sink.Aborted = aborted;
        }
        finally
        {
            Marshal.ReleaseComObject(op);
            Marshal.ReleaseComObject(item);
        }

        return sink;
    }

    public void PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem? created)
    {
        DeleteHr = hr;
        if (created is not null)
        {
            try
            {
                created.GetDisplayName(SIGDN_FILESYSPATH, out var p);
                RecycledAs = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
            }
            catch (COMException)
            {
                RecycledAs = "(no file-system path)";
            }
        }
    }

    public void StartOperations() { }
    public void FinishOperations(int hr) { }
    public void PreRenameItem(uint flags, IShellItem item, string newName) { }
    public void PostRenameItem(uint flags, IShellItem item, string newName, int hr, IShellItem created) { }
    public void PreMoveItem(uint flags, IShellItem item, IShellItem dest, string newName) { }
    public void PostMoveItem(uint flags, IShellItem item, IShellItem dest, string newName, int hr, IShellItem created) { }
    public void PreCopyItem(uint flags, IShellItem item, IShellItem dest, string newName) { }
    public void PostCopyItem(uint flags, IShellItem item, IShellItem dest, string newName, int hr, IShellItem created) { }
    public void PreDeleteItem(uint flags, IShellItem item) { }
    public void PreNewItem(uint flags, IShellItem dest, string newName) { }
    public void PostNewItem(uint flags, IShellItem dest, string newName, string template, uint attrs, int hr, IShellItem created) { }
    public void UpdateProgress(uint total, uint sofar) { }
    public void ResetTimer() { }
    public void PauseTimer() { }
    public void ResumeTimer() { }
}
