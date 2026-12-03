using System.Runtime.InteropServices;
using System.Text;

namespace ShortcutLatch;

/// <summary>
/// Runs a verb of an ordinary file-system item's own context menu (what Explorer's right-click -> Delete does), addressed by its
/// full path. Runs on its own STA thread with a timeout. Dialogs this process opens are logged and answered: the FIRST dialog
/// with Yes (the delete confirmation comes first), any later dialog or a dialog that stays with Cancel + close, so a shell error
/// dialog is never confirmed. UI is otherwise as Explorer shows it except CMIC_MASK_FLAG_NO_UI is set (errors become hr codes).
/// </summary>
internal static class ShellVerbFs
{
    private const uint CMIC_MASK_FLAG_NO_UI = 0x400, CMIC_MASK_NOASYNC = 0x100, CMF_NORMAL = 0;
    private static Guid iidShellFolder = new("000214E6-0000-0000-C000-000000000046");
    private static Guid iidContextMenu = new("000214E4-0000-0000-C000-000000000046");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr pidlLast);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, StringBuilder sb, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder sb, int max);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hmenu);

    public static string Invoke(string path, string verb, List<string> dialogLog, int timeoutMs = 45000)
    {
        Guard.ThrowIfForbidden(path);
        var result = "not run";
        var t = new Thread(() => result = InvokeSta(path, verb));
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        var answered = new Dictionary<IntPtr, int>(); // hwnd -> times seen
        var yesGiven = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!t.Join(400))
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                return "TIMEOUT (dialog or hang; thread abandoned)";
            }

            var pid = (uint)Environment.ProcessId;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out var p);
                if (p != pid || !IsWindowVisible(h))
                {
                    return true;
                }

                var cls = new StringBuilder(256);
                var txt = new StringBuilder(256);
                GetClassNameW(h, cls, 256);
                GetWindowTextW(h, txt, 256);
                if (cls.ToString() != "#32770")
                {
                    return true;
                }

                var seen = answered.GetValueOrDefault(h);
                answered[h] = seen + 1;
                string action;
                if (seen == 0 && !yesGiven)
                {
                    PostMessageW(h, 0x0111, (IntPtr)6, IntPtr.Zero); // WM_COMMAND IDYES
                    yesGiven = true;
                    action = "answered Yes";
                }
                else
                {
                    PostMessageW(h, 0x0111, (IntPtr)2, IntPtr.Zero); // IDCANCEL
                    PostMessageW(h, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                    action = seen == 0 ? "answered Cancel (second dialog)" : "answered Cancel (stayed after the earlier answer)";
                }

                if (seen == 0 || seen == 2)
                {
                    dialogLog.Add($"[{cls}] '{txt}' -> {action}");
                }

                return true;
            }, IntPtr.Zero);
        }

        return result;
    }

    private static string InvokeSta(string path, string verb)
    {
        IntPtr pidl = IntPtr.Zero, hmenu = IntPtr.Zero, verbPtr = IntPtr.Zero;
        try
        {
            var hr = SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out _);
            if (hr < 0)
            {
                return "SHParseDisplayName hr=0x" + hr.ToString("X8");
            }

            hr = SHBindToParent(pidl, ref iidShellFolder, out var psf, out var child);
            if (hr < 0)
            {
                return "SHBindToParent hr=0x" + hr.ToString("X8");
            }

            var folder = (IShellFolder)Marshal.GetObjectForIUnknown(psf);
            hr = folder.GetUIObjectOf(IntPtr.Zero, 1, [child], ref iidContextMenu, IntPtr.Zero, out var pcm);
            if (hr < 0)
            {
                return "GetUIObjectOf(IContextMenu) hr=0x" + hr.ToString("X8");
            }

            var cm = (IContextMenu)Marshal.GetObjectForIUnknown(pcm);
            hmenu = CreatePopupMenu();
            hr = cm.QueryContextMenu(hmenu, 0, 1, 0x7FFF, CMF_NORMAL);
            verbPtr = Marshal.StringToHGlobalAnsi(verb);
            var info = new CMINVOKECOMMANDINFO
            {
                cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFO>(),
                fMask = CMIC_MASK_FLAG_NO_UI | CMIC_MASK_NOASYNC,
                lpVerb = verbPtr,
                nShow = 0,
            };
            hr = cm.InvokeCommand(ref info);
            return $"verb '{verb}' InvokeCommand hr=0x{hr:X8}";
        }
        catch (Exception e)
        {
            return $"verb '{verb}' threw {e.GetType().Name} 0x{e.HResult:X8}";
        }
        finally
        {
            if (verbPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(verbPtr);
            }

            if (hmenu != IntPtr.Zero)
            {
                DestroyMenu(hmenu);
            }

            if (pidl != IntPtr.Zero)
            {
                ILFree(pidl);
            }
        }
    }
}
