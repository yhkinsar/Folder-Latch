using System.Text;
using System.Text.Json.Nodes;

namespace FuncTest;

internal static partial class Scenarios
{
    // Files of the Japanese-named test folder (tools/testenv: New-RealFiles 'プライベート 写真').
    private static readonly string JpTripDir = Path.Combine("写真 アルバム", "旅行 2026");
    private static readonly string JpKyoto = Path.Combine(JpTripDir, "京都の写真.jpg");
    private static readonly string JpMemo = "メモ.txt";
    private static readonly string JpLetter = Path.Combine("ひらがな の てがみ", "てがみ 01.txt");
    private static readonly string JpKatakana = Path.Combine("カタカナ フォルダ", "ファイル 01.txt");
    private static readonly string JpFullWidth = Path.Combine("ＦＵＬＬ　ＷＩＤＴＨ　フォルダ", "全角　ファイル　１.txt");

    /// <summary>The long-named file (full path near MAX_PATH while the folder is at its own path), relative to the folder.</summary>
    private static string JpLong(string folder)
    {
        var dir = Directory.GetDirectories(folder).First(d => Path.GetFileName(d).StartsWith("長い名前", StringComparison.Ordinal));
        return Path.GetRelativePath(folder, Directory.GetFiles(dir).Single());
    }

    private static string JpRow(IntPtr main) =>
        Win.Children(main).Select(Win.AccName).FirstOrDefault(n => n.StartsWith(App.JpName + ",", StringComparison.Ordinal)) ?? "";

    private static void ShowJpRows(IntPtr main)
    {
        if (JpRow(main).Length == 0)
        {
            App.EnterCodeFromMain(main);
        }
    }

    private static bool UnlockJp(IntPtr main)
    {
        ShowJpRows(main);
        if (App.RowButton(main, App.JpName, "Unlock") is { } b)
        {
            Win.Click(b);
        }

        return WaitFor(() => Disk.State(App.Jp) == "Unlocked", 10_000);
    }

    private static bool NoJpNameIn(string text) => !text.Contains("写真", StringComparison.Ordinal) && !text.Contains("プライベート", StringComparison.Ordinal);

    /// <summary>
    /// 13. Japanese names (kanji, hiragana, katakana, full-width letters and spaces, a path near MAX_PATH): setup/adopt, the
    /// origin file and settings round-trip, shortcut scan + deny through a Recent .lnk and jump lists, Lock all / row lock /
    /// --lock / lock shortcut, repair, RECOVERY in Windows PowerShell 5.1, Remove, and migration from the v1.0 lock.
    /// </summary>
    private static void S13Japanese()
    {
        const string sc = "13-japanese";
        var main = FreshSetup(folders: [App.Jp]);
        Disk.State(App.Jp);
        var id = Disk.IdFolders.GetValueOrDefault(App.Jp) ?? "";
        Check(sc, "setup adopts the Japanese-named folder", "junction into the store, Adopted, all files",
            Disk.State(App.Jp) == "Unlocked" && Disk.SettingsStatus().GetValueOrDefault(App.Jp) == "Adopted" && CountOk(App.Jp),
            $"{Disk.State(App.Jp)}; {Disk.StatusText()}; {CountText(App.Jp)}");

        // <id>.origin: UTF-8 without BOM, the exact path + CRLF
        var originBytes = File.ReadAllBytes(id + ".origin");
        var expectedOrigin = new UTF8Encoding(false).GetBytes(App.Jp + "\r\n");
        Check(sc, "<id>.origin round-trip", "UTF-8 bytes of the path + CRLF, no BOM", originBytes.AsSpan().SequenceEqual(expectedOrigin),
            Encoding.UTF8.GetString(originBytes).TrimEnd(), Convert.ToHexString(originBytes.AsSpan(0, Math.Min(12, originBytes.Length))));

        // Settings file: the path survives as text; the id is DPAPI-protected (not the plain id)
        var settings = JsonNode.Parse(File.ReadAllText(App.Settings))!;
        var entry = settings["Folders"]!.AsArray().Single()!;
        var savedPath = (string?)entry["Path"];
        var savedId = (string?)entry["Id"] ?? "";
        Check(sc, "settings file round-trip (path text, protected id)", "Path equals the folder; Id saved and not the plain id",
            savedPath == App.Jp && savedId.Length > 40 && !savedId.Contains(Path.GetFileName(id), StringComparison.OrdinalIgnoreCase),
            savedPath ?? "(none)", $"Id length {savedId.Length}");

        // Synthetic Recent links and jump lists into the folder (file, subfolder, long name, hiragana and katakana files)
        var recent = App.RecentTest;
        if (Directory.Exists(recent))
        {
            Directory.Delete(recent, true);
        }

        Directory.CreateDirectory(recent);
        var longRel = JpLong(App.Jp);
        var links = new (string Lnk, string Rel, bool IsDir)[]
        {
            ("京都の写真.jpg.lnk", JpKyoto, false),
            ("旅行 2026.lnk", JpTripDir, true),
            ("長い名前.lnk", longRel, false),
        };
        foreach (var (lnk, rel, _) in links)
        {
            Links.Create(Path.Combine(recent, lnk), Path.Combine(App.Jp, rel));
        }

        var tmp = Path.Combine(recent, "tmp");
        Directory.CreateDirectory(tmp);
        var jl1 = Links.Create(Path.Combine(tmp, "a.lnk"), Path.Combine(App.Jp, JpLetter));
        var jl2 = Links.Create(Path.Combine(tmp, "b.lnk"), Path.Combine(App.Jp, JpKatakana));
        Directory.Delete(tmp, true);
        Links.WriteCustom(Path.Combine(recent, "5f7b5f1e01b83767.customDestinations-ms"), [jl1]);
        Links.WriteAutomatic(Path.Combine(recent, "a7bd71699cd38d1c.automaticDestinations-ms"), [jl2]);
        var targets = links.Select(l => (Rel: l.Rel, IsDir: l.IsDir)).Concat([(Rel: JpLetter, IsDir: false), (Rel: JpKatakana, IsDir: false)]).ToList();
        var resolved = links.Select(l => Links.Resolve(Path.Combine(recent, l.Lnk))).ToList();
        Check(sc, "links into the Japanese folder resolve while unlocked", "each .lnk resolves to its Japanese path",
            resolved.Zip(links).All(x => string.Equals(x.First, Path.Combine(App.Jp, x.Second.Rel), StringComparison.OrdinalIgnoreCase)
                                        || string.Equals(x.First, Path.Combine(id, x.Second.Rel), StringComparison.OrdinalIgnoreCase)),
            string.Join(" | ", resolved), $"long target {Path.Combine(App.Jp, longRel).Length} chars, in the store {Path.Combine(id, longRel).Length}");

        // Lock all (window button)
        File.Delete(App.UiLog);
        Win.Click(Win.Child(main, "Lock &all"));
        var locked = WaitFor(() => Disk.State(App.Jp) == "Locked", 10_000);
        Thread.Sleep(500);
        var open = targets.Where(t => t.IsDir ? Disk.Listable(Path.Combine(id, t.Rel)) : Disk.CanRead(Path.Combine(id, t.Rel))).Select(t => t.Rel).ToList();
        Check(sc, "Lock all: folder gone, every target denied by its store path", "Locked; 5/5 targets denied (file, folder, long name, jump-list entries)",
            locked && open.Count == 0 && !Disk.Exists(Path.Combine(App.Jp, JpKyoto)), $"{Disk.State(App.Jp)}; open: {string.Join(", ", open)}");
        Check(sc, "known gap: an untargeted file opens by its exact store path", "メモ.txt readable", Disk.CanRead(Path.Combine(id, JpMemo)), Disk.ReadError(Path.Combine(id, JpMemo)));
        var record = File.ReadAllLines(id + ".denies", Encoding.UTF8);
        var tLines = record.Where(l => l.StartsWith("T ", StringComparison.Ordinal)).ToList();
        Check(sc, "deny record with Japanese paths", "5 T lines naming the store paths (UTF-8), last line 'state locked'",
            tLines.Count == 5 && tLines.All(l => File.Exists(l[37..]) || Directory.Exists(l[37..])) && record.Last() == "state locked",
            $"{tLines.Count} T lines; last '{record.Last()}'", string.Join(" | ", tLines.Select(l => l[37..])));
        var log = App.UiLogText();
        Check(sc, "tray texts name no folder", "no Japanese folder name in tooltips/balloons", NoJpNameIn(log), Env.Tail(log, 200));

        // Unlock from the row: everything opens again, no deny left
        var unlocked = UnlockJp(main);
        var denyAfter = Disk.DenyScan(App.Jp);
        Check(sc, "unlock: all files, no deny left", "Unlocked, counts match, 0 objects with a deny, links resolve and open",
            unlocked && CountOk(App.Jp) && denyAfter.WithDeny == 0
            && links.All(l => Links.Resolve(Path.Combine(recent, l.Lnk)) is var r && (l.IsDir ? Disk.Listable(r) : Disk.CanRead(r))),
            $"{Disk.State(App.Jp)}; {CountText(App.Jp)}; denies {denyAfter.WithDeny} {string.Join(",", denyAfter.Examples)}");
        var row = JpRow(main);
        Check(sc, "row shows the Japanese name", "'プライベート 写真, Unlocked'", row.StartsWith(App.JpName + ", Unlocked", StringComparison.Ordinal), row);

        // Row Lock button
        if (App.RowButton(main, App.JpName, "Lock this folder") is { } lb)
        {
            Win.Click(lb);
        }

        Check(sc, "row Lock button", "Locked", WaitFor(() => Disk.State(App.Jp) == "Locked", 10_000), Disk.State(App.Jp));
        UnlockJp(main);

        // --lock from a second process
        using (var p = App.Start("--lock"))
        {
            var exited = p.WaitForExit(15_000);
            Check(sc, "--lock", "exit 0, Locked", exited && p.ExitCode == 0 && Disk.State(App.Jp) == "Locked", $"exit {(exited ? p.ExitCode : -1)}; {Disk.State(App.Jp)}");
        }

        // Lock shortcut after a restart (also the settings round-trip: the protected id is read back)
        App.Kill();
        EditSettings(s => { s["HotkeyEnabled"] = true; s["LockHotkey"] = "Ctrl+Alt+Shift+F9"; });
        main = Restart();
        Thread.Sleep(800);
        var afterRestart = UnlockJp(main);
        Check(sc, "restart: settings read back, folder unlocks (DPAPI id)", "Unlocked through the saved id", afterRestart && CountOk(App.Jp),
            $"{Disk.State(App.Jp)}; {Disk.StatusText()}");
        File.Delete(App.UiLog);
        foreach (var w in Win.TopWindows(false))
        {
            Win.PostMessage(w, Win.WM_HOTKEY, 0x4C41, 0);
        }

        Check(sc, "lock shortcut (WM_HOTKEY)", "Locked + balloon 'All folders locked.'",
            WaitFor(() => Disk.State(App.Jp) == "Locked", 5000) && WaitFor(() => App.UiLogText().Contains("All folders locked."), 3000),
            Disk.State(App.Jp), Env.Tail(App.UiLogText(), 200));

        // Repair after an outside change: the junction deleted while unlocked → locked again by itself
        main = App.ShowMain();
        UnlockJp(main);
        Thread.Sleep(1000);
        Env.Rmdir(App.Jp);
        var repairMs = TimeTo(() => Disk.State(App.Jp) == "Locked", 10_000, 10);
        Check(sc, "repair: junction deleted while unlocked → locked again", "Locked without action", repairMs >= 0, Disk.State(App.Jp), $"{repairMs} ms");
        WaitFor(() =>
        {
            try
            {
                using var r = new StreamReader(new FileStream(id + ".denies", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return r.ReadToEnd().TrimEnd().EndsWith("state locked", StringComparison.Ordinal);
            }
            catch (IOException)
            {
                return false; // being written: try again
            }
        }, 10_000);
        Thread.Sleep(1000);

        // RECOVERY 2.1-2.5 in Windows PowerShell 5.1 (app not running), on the locked test folder
        App.Kill();
        var script = Path.Combine(Path.GetTempPath(), "folderlatch-functest", "recovery-jp.ps1");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        var store = Disk.StoreOf(App.Jp);
        string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var lines = new[]
        {
            $"$store = {Q(store)}",
            "icacls $store /remove:d '*S-1-1-0'",
            "Get-ChildItem -LiteralPath $store -Force -Filter '*.origin' | ForEach-Object { $_.BaseName + '   ' + (Get-Content -LiteralPath $_.FullName -Encoding UTF8) }",
            $"$id = {Q(Path.GetFileName(id))}",
            $"$old = {Q(App.Jp)}",
            "$folder = \"$store\\$id\"",
            "icacls $folder /remove:d '*S-1-1-0'",
            "Get-Content -LiteralPath \"$folder.denies\" -Encoding UTF8 | Where-Object { $_ -like 'T *' } | ForEach-Object { icacls $_.Substring(37) /remove:d '*S-1-1-0' }",
            "if (Test-Path -LiteralPath $old) { [System.IO.Directory]::Delete($old) }",
            "Move-Item -LiteralPath $folder -Destination $old",
            "Remove-Item -LiteralPath \"$folder.denies\", \"$folder.origin\" -ErrorAction SilentlyContinue",
            "icacls $old",
            "Get-ChildItem -LiteralPath $old -Recurse -Force | Measure-Object",
            "Get-ChildItem -LiteralPath $store -Force",
            "Get-ChildItem -LiteralPath $store -Force -File | Remove-Item -Force",
            "[System.IO.Directory]::Delete($store)",
        };
        File.WriteAllText(script, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(true)); // a saved .ps1 needs the BOM in 5.1
        var ps = Env.RunProcess(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
            $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"", 600_000);
        var recScan = Disk.DenyScan(App.Jp);
        Check(sc, "RECOVERY 2.1-2.5 in Windows PowerShell 5.1", "folder back at its Japanese path, all files, no deny anywhere, store gone",
            Disk.State(App.Jp) == "RealFolder" && CountOk(App.Jp) && recScan.WithDeny == 0 && !Disk.Exists(store),
            $"{Disk.State(App.Jp)}; {CountText(App.Jp)}; denies {recScan.WithDeny} {string.Join(", ", recScan.Examples)}; store {Disk.Exists(store)}",
            $"exit {ps.Code}; " + Env.Tail(ps.Output.Replace("\r", " ").Replace("\n", " "), 600));
        File.Delete(script);

        // The app still lists it: put back by hand → Remove (the last folder) forgets it
        main = Restart();
        ShowJpRows(main);
        row = JpRow(main);
        var sf = App.OpenSettings(main);
        Flows.RemoveRow(sf, App.JpName);
        Win.Click(Win.Child(sf, "Save"));
        var confirm = App.WaitBox() ?? (IntPtr.Zero, "(no confirmation)");
        if (confirm.Box != IntPtr.Zero)
        {
            Win.ClickDialogButton(confirm.Box, 6);
        }

        var info = App.WaitBox(20_000);
        if (info is { } i1)
        {
            Win.ClickDialogButton(i1.Box, 2);
        }

        var exited1 = App.WaitExit(15_000);
        Check(sc, "put back by hand → needs attention, Remove forgets it", "row 'A normal folder again', app exits, folder unchanged, no settings",
            row.Contains("A normal folder again") && exited1 && Disk.State(App.Jp) == "RealFolder" && CountOk(App.Jp) && !File.Exists(App.Settings),
            row, $"exited {exited1}; {CountText(App.Jp)}; settings {File.Exists(App.Settings)}");
        App.Kill();

        // Migration from the v1.0 lock on the Japanese folder
        Env.Reset();
        var v1Settings = Path.Combine(App.ERoot, "app-v1", "folderlatch.settings.json");
        var v1 = JsonNode.Parse(File.ReadAllText(v1Settings))!.AsObject();
        v1["Folders"] = new JsonArray(new JsonObject { ["Path"] = App.Jp });
        File.WriteAllText(v1Settings, v1.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        var v1Lock = Env.Pwsh("Lock-TestEnvV1.ps1", "", 600_000);
        var v1Deny = Disk.Denies(App.Jp);
        Check(sc, "v1.0 lock of the Japanese folder", "inherited Deny Everyone (Locked-v1)", v1Lock.Code == 0 && v1Deny.Contains("ContainerInherit"), v1Deny, Env.Tail(v1Lock.Output, 200));
        File.Copy(v1Settings, Path.Combine(App.ExeDir, "folderlatch.settings.json"), true);

        var visible = new List<string>();
        var stop = false;
        var watcher = new Thread(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                if (Disk.Exists(App.Jp) && Disk.Listable(App.Jp) && Disk.SettingsStatus().GetValueOrDefault(App.Jp) != "Adopted")
                {
                    lock (visible)
                    {
                        visible.Add($"{DateTime.Now:HH:mm:ss.fff} status {Disk.SettingsStatus().GetValueOrDefault(App.Jp)}");
                    }
                }

                Thread.Sleep(5);
            }
        }) { IsBackground = true };
        watcher.Start();
        App.Launch();
        main = App.WaitMain(30_000);
        var adopted = WaitFor(() => Disk.SettingsStatus().GetValueOrDefault(App.Jp) == "Adopted", 120_000);
        Volatile.Write(ref stop, true);
        watcher.Join();
        Check(sc, "migration: never visible, ends Adopted and locked", "Adopted, Locked, v1 settings copy gone, never listable meanwhile",
            adopted && Disk.State(App.Jp) == "Locked" && visible.Count == 0 && !File.Exists(Path.Combine(App.ExeDir, "folderlatch.settings.json")),
            $"{Disk.StatusText()}; {Disk.State(App.Jp)}; visible {visible.Count}", string.Join("; ", visible.Take(3)));
        var migratedOk = UnlockJp(main);
        var migScan = Disk.DenyScan(App.Jp);
        Check(sc, "migrated folder unlocks: all files, no old deny", "Unlocked, counts match, 0 objects with a deny",
            migratedOk && CountOk(App.Jp) && migScan.WithDeny == 0, $"{Disk.State(App.Jp)}; {CountText(App.Jp)}; denies {migScan.WithDeny} {string.Join(", ", migScan.Examples)}");

        // Remove (locked) → moved back as a normal folder
        Win.Click(Win.Child(main, "Lock &all"));
        WaitFor(() => Disk.State(App.Jp) == "Locked", 10_000);
        main = App.ShowMain();
        sf = App.OpenSettings(main);
        Flows.RemoveRow(sf, App.JpName);
        Win.Click(Win.Child(sf, "Save"));
        confirm = App.WaitBox() ?? (IntPtr.Zero, "(no confirmation)");
        if (confirm.Box != IntPtr.Zero)
        {
            Win.ClickDialogButton(confirm.Box, 6);
        }

        info = App.WaitBox(20_000);
        if (info is { } i2)
        {
            Win.ClickDialogButton(i2.Box, 2);
        }

        var exited2 = App.WaitExit(15_000);
        var remScan = Disk.DenyScan(App.Jp);
        Check(sc, "Remove of the locked Japanese folder", "moved back: real folder, all files, no deny, store gone, app exits",
            exited2 && Disk.State(App.Jp) == "RealFolder" && CountOk(App.Jp) && remScan.WithDeny == 0 && !Disk.Exists(store),
            $"exited {exited2}; {Disk.State(App.Jp)}; {CountText(App.Jp)}; denies {remScan.WithDeny}; store {Disk.Exists(store)}");
        App.Kill();
        Directory.Delete(recent, true);
    }
}
