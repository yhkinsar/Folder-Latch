using System.Runtime;
using System.Runtime.InteropServices;

namespace FolderLatch.App;

/// <summary>
/// Gives memory back to Windows while the app only sits in the tray: a compacting GC, then trimming the working set
/// (pages Windows can bring back if needed). Called a few seconds after start-up and after the window is hidden,
/// never on a timer, so it costs nothing while idle.
/// </summary>
internal static partial class MemoryTrim
{
    public static void Now()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        _ = SetProcessWorkingSetSize(CurrentProcess, -1, -1);
    }

    /// <summary>The GetCurrentProcess() pseudo-handle: nothing to open, close or dispose.</summary>
    private static readonly IntPtr CurrentProcess = -1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
