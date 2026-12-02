using System.Runtime.InteropServices;

namespace ShortcutLatch;

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214E6-0000-0000-C000-000000000046")]
internal interface IShellFolder
{
    [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, out uint eaten, out IntPtr pidl, ref uint attrs);
    [PreserveSig] int EnumObjects(IntPtr hwnd, int flags, out IntPtr enumIdList);
    [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
    [PreserveSig] int CreateViewObject(IntPtr hwnd, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetAttributesOf(uint cidl, IntPtr apidl, ref uint attrs);
    [PreserveSig] int GetUIObjectOf(IntPtr hwnd, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgf, out IntPtr ppv);
    [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr strret);
    [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr pidlOut);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214E4-0000-0000-C000-000000000046")]
internal interface IContextMenu
{
    [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
    [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFO info);
    [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint cch);
}

[StructLayout(LayoutKind.Sequential)]
internal struct CMINVOKECOMMANDINFO
{
    public uint cbSize;
    public uint fMask;
    public IntPtr hwnd;
    public IntPtr lpVerb;
    public IntPtr lpParameters;
    public IntPtr lpDirectory;
    public int nShow;
    public uint dwHotKey;
    public IntPtr hIcon;
}

/// <summary>
/// Runs a verb of the Recycle Bin item's own context menu ("undelete" = Restore, "delete" = delete permanently) on ONE item that is
/// parsed by its full path. The bin folder is never enumerated (that would list every drive's bin, including the owner's G:).
/// UI is suppressed (CMIC_MASK_FLAG_NO_UI); the call runs on its own STA thread with a timeout.
/// </summary>
internal static class ShellVerb
{
    private const uint CMIC_MASK_FLAG_NO_UI = 0x400, CMIC_MASK_NOASYNC = 0x100, CMF_NORMAL = 0;
    private static readonly Guid FolderIdRecycleBin = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");
    private static Guid iidShellFolder = new("000214E6-0000-0000-C000-000000000046");
    private static Guid iidContextMenu = new("000214E4-0000-0000-C000-000000000046");

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHGetKnownFolderIDList(ref Guid rfid, uint flags, IntPtr token, out IntPtr pidl);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHBindToObject(IntPtr psf, IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    /// <summary>Dialogs this process owns (title, class) found while a verb was blocked; answered with Yes (IDYES) if answerYes.</summary>
    public static List<string> DialogsOfThisProcess(bool answerYes)
    {
        var list = new List<string>();
        var pid = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var p);
            if (p == pid && IsWindowVisible(h))
            {
                var cls = new System.Text.StringBuilder(256);
                var txt = new System.Text.StringBuilder(256);
                GetClassNameW(h, cls, 256);
                GetWindowTextW(h, txt, 256);
                list.Add($"[{cls}] '{txt}'");
                if (answerYes && cls.ToString() == "#32770")
                {
                    PostMessageW(h, 0x0111 /* WM_COMMAND */, 6 /* IDYES */, IntPtr.Zero);
                }
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hmenu);

    public static string Invoke(string binItemPath, string verb, int timeoutMs = 20000, bool answerYes = false)
    {
        Guard.ThrowIfForbidden(binItemPath);
        if (!binItemPath.Contains(@"\$RECYCLE.BIN\", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("not a Recycle Bin path: " + binItemPath);
        }

        var result = "not run";
        var t = new Thread(() => result = InvokeSta(binItemPath, verb));
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        if (!t.Join(3000))
        {
            var dialogs = DialogsOfThisProcess(answerYes);
            if (dialogs.Count > 0)
            {
                Console.WriteLine("  windows of this process while the verb blocked: " + string.Join("; ", dialogs) + (answerYes ? " (answered IDYES)" : ""));
            }
        }

        return t.Join(timeoutMs) ? result : "TIMEOUT (a dialog may be waiting)";
    }

    private static string InvokeSta(string path, string verb)
    {
        IntPtr binPidl = IntPtr.Zero, item = IntPtr.Zero, hmenu = IntPtr.Zero, verbPtr = IntPtr.Zero;
        try
        {
            var id = FolderIdRecycleBin;
            var hr = SHGetKnownFolderIDList(ref id, 0, IntPtr.Zero, out binPidl);
            if (hr < 0)
            {
                return "SHGetKnownFolderIDList hr=0x" + hr.ToString("X8");
            }

            hr = SHBindToObject(IntPtr.Zero, binPidl, IntPtr.Zero, ref iidShellFolder, out var pf);
            if (hr < 0)
            {
                return "bind bin folder hr=0x" + hr.ToString("X8");
            }

            var bin = (IShellFolder)Marshal.GetObjectForIUnknown(pf);
            uint attrs = 0;
            hr = bin.ParseDisplayName(IntPtr.Zero, IntPtr.Zero, path, out _, out item, ref attrs);
            if (hr < 0)
            {
                return "bin ParseDisplayName(item path) hr=0x" + hr.ToString("X8") + " (not run; the bin is never enumerated)";
            }

            hr = bin.GetUIObjectOf(IntPtr.Zero, 1, [item], ref iidContextMenu, IntPtr.Zero, out var pcm);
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

            if (item != IntPtr.Zero)
            {
                ILFree(item);
            }

            if (binPidl != IntPtr.Zero)
            {
                ILFree(binPidl);
            }
        }
    }
}
