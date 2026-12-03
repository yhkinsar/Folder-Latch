using System.Runtime.InteropServices;
using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// Hidden top-level window that owns one global hotkey (RegisterHotKey). A WM_CLOSE sent to it (a close tool that closes
/// every window of the process) does not destroy it: it raises <see cref="CloseRequested"/> instead, and the app exits
/// cleanly with Lock all. Destroying it would silently end the shortcut while the app kept running.
/// </summary>
internal sealed partial class HotkeyWindow : NativeWindow, IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int WmClose = 0x0010;
    private const uint ModNoRepeat = 0x4000;
    private const int HotkeyId = 0x4C41; // "LA"

    public HotkeyWindow() => CreateHandle(new CreateParams());

    public event EventHandler? Pressed;

    /// <summary>Another program asked this window to close (WM_CLOSE). The window stays.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The shortcut this window currently holds, or null.</summary>
    public Hotkey? Current { get; private set; }

    /// <summary>Registers the shortcut. Returns false if another app already uses it (or it is reserved by Windows).</summary>
    public bool Register(Hotkey hotkey)
    {
        Unregister();
        if (!hotkey.IsValid)
        {
            return false;
        }

        if (RegisterHotKey(Handle, HotkeyId, (uint)hotkey.Modifiers | ModNoRepeat, (uint)hotkey.VirtualKey))
        {
            Current = hotkey;
            return true;
        }

        return false;
    }

    public void Unregister()
    {
        if (Current is not null)
        {
            UnregisterHotKey(Handle, HotkeyId);
            Current = null;
        }
    }

    /// <summary>True if no other app holds the shortcut right now (checked by registering it briefly).</summary>
    public static bool IsAvailable(Hotkey hotkey)
    {
        using var probe = new HotkeyWindow();
        return probe.Register(hotkey);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmHotkey && m.WParam == HotkeyId)
        {
            Pressed?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (m.Msg == WmClose)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hWnd, int id);
}
