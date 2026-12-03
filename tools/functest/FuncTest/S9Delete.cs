using System.Runtime.InteropServices;
using System.Security.Principal;

namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>9. Delete / move attempts on a LOCKED folder's store and id folder from the shell and the command line: nothing lost.</summary>
    private static void S9DeleteAttempts()
    {
        const string sc = "9-delete";
        var main = FreshSetup();
        foreach (var f in App.Folders)
        {
            Disk.State(f);
        }

        LockAllUi(main);
        var storeE = Disk.StoreOf(App.Big);
        var idPhotos = Disk.IdFolders[App.Photos];
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        var bin = $@"E:\$RECYCLE.BIN\{sid}";
        HashSet<string> BinNames() => Directory.Exists(bin) ? Directory.GetFileSystemEntries(bin).Select(Path.GetFileName).ToHashSet()! : [];

        void Attempt(string step, string target, Func<string> action)
        {
            Env.Guard(target);
            var binBefore = BinNames();
            var result = action();
            Thread.Sleep(800);
            var binNew = BinNames().Except(binBefore).ToList();
            // Safety net: if a locked folder reached the bin, put it back (rename the $R item to its old place).
            foreach (var r in binNew.Where(n => n.StartsWith("$R", StringComparison.Ordinal)))
            {
                try
                {
                    Directory.Move(Path.Combine(bin, r), target);
                    File.Delete(Path.Combine(bin, "$I" + r[2..]));
                }
                catch (Exception ex)
                {
                    Log.Info("restore from bin failed: " + ex.Message);
                }
            }

            var stillThere = Disk.Exists(target);
            Check(sc, step, "refused or harmless; target still there; folders still Locked; nothing in the Recycle Bin",
                stillThere && binNew.Count == 0 && Disk.AllState("Locked"), $"{result}; exists {stillThere}; new bin items {binNew.Count}; {Disk.States()}");
        }

        Attempt("store: shell recycle (FOF_ALLOWUNDO)", storeE, () => ShellDelete(storeE, recycle: true));
        Attempt("store: shell permanent delete", storeE, () => ShellDelete(storeE, recycle: false));
        Attempt("store: cmd rd /s /q", storeE, () => { var r = Env.Cmd($"rd /s /q \"{storeE}\""); return $"exit {r.Code} {r.Output}"; });
        Attempt("store: PowerShell Remove-Item -Recurse -Force", storeE,
            () => { var r = Env.RunProcess("pwsh", $"-NoProfile -Command \"Remove-Item -LiteralPath '{storeE}' -Recurse -Force\""); return $"exit {r.Code} {Env.Tail(r.Output, 120)}"; });
        Attempt("id folder: shell recycle", idPhotos, () => ShellDelete(idPhotos, recycle: true));
        Attempt("id folder: cmd rd /s /q", idPhotos, () => { var r = Env.Cmd($"rd /s /q \"{idPhotos}\""); return $"exit {r.Code} {r.Output}"; });
        Attempt("id folder: cmd del /s /q", idPhotos, () => { var r = Env.Cmd($"del /s /q \"{idPhotos}\\*\""); return $"exit {r.Code} {Env.Tail(r.Output, 120)}"; });

        // Cross-volume move of the store (E: → H:) is refused; same-volume move works and moves the lock with it (then back)
        var dest = Path.Combine(App.HRoot, "FT-MoveDest");
        Directory.CreateDirectory(dest);
        Attempt("store: cross-volume shell move to H:", storeE, () => ShellMove(storeE, dest));
        var leftAtDest = Directory.GetFileSystemEntries(dest).Length;
        Check(sc, "cross-volume move left nothing at the destination", "empty", leftAtDest == 0, $"{leftAtDest} entries");
        Directory.Delete(dest, true);

        var sameVol = Path.Combine(App.ERoot, "FT-MoveDest");
        Directory.CreateDirectory(sameVol);
        var mv = ShellMove(storeE, sameVol);
        var moved = Path.Combine(sameVol, ".folderlatch-store");
        var movedOk = Disk.Exists(moved) && !Disk.Listable(moved);
        Thread.Sleep(1500);
        var whileMoved = $"Big={Disk.State(App.Big)} Photos={Disk.State(App.Photos)}";
        if (Disk.Exists(moved))
        {
            Directory.Move(moved, storeE);
        }

        Directory.Delete(sameVol);
        Check(sc, "store: same-volume shell move (works; lock moves with it)", "moved store still unlistable; old paths stay absent; moved back → Locked",
            movedOk && WaitFor(() => Disk.AllState("Locked"), 5000), $"{mv}; while moved: {whileMoved}; after: {Disk.States()}");

        // Nothing lost
        App.EnterCodeFromMain(App.ShowMain());
        main = App.ShowMain();
        foreach (var f in App.Folders)
        {
            Win.Click(App.RowButton(main, Path.GetFileName(f), "Unlock"));
        }

        WaitFor(() => Disk.AllState("Unlocked"), 10_000);
        Check(sc, "nothing lost after all attempts", "every folder has all its files and folders", App.Folders.All(CountOk), string.Join("; ", App.Folders.Select(CountText)));
        App.Kill();
    }

    private static string ShellDelete(string path, bool recycle)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = path + "\0\0",
            fFlags = (ushort)(0x4 | 0x10 | 0x400 | (recycle ? 0x40 : 0)), // SILENT | NOCONFIRMATION | NOERRORUI | ALLOWUNDO
        };
        var rc = SHFileOperation(ref op);
        return $"SHFileOperation delete rc 0x{rc:X} aborted {op.fAnyOperationsAborted}";
    }

    private static string ShellMove(string path, string destDir)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 1, // FO_MOVE
            pFrom = path + "\0\0",
            pTo = destDir + "\0\0",
            fFlags = 0x4 | 0x10 | 0x400 | 0x200,
        };
        var rc = SHFileOperation(ref op);
        return $"SHFileOperation move rc 0x{rc:X} aborted {op.fAnyOperationsAborted}";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
