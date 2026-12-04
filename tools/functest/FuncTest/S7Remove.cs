using System.Text.Json;

namespace FuncTest;

internal static partial class Scenarios
{
    private static (long Files, long Dirs) Expected(string folder)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(App.ERoot, "testenv.json")));
        foreach (var f in doc.RootElement.GetProperty("Folders").EnumerateArray())
        {
            if (string.Equals(f.GetProperty("Path").GetString(), folder, StringComparison.OrdinalIgnoreCase))
            {
                return (f.GetProperty("ExpectedFiles").GetInt64(), f.GetProperty("ExpectedFolders").GetInt64());
            }
        }

        return (-1, -1);
    }

    private static string CountText(string folder)
    {
        var c = Disk.Count(folder);
        var e = Expected(folder);
        return $"{Path.GetFileName(folder)} {c.Files}/{c.Dirs} (expected {e.Files}/{e.Dirs}, errors {c.Errors})";
    }

    private static bool CountOk(string folder)
    {
        var c = Disk.Count(folder);
        var e = Expected(folder);
        return c.Files == e.Files && c.Dirs == e.Dirs && c.Errors == 0;
    }

    private static string StoreH => Disk.StoreOf(App.Docs);

    /// <summary>7. Remove folders in Settings: release (moved back), refused while open / conflict; last folder → settings deleted, app exits.</summary>
    private static void S7Remove()
    {
        const string sc = "7-remove";
        var main = FreshSetup();
        LockAllUi(main);

        // Remove a locked folder (and turn Start with Windows on, so removing the last folder must turn it off)
        var sf = App.OpenSettings(main);
        Flows.SetToggle(sf, "Start with Windows (in the tray)", true);
        var row = App.Rows(sf);
        Flows.RemoveRow(sf, "Private-Photos");
        var rowsAfter = Flows.FolderRows(sf);
        var boxes = Flows.Accept(sf, "Save", 3000);
        Win.WaitGone(sf, 10_000);
        var released = WaitFor(() => Disk.State(App.Photos) == "RealFolder", 10_000);
        Check(sc, "remove a locked folder → moved back as a normal folder", "Photos real folder, no deny, all files, not in settings",
            released && Disk.Denies(App.Photos).Length == 0 && CountOk(App.Photos) && !Disk.SettingsStatus().ContainsKey(App.Photos) && boxes.Count == 0,
            $"{Disk.State(App.Photos)}; {CountText(App.Photos)}; settings: {Disk.StatusText()}; boxes: {string.Join(" / ", boxes)}");
        var attrs = Disk.Attr(App.Photos);
        Check(sc, "released folder attributes", "not Hidden/System", attrs is { } a && !a.HasFlag(FileAttributes.Hidden) && !a.HasFlag(FileAttributes.System), attrs?.ToString() ?? "");
        Check(sc, "other folders unaffected", "Big and Docs still Locked", Disk.State(App.Big) == "Locked" && Disk.State(App.Docs) == "Locked", Disk.States());
        Check(sc, "Start with Windows on → Run value", "written", Disk.RunKey() != "(absent)", Disk.RunKey());

        // Remove refused while a file inside is open
        EnsureUnlocked(main, "Private-Docs");
        var open = new FileStream(Path.Combine(App.Docs, @"Letters\letter1.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            sf = App.OpenSettings(main);
            Flows.RemoveRow(sf, "Private-Docs");
            Win.Click(Win.Child(sf, "Save"));
            var err = App.WaitBox(15_000);
            var errText = err?.Text ?? "(no message)";
            if (err is { } e1)
            {
                Win.ClickDialogButton(e1.Box, 2);
            }

            Thread.Sleep(500);
            Check(sc, "remove refused while a file inside is open", "message, folder stays in FolderLatch and unlocked",
                errText.Contains("could not be added or removed") && Disk.SettingsStatus().ContainsKey(App.Docs) && Disk.State(App.Docs) == "Unlocked",
                $"'{errText}'; {Disk.State(App.Docs)}; settings has Docs: {Disk.SettingsStatus().ContainsKey(App.Docs)}");
        }
        finally
        {
            open.Dispose();
        }

        main = App.ShowMain();
        sf = App.OpenSettings(main);
        Flows.RemoveRow(sf, "Private-Docs");
        boxes = Flows.Accept(sf, "Save", 3000);
        Win.WaitGone(sf, 10_000);
        var docsBack = WaitFor(() => Disk.State(App.Docs) == "RealFolder", 10_000);
        Check(sc, "remove works once the file is closed; empty store deleted", "Docs real folder, all files, H: store gone",
            docsBack && CountOk(App.Docs) && !Disk.Exists(StoreH) && boxes.Count == 0, $"{Disk.State(App.Docs)}; {CountText(App.Docs)}; H store exists {Disk.Exists(StoreH)}; boxes {string.Join(" / ", boxes)}");

        // Conflict: something else at the locked path → Remove refused in Settings
        if (Disk.State(App.Big) != "Locked")
        {
            LockAllUi(App.ShowMain());
        }

        // First an EMPTY folder at the path (2.0.2: a Conflict too, never removed; before the code it shows Locked).
        Directory.CreateDirectory(App.Big);
        main = App.ShowMain();
        Thread.Sleep(2500);
        var emptyHdr = App.Header(main);
        Check(sc, "an empty folder at a locked path is left alone and shows Locked before the code", "still there and empty; header 'Locked.'",
            Directory.Exists(App.Big) && !File.GetAttributes(App.Big).HasFlag(FileAttributes.ReparsePoint) && !Directory.EnumerateFileSystemEntries(App.Big).Any()
            && emptyHdr.StartsWith("Locked.", StringComparison.Ordinal), $"{Disk.State(App.Big)}; header '{emptyHdr}'");
        File.WriteAllText(Path.Combine(App.Big, "conflict.txt"), "x");
        Thread.Sleep(800);
        sf = App.OpenSettings(main);
        var bigRow = Flows.FolderRows(sf).FirstOrDefault(r => r.StartsWith("Private-Big")) ?? "";
        var remove = Win.Children(Win.Children(sf).FirstOrDefault(c => Win.AccName(c).StartsWith("Private-Big,"))).FirstOrDefault(c => Win.AccName(c) == "Remove from FolderLatch");
        Win.Click(remove);
        var conflict = App.WaitBox() ?? (IntPtr.Zero, "(no message)");
        if (conflict.Box != IntPtr.Zero)
        {
            Win.ClickDialogButton(conflict.Box, 2);
        }

        Win.Click(Win.Child(sf, "Cancel"));
        Win.WaitGone(sf);
        Check(sc, "remove refused for a conflict", "'Something else is now at the path of “Private-Big”...'", conflict.Text.Contains("Something else is now at the path"),
            conflict.Text, "row: " + bigRow);
        Directory.Delete(App.Big, true);
        Thread.Sleep(800);

        // Add a folder in Settings (adopted on Save), change the code and the tray name
        main = App.ShowMain();
        sf = App.OpenSettings(main);
        var addMsg = Flows.AddFolder(sf, App.Photos);
        Flows.SetCodes(sf, "newcode1", "newcode1");
        var name = Win.ChildByName(sf, "Tray name", "EDIT");
        if (name is { } nb)
        {
            Win.SetText(nb, "Notes");
        }

        boxes = Flows.Accept(sf, "Save", 3000);
        Win.WaitGone(sf, 10_000);
        var readded = WaitFor(() => Disk.State(App.Photos) == "Unlocked" && Disk.SettingsStatus().GetValueOrDefault(App.Photos) == "Adopted", 10_000);
        Check(sc, "add a folder in Settings → adopted on Save", "Photos junction, Adopted", addMsg.Length == 0 && readded && boxes.Count == 0,
            $"{Disk.State(App.Photos)}; {Disk.StatusText()}; add: '{addMsg}'; boxes {string.Join(" / ", boxes)}");
        Thread.Sleep(500);
        main = App.ShowMain();
        Check(sc, "tray name changes the window title and tooltip", "title 'Notes', tooltip 'Notes (...)'",
            Win.Title(main) == "Notes" && App.UiLogText().Contains("	tooltip	Notes ("), $"title '{Win.Title(main)}'", Env.Tail(App.UiLogText(), 200));
        Win.Click(Win.Child(main, "Lock &all"));
        WaitFor(() => Disk.AllState("Locked") || Disk.State(App.Docs) == "RealFolder", 5000);
        Win.Click(Win.Child(main, "&Unlock…"));
        var pr = Win.WaitTop(h => h != main && Win.Title(h).StartsWith("Unlock ")) ?? throw new Exception("no prompt");
        App.EnterCode(pr, App.Code, "Unlock");
        Thread.Sleep(500);
        var oldRefused = Win.IsWindowVisible(pr) && Win.AllTexts(pr).Any(t => t.Contains("Wrong code"));
        App.EnterCode(pr, "newcode1", "Unlock");
        var newOk = Win.WaitGone(pr);
        Check(sc, "changed code: old code refused, new code works", "old → Wrong code; new → list", oldRefused && newOk && App.Rows(main).Count > 0,
            $"old refused {oldRefused}; new accepted {newOk}; rows {App.Rows(main).Count}");
        Win.Click(Win.Child(main, "&Hide list"));

        // Remove the last folders → release, settings deleted, Run value removed, app exits
        main = App.ShowMain();
        sf = App.OpenSettings(main, "newcode1");
        Flows.RemoveRow(sf, "Private-Big");
        Flows.RemoveRow(sf, "Private-Photos");
        Win.Click(Win.Child(sf, "Save"));
        var confirm = App.WaitBox() ?? throw new Exception("no remove-all confirmation");
        Check(sc, "remove last folder asks first", "'You removed every folder...'", confirm.Text.Contains("You removed every folder"), confirm.Text);
        Win.ClickDialogButton(confirm.Box, 6);
        var info = App.WaitBox(20_000);
        Check(sc, "remove last folder: final message", "'FolderLatch no longer latches any folder...'", info?.Text.Contains("no longer latches any folder") == true, info?.Text ?? "(none)");
        if (info is { } i)
        {
            Win.ClickDialogButton(i.Box, 2);
        }

        var exited = App.WaitExit(15_000);
        Check(sc, "remove last folder: app exits", "exited", exited, exited ? "exited" : "still running");
        Check(sc, "remove last folder: folder back, settings deleted, Run value removed, no store",
            "Big and Photos real folders with all files; no folderlatch2.settings.json; Run absent; E: store gone",
            Disk.State(App.Big) == "RealFolder" && CountOk(App.Big) && Disk.State(App.Photos) == "RealFolder" && CountOk(App.Photos) && !File.Exists(App.Settings) && Disk.RunKey() == "(absent)" && !Disk.Exists(Disk.StoreOf(App.Big)),
            $"{Disk.State(App.Big)}; {CountText(App.Big)}; settings exists {File.Exists(App.Settings)}; Run {Disk.RunKey()}; store {Disk.Exists(Disk.StoreOf(App.Big))}");

        using (var p = App.Start("--lock"))
        {
            p.WaitForExit(15_000);
            Check(sc, "--lock without settings", "exit code 2, no message", p.ExitCode == 2, "exit " + p.ExitCode);
        }

        // A fresh start opens Setup again
        App.Launch();
        var setup = Win.WaitTop(h => Win.Title(h) == Flows.SetupTitle, 10_000);
        Check(sc, "next start opens Setup", "Setup window", setup is not null, setup is null ? "no Setup" : "Setup shown");
        App.Kill();

        var (code, output) = Env.Pwsh("Get-TestEnvState.ps1");
        Check(sc, "environment clean after removing everything", "all Unlocked, no stores", code == 0 && !output.Contains("Absent") && !output.Contains("Locked-v1"), Env.Tail(output, 400));
    }
}
