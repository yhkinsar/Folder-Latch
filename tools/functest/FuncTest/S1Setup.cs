using System.Runtime.InteropServices;

namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>1. Fresh setup: refusals, validation, adopt on Start, Start with Windows off.</summary>
    private static void S1Setup()
    {
        const string sc = "1-setup";
        Env.Reset();
        var fx = Path.Combine(App.ERoot, "FT-Fixtures");
        var hfx = Path.Combine(App.HRoot, "FT-Fixtures");
        CleanFixtures(fx, hfx);
        Directory.CreateDirectory(fx);
        Directory.CreateDirectory(hfx);

        // Fixtures
        var junction = Path.Combine(fx, "Junction");
        Env.Mklink(junction, App.Control);
        var oldLock = Path.Combine(fx, "OldLock");
        Directory.CreateDirectory(oldLock);
        File.WriteAllText(Path.Combine(oldLock, "a.txt"), "x");
        Env.Icacls(oldLock, "/deny *S-1-1-0:(OI)(CI)(RD,X)");
        var elsewhere = Path.Combine(hfx, "Elsewhere");
        Directory.CreateDirectory(Path.Combine(elsewhere, "Victim"));
        Directory.CreateDirectory(Path.Combine(elsewhere, ".folderlatch-store"));
        var hasStore = Path.Combine(fx, "HasStore");
        Directory.CreateDirectory(Path.Combine(hasStore, ".folderlatch-store", "inner"));
        var cloud = Path.Combine(fx, "CloudLike");
        Directory.CreateDirectory(Path.Combine(cloud, "Sub"));
        var cloudRegistered = CloudFake.Register(cloud, out var cloudInfo);
        var substOk = !Directory.Exists(@"X:\") && Env.Cmd($"subst X: \"{App.ERoot}\"").Code == 0;

        try
        {
            var runKeyBefore = Disk.RunKey();
            App.Launch();
            var setup = Win.WaitTitle(Flows.SetupTitle, 15_000);
            Thread.Sleep(600);
            Check(sc, "Setup opens on first run", "window 'Set up FolderLatch'", true, "shown");

            var swin = Win.Child(setup, "Start with Windows (in the tray)");
            Check(sc, "Start with Windows ticked by default", "ticked", swin is { } s0 && Flows.IsChecked(s0), swin is null ? "not found" : Flows.IsChecked(swin.Value) ? "ticked" : "unticked");

            // Validation before any folder
            var v = Flows.Accept(setup, "Start");
            Check(sc, "Start without folder refused", "Add the folder you want to latch.", v.Any(t => t.Contains("Add the folder")), string.Join(" / ", v));

            // Refusals
            void Refuse(string step, string path, string expectContains, string candidateName, bool chooseCurrent = false)
            {
                var r = Flows.AddFolder(setup, path, chooseCurrent);
                var leaks = Leaks([r]).Where(l => !l.Contains(candidateName, StringComparison.OrdinalIgnoreCase) && !l.Contains("FolderLatch-Test") && !l.Contains(@"E:\") && !l.Contains(@"H:\")).ToList();
                var ok = r.Length > 0 && !r.StartsWith("dialog:") && r.Contains(expectContains, StringComparison.OrdinalIgnoreCase) && leaks.Count == 0;
                Check(sc, "refuse " + step, $"refused: ...{expectContains}... and names no other folder", ok, r.Length == 0 ? "ACCEPTED" : r, leaks.Count > 0 ? string.Join("; ", leaks) : path);
                if (r.Length == 0)
                {
                    Flows.RemoveRow(setup, Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path);
                }
            }

            Refuse("junction", junction, "link", "Junction");
            Refuse("folder inside a junction", Path.Combine(junction, "Sub"), "link", "Sub");
            if (substOk)
            {
                Refuse("folder on a subst drive", @"X:\Not-Latched", "link", "Not-Latched");
            }
            else
            {
                Check(sc, "refuse folder on a subst drive", "refused", false, "NOT RUN: X: in use or subst failed", "");
            }

            Refuse("network path", @"\\localhost\E$\FolderLatch-Test\Not-Latched", "network", "Not-Latched");
            if (cloudRegistered)
            {

                // A provider-less fake sync root is not a normal folder for the shell dialog: it returns a non-file-system
                // item (FolderLatch refuses it as a device path) or reports "location not available". Either way refused.
                var c1 = Flows.AddFolder(setup, cloud, chooseCurrentIfStuck: true);
                Check(sc, "refuse cloud sync root (CfRegisterSyncRoot fake)", "refused (cloud message only reachable with a real provider; CheckAdoptable covered by a unit test)",
                    c1.Length > 0, c1);
                var c2 = Flows.AddFolder(setup, Path.Combine(cloud, "Sub"), chooseCurrentIfStuck: true);
                Check(sc, "refuse folder inside a cloud sync root (fake)", "refused", c2.Length > 0, c2);
            }
            else
            {
                Check(sc, "refuse cloud sync root", "refused", false, "NOT RUN: could not register a fake sync root (" + cloudInfo + ")", "");
            }

            Refuse("drive root", @"E:\", "whole drive", "E:");
            Refuse("app's own folder", App.ExeDir, "", "app-v2");
            Refuse("folder with a FolderLatch store inside", hasStore, "contains FolderLatch storage", "HasStore");
            Refuse("path inside a store", Path.Combine(hasStore, ".folderlatch-store", "inner"), "storage", "inner");
            Refuse("v1-locked folder (latched elsewhere)", oldLock, "latched", "OldLock");
            Refuse("folder next to a foreign store (latched elsewhere)", Path.Combine(elsewhere, "Victim"), "latched", "Victim");
            var miss = Flows.AddFolder(setup, Path.Combine(fx, "NoSuch"));
            Check(sc, "refuse missing folder", "refused (by FolderLatch or already by the folder dialog)", miss.Length > 0, miss);

            // Control folder can be added (then removed again before Start)
            var rc = Flows.AddFolder(setup, App.Control);
            Check(sc, "Not-Latched can be added", "accepted", rc.Length == 0, rc.Length == 0 ? "accepted" : rc);
            if (rc.Length == 0)
            {
                Flows.RemoveRow(setup, "Not-Latched");
            }

            // The three folders
            foreach (var f in App.Folders)
            {
                var r = Flows.AddFolder(setup, f);
                Check(sc, "add " + Path.GetFileName(f), "accepted", r.Length == 0, r.Length == 0 ? "accepted" : r);
            }

            Refuse("same folder again", App.Big, "already", "Private-Big");
            Refuse("folder inside a listed folder", Path.Combine(App.Big, "Documents"), "", "Documents");
            Refuse("folder containing a listed folder (E: root, also the app's folder)", App.ERoot, "", "FolderLatch-Test");
            Refuse("folder containing a listed folder (H: root)", App.HRoot, "contains", "FolderLatch-Test");
            var rows = Flows.FolderRows(setup);
            Check(sc, "three rows listed", "3 rows 'Added when you save'", rows.Count == 3 && rows.All(r => r.Contains("Added when you save")), string.Join(" / ", rows));

            // Code validation
            Flows.SetCodes(setup, "abc", "abc");
            v = Flows.Accept(setup, "Start");
            Check(sc, "short code refused", "at least 4 characters", v.Any(t => t.Contains("at least")), string.Join(" / ", v));
            Flows.SetCodes(setup, App.Code, "test12345");
            v = Flows.Accept(setup, "Start");
            Check(sc, "mismatched codes refused", "don't match", v.Any(t => t.Contains("match")), string.Join(" / ", v));
            Check(sc, "nothing adopted before Start", "all three still real folders, no settings", App.Folders.All(f => Disk.State(f) == "RealFolder") && !File.Exists(App.Settings), Disk.States());

            Flows.SetCodes(setup, App.Code, App.Code);
            Flows.SetToggle(setup, "Start with Windows (in the tray)", false);
            Flows.SetToggle(setup, "Lock all when FolderLatch starts", false);
            v = Flows.Accept(setup, "Start");
            Check(sc, "default shortcut Ctrl+Alt+L checked at Start", "refused only if another app holds it (it does on this PC)",
                v.Count == 0 || v.Any(t => t.Contains("Ctrl+Alt+L is already used")), v.Count == 0 ? "free, accepted" : string.Join(" / ", v));
            Flows.SetToggle(setup, "Lock-all shortcut", false);
            var t0 = Environment.TickCount64;
            v = Flows.Accept(setup, "Start", 2000);
            Check(sc, "Start: no error messages", "none", v.Count == 0, v.Count == 0 ? "none" : string.Join(" / ", v));
            var main = App.WaitMain(30_000);
            var adoptMs = Environment.TickCount64 - t0;
            var adopted = WaitFor(() => Disk.AllState("Unlocked"), 10_000);
            Check(sc, "adopted on Start", "each folder is our junction (unlocked), store hidden", adopted, Disk.States(), $"window after {adoptMs} ms");
            var st = Disk.SettingsStatus();
            Check(sc, "settings v3 entries Adopted", "3 x Adopted", st.Count == 3 && st.Values.All(x => x == "Adopted"), Disk.StatusText());
            var storeAttr = Disk.Attr(Disk.StoreOf(App.Big));
            Check(sc, "store Hidden+System, unlistable", "Hidden, System, not listable",
                storeAttr is { } a && a.HasFlag(FileAttributes.Hidden) && a.HasFlag(FileAttributes.System) && !Disk.Listable(Disk.StoreOf(App.Big)) && !Disk.Listable(Disk.StoreOf(App.Docs)),
                $"{storeAttr}; listable E={Disk.Listable(Disk.StoreOf(App.Big))} H={Disk.Listable(Disk.StoreOf(App.Docs))}");
            var known = App.Folders.All(f => File.Exists(Path.Combine(f, "Readme-Private.txt")));
            Check(sc, "files reachable through the junction", "Readme-Private.txt readable in all three", known && App.Folders.All(f => Disk.CanRead(Path.Combine(f, "Readme-Private.txt"))), known.ToString());
            Check(sc, "Start with Windows off → Run key unchanged", runKeyBefore, Disk.RunKey() == runKeyBefore, Disk.RunKey());
            var header = App.Header(main);
            Check(sc, "window shows Unlocked", "header 'Unlocked. ...'", header.StartsWith("Unlocked."), header);
            Check(sc, "control folder untouched", "Not-Latched real, readable", Disk.State(App.Control) == "RealFolder" && Disk.CanRead(Path.Combine(App.Control, "public.txt")), Disk.State(App.Control));
        }
        finally
        {
            App.Kill();
            if (substOk)
            {
                Env.Cmd("subst X: /d");
            }

            if (cloudRegistered)
            {
                CloudFake.Unregister(cloud);
            }

            CleanFixtures(fx, hfx);
        }
    }

    private static void CleanFixtures(params string[] roots)
    {
        foreach (var root in roots)
        {
            Env.Guard(root + "\\x");
            if (!Directory.Exists(root))
            {
                continue;
            }

            // Junctions first (never delete through one), deny entries off, then delete.
            foreach (var d in Directory.EnumerateDirectories(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }).ToList())
            {
                if (Disk.IsJunction(d))
                {
                    Env.Rmdir(d);
                }
            }

            Env.Cmd($"icacls \"{root}\" /remove:d *S-1-1-0 /t /c /q");
            Env.Cmd($"attrib -h -s \"{root}\\*\" /s /d");
            try
            {
                Directory.Delete(root, true);
            }
            catch (Exception ex)
            {
                Log.Info("fixture cleanup: " + ex.Message);
            }
        }
    }
}

/// <summary>A fake cloud sync root (CfRegisterSyncRoot, no provider connected), so the cloud refusal can be tested.</summary>
internal static class CloudFake
{
    public static bool Register(string path, out string info)
    {
        try
        {
            var reg = new CF_SYNC_REGISTRATION
            {
                StructSize = (uint)Marshal.SizeOf<CF_SYNC_REGISTRATION>(),
                ProviderName = "FolderLatchFuncTest",
                ProviderVersion = "1.0",
                ProviderId = new Guid("6f1b4a52-3d7e-4b2a-9c55-0a1f2e3d4c5b"),
            };
            var id = System.Text.Encoding.Unicode.GetBytes("functest");
            var h = GCHandle.Alloc(id, GCHandleType.Pinned);
            try
            {
                reg.SyncRootIdentity = h.AddrOfPinnedObject();
                reg.SyncRootIdentityLength = (uint)id.Length;
                var pol = new CF_SYNC_POLICIES { StructSize = (uint)Marshal.SizeOf<CF_SYNC_POLICIES>() };
                var hr = CfRegisterSyncRoot(path, ref reg, ref pol, 0);
                var probe = new byte[64];
                var q = CfGetSyncRootInfoByPath(path, 0, probe, (uint)probe.Length, out _);
                info = $"register hr 0x{hr:X8}, CfGetSyncRootInfoByPath hr 0x{q:X8}";
                Log.Info("cloud fake: " + info);
                return hr >= 0;
            }
            finally
            {
                h.Free();
            }
        }
        catch (Exception ex)
        {
            info = ex.Message;
            return false;
        }
    }

    public static void Unregister(string path)
    {
        try
        {
            CfUnregisterSyncRoot(path);
        }
        catch (Exception)
        {
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CF_SYNC_REGISTRATION
    {
        public uint StructSize;
        public string ProviderName;
        public string ProviderVersion;
        public IntPtr SyncRootIdentity;
        public uint SyncRootIdentityLength;
        public IntPtr FileIdentity;
        public uint FileIdentityLength;
        public Guid ProviderId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CF_SYNC_POLICIES
    {
        public uint StructSize;
        public ushort HydrationPrimary, HydrationModifier;
        public ushort PopulationPrimary, PopulationModifier;
        public uint InSync;
        public uint HardLink;
        public uint PlaceholderManagement;
    }

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    private static extern int CfRegisterSyncRoot(string path, ref CF_SYNC_REGISTRATION reg, ref CF_SYNC_POLICIES pol, int flags);

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    private static extern int CfUnregisterSyncRoot(string path);

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    private static extern int CfGetSyncRootInfoByPath(string path, int infoClass, byte[] info, uint length, out uint returned);
}
