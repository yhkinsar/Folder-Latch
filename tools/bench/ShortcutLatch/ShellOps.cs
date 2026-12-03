using System.Runtime.InteropServices;

namespace ShortcutLatch;

/// <summary>
/// IFileOperation delete / move with explicit flags, run on its own STA thread with a timeout (a stray shell dialog must not hang the
/// bench). Reports the HRESULT, whether the operation was aborted and the path of the created item (Recycle Bin item or move result).
/// </summary>
[ComVisible(true)]
internal sealed class ShellOp : IFileOperationProgressSink
{
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    public const uint FOF_SILENT = 0x4, FOF_RENAMEONCOLLISION = 0x8, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40,
        FOF_NOERRORUI = 0x400, FOF_NOCONFIRMMKDIR = 0x200;

    public int Hr = int.MinValue;
    public bool Aborted, TimedOut;
    public string? Created;
    public string? Error;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem item);

    public static ShellOp Delete(string path, uint flags, int timeoutMs = 60000) =>
        RunSta(timeoutMs, sink =>
        {
            Guard.ThrowIfForbidden(path);
            var item = Item(path);
            var op = (IFileOperation)new CFileOperation();
            try
            {
                op.SetOperationFlags(flags);
                op.DeleteItem(item, sink);
                op.PerformOperations();
                op.GetAnyOperationsAborted(out var ab);
                sink.Aborted = ab;
            }
            finally
            {
                Marshal.ReleaseComObject(op);
                Marshal.ReleaseComObject(item);
            }
        });

    public static ShellOp Move(string src, string destDir, string newName, uint flags, int timeoutMs = 60000) =>
        RunSta(timeoutMs, sink =>
        {
            Guard.ThrowIfForbidden(src);
            Guard.ThrowIfForbidden(destDir);
            var item = Item(src);
            var dest = Item(destDir);
            var op = (IFileOperation)new CFileOperation();
            try
            {
                op.SetOperationFlags(flags);
                op.MoveItem(item, dest, newName, sink);
                op.PerformOperations();
                op.GetAnyOperationsAborted(out var ab);
                sink.Aborted = ab;
            }
            finally
            {
                Marshal.ReleaseComObject(op);
                Marshal.ReleaseComObject(item);
                Marshal.ReleaseComObject(dest);
            }
        });

    private static IShellItem Item(string path)
    {
        var iid = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
        return item;
    }

    private static ShellOp RunSta(int timeoutMs, Action<ShellOp> body)
    {
        var sink = new ShellOp();
        var t = new Thread(() =>
        {
            try
            {
                body(sink);
            }
            catch (Exception e)
            {
                sink.Error = $"{e.GetType().Name} 0x{e.HResult:X8}";
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        if (!t.Join(timeoutMs))
        {
            sink.TimedOut = true;
        }

        return sink;
    }

    public override string ToString() =>
        $"hr=0x{Hr:X8} aborted={Aborted} timeout={TimedOut} err={Error ?? "-"} created={Created ?? "-"}";

    private void Capture(int hr, IShellItem? created)
    {
        Hr = hr;
        if (created is not null)
        {
            try
            {
                created.GetDisplayName(SIGDN_FILESYSPATH, out var p);
                Created = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
            }
            catch (COMException)
            {
                Created = "(no file-system path)";
            }
        }
    }

    public void PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem? created) => Capture(hr, created);
    public void PostMoveItem(uint flags, IShellItem item, IShellItem dest, string newName, int hr, IShellItem created) => Capture(hr, created);
    public void StartOperations() { }
    public void FinishOperations(int hr) { }
    public void PreRenameItem(uint flags, IShellItem item, string newName) { }
    public void PostRenameItem(uint flags, IShellItem item, string newName, int hr, IShellItem created) { }
    public void PreMoveItem(uint flags, IShellItem item, IShellItem dest, string newName) { }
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
