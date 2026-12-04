using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FuncTest;

internal static partial class Scenarios
{
    /// <summary>Debug seam of the app: an elevation request is recorded here instead of calling runas.</summary>
    private static readonly string ElevationLog = Path.Combine(App.ERoot, "functest-elevation.log");

    private const string RecoverButton = "&Recover folders…";

    private static JsonObject ReadSettingsJson() => JsonNode.Parse(File.ReadAllText(App.Settings))!.AsObject();

    private static JsonObject SettingsEntry(JsonObject settings, string folder) =>
        settings["Folders"]!.AsArray().Select(n => n!.AsObject())
            .First(o => string.Equals((string?)o["Path"], folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>The options a recovery must not change (code hash, shortcut, auto-lock, ...), as one string.</summary>
    private static string Options(JsonObject settings) =>
        string.Join("|", new[] { "CodeSalt", "CodeHash", "CodeIterations", "TrayName", "AutoLockMinutes", "LockOnWindowsLock", "LockOnStart", "HotkeyEnabled", "LockHotkey" }
            .Select(k => k + "=" + settings[k]?.ToJsonString()));

    private static string IdOf(string folder) => (string?)SettingsEntry(ReadSettingsJson(), folder)["Id"] ?? "(none)";

    private static bool ElevationRequested => File.Exists(ElevationLog) && File.ReadAllText(ElevationLog).Trim().Length > 0;

    /// <summary>Clicks Recover folders…, enters <paramref name="code"/>, returns the prompt (still open if the code was wrong).</summary>
    private static IntPtr RecoverWithCode(IntPtr main, string code)
    {
        Win.Click(Win.Child(main, RecoverButton) ?? throw new Exception("no Recover folders button"));
        var prompt = Win.WaitTop(h => h != main && Win.Title(h) == "Recover folders") ?? throw new Exception("no recover code prompt");
        App.EnterCode(prompt, code, "Continue");
        return prompt;
    }

    /// <summary>Runs the hidden elevated-helper command line NON-elevated (plain CreateProcess) and returns its exit code.</summary>
    private static int RunHelper(string args)
    {
        var p = App.Start(OwnershipSwitch + " " + args);
        return p.WaitForExit(30_000) ? p.ExitCode : -1;
    }

    private const string OwnershipSwitch = "--recover-ownership";

    /// <summary>
    /// 14. Recover folders, same Windows account (TESTING R is the reinstall case with a second account): the ids in the
    /// settings are damaged, missing or not DPAPI data; before the code the app shows only Locked/Unlocked, after it the rows say so and Recover asks for the
    /// code (a wrong one changes nothing), never asks for elevation (the user owns everything), matches only exact origins
    /// (a changed origin is left unmatched), and every folder comes back in its state with the options unchanged. The hidden
    /// helper refuses a foreign SID or file, and run non-elevated changes nothing.
    /// </summary>
    private static void S14Recover()
    {
        const string sc = "14-recover";
        if (File.Exists(ElevationLog))
        {
            File.Delete(ElevationLog);
        }

        Environment.SetEnvironmentVariable("FOLDERLATCH_TEST_ELEVATION_LOG", ElevationLog);
        try
        {
            RunS14(sc);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FOLDERLATCH_TEST_ELEVATION_LOG", null);
            if (File.Exists(ElevationLog))
            {
                File.Delete(ElevationLog);
            }
        }
    }

    private static void RunS14(string sc)
    {
        // a. Big and Docs locked, Photos unlocked; remember the id folders and the options.
        var main = FreshSetup();
        foreach (var f in App.Folders)
        {
            Disk.State(f);
        }

        LockAllUi(main);
        Unlock(main, "Private-Photos");
        WaitFor(() => Disk.State(App.Photos) == "Unlocked", 10_000);
        var before = Disk.States();
        var options = Options(ReadSettingsJson());
        App.Kill();

        // b. Damage the ids: Big's DPAPI blob altered, Photos' id deleted, Docs' id not DPAPI data at all.
        var json = ReadSettingsJson();
        var big = SettingsEntry(json, App.Big);
        var blob = Convert.FromBase64String((string)big["Id"]!);
        blob[blob.Length / 2] ^= 0xFF;
        big["Id"] = Convert.ToBase64String(blob);
        SettingsEntry(json, App.Photos).Remove("Id");
        SettingsEntry(json, App.Docs)["Id"] = "AQIDBA==";
        File.WriteAllText(App.Settings, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        var damaged = File.ReadAllBytes(App.Settings);

        // c. Start: before the code only Locked/Unlocked (2.0.2: Photos' junction is there, so Unlocked), no Recover button,
        // no names; nothing on disk changed. After the code: the rows say so and Recover folders… is offered.
        main = Restart();
        Thread.Sleep(800);
        var hdr = App.Header(main);
        var leaks = Leaks(Win.AllTexts(main).Concat([App.UiLogText()]));
        Check(sc, "ids unreadable → before the code only Unlocked, no Recover button, no names", "'Unlocked. …', no Recover folders… button, no leak",
            hdr.StartsWith("Unlocked.", StringComparison.Ordinal) && !hdr.Contains("attention") && Win.Child(main, RecoverButton) is null && leaks.Count == 0,
            hdr, string.Join("; ", leaks));
        Check(sc, "start changes nothing on disk", before, Disk.States() == before, Disk.States());
        App.EnterCodeFromMain(main);
        var rows = App.Rows(main);
        Check(sc, "rows say the storage can't be opened, Recover offered after the code", "3 rows 'can't open its storage', Recover folders… button",
            rows.Count == 3 && rows.All(r => r.Contains("can't open its storage")) && Win.Child(main, RecoverButton) is not null, string.Join(" / ", rows));

        // d. A wrong code changes nothing and asks for nothing.
        var prompt = RecoverWithCode(main, "wrong-999");
        Thread.Sleep(600);
        var promptTexts = Win.AllTexts(prompt);
        Win.Click(Win.Child(prompt, "Cancel"));
        Win.WaitGone(prompt, 3000);
        Check(sc, "wrong code refused, nothing changed, no elevation", "'Wrong code.', settings unchanged, no elevation request",
            promptTexts.Any(t => t.Contains("Wrong code")) && File.ReadAllBytes(App.Settings).SequenceEqual(damaged) && !ElevationRequested,
            string.Join(" | ", promptTexts.Where(t => t.Length > 0).Take(6)));

        // e. Docs' origin names another path: never used. The two others come back, without elevation.
        var docsId = Disk.IdFolders[App.Docs];
        Env.Guard(docsId);
        var origin = File.ReadAllBytes(docsId + ".origin");
        File.WriteAllText(docsId + ".origin", App.Docs + "-other\r\n", new UTF8Encoding(false));
        prompt = RecoverWithCode(main, App.Code);
        Win.WaitGone(prompt, 5000);
        var box = App.WaitBox(30_000);
        if (box is { } b1)
        {
            Win.ClickDialogButton(b1.Box, 2);
            Win.WaitGone(b1.Box, 3000);
        }

        Thread.Sleep(500);
        var after = ReadSettingsJson();
        Check(sc, "recover with the code: exact matches only, no elevation", "'2 folder(s) recovered' + '1 folder(s) could not be recovered', no elevation request",
            box?.Text.Contains("2 folder(s) recovered.") == true && box?.Text.Contains("1 folder(s) could not be recovered") == true && !ElevationRequested,
            box?.Text ?? "(no message)", ElevationRequested ? File.ReadAllText(ElevationLog) : "no elevation requested");
        Check(sc, "recovered folders keep their state, the changed origin is left alone",
            "Big Locked, Photos Unlocked, Docs Locked on disk; Big/Photos ids re-protected, Docs id untouched, options unchanged",
            Disk.State(App.Big) == "Locked" && Disk.State(App.Photos) == "Unlocked" && Disk.State(App.Docs) == "Locked"
            && IdOf(App.Big) != (string)big["Id"]! && IdOf(App.Photos) != "(none)" && IdOf(App.Docs) == "AQIDBA=="
            && Options(after) == options && Disk.StatusText().Split("; ").All(s => s.EndsWith("=Adopted", StringComparison.Ordinal)),
            $"{Disk.States()}; {Disk.StatusText()}", $"options same {Options(after) == options}");
        rows = App.Rows(main);
        Check(sc, "rows after the first recovery", "Big Locked, Photos unlocked, Docs still 'can't open its storage', Recover still offered",
            App.Row(main, "Private-Big") == "Private-Big, Locked" && App.Row(main, "Private-Photos")?.Contains("Locked") == false
            && App.Row(main, "Private-Docs")?.Contains("can't open its storage") == true && Win.Child(main, RecoverButton) is not null,
            string.Join(" / ", rows));

        // f. Origin back as it was: Docs comes back too, and Recover folders is no longer offered.
        File.WriteAllBytes(docsId + ".origin", origin);
        prompt = RecoverWithCode(main, App.Code);
        Win.WaitGone(prompt, 5000);
        box = App.WaitBox(30_000);
        if (box is { } b2)
        {
            Win.ClickDialogButton(b2.Box, 2);
            Win.WaitGone(b2.Box, 3000);
        }

        Thread.Sleep(500);
        Check(sc, "second recovery: the last folder", "'1 folder(s) recovered.' only, Docs Locked, no Recover button, no elevation",
            box?.Text.Trim() == "1 folder(s) recovered." && Disk.State(App.Docs) == "Locked" && IdOf(App.Docs) != "AQIDBA=="
            && Win.Child(main, RecoverButton) is null && !ElevationRequested,
            box?.Text ?? "(no message)", $"{Disk.States()}; {string.Join(" / ", App.Rows(main))}");

        // g. The recovered folders work: unlock Big with all its files, then Lock all.
        Unlock(main, "Private-Big");
        var bigOk = WaitFor(() => Disk.State(App.Big) == "Unlocked", 15_000) && CountOk(App.Big);
        Check(sc, "recovered locked folder unlocks with every file", "Big Unlocked, counts match", bigOk, CountText(App.Big));
        Check(sc, "Lock all after recovery", "all Locked", LockAllUi(main, 30_000), Disk.States());

        // h. The hidden helper: refuses a foreign SID or another file (exit 2); run non-elevated it changes nothing.
        var me = WindowsIdentity.GetCurrent().User!.Value;
        var acls = string.Join("\n", new[] { Disk.StoreOf(App.Big), Disk.StoreOf(App.Docs), Disk.IdFolders[App.Big], Disk.IdFolders[App.Docs] }
            .Select(p => Env.Icacls(p, "")));
        var settingsBytes = File.ReadAllBytes(App.Settings);
        var everyone = RunHelper($"--sid S-1-1-0 --settings \"{App.Settings}\"");
        var admins = RunHelper($"--sid S-1-5-32-544 --settings \"{App.Settings}\"");
        var otherFile = RunHelper($"--sid {me} --settings \"{Path.Combine(App.ERoot, "testenv.json")}\"");
        var extra = RunHelper($"--sid {me} --settings \"{App.Settings}\" --path C:\\Windows");
        var plain = RunHelper($"--sid {me} --settings \"{App.Settings}\"");
        var aclsAfter = string.Join("\n", new[] { Disk.StoreOf(App.Big), Disk.StoreOf(App.Docs), Disk.IdFolders[App.Big], Disk.IdFolders[App.Docs] }
            .Select(p => Env.Icacls(p, "")));
        Check(sc, "helper refuses bad input; non-elevated run changes nothing",
            "exit 2 for Everyone / Administrators / another file / extra argument; own SID non-elevated: exit 0 or 1; ACLs, settings, states unchanged",
            everyone == 2 && admins == 2 && otherFile == 2 && extra == 2 && plain is 0 or 1
            && aclsAfter == acls && File.ReadAllBytes(App.Settings).SequenceEqual(settingsBytes) && Disk.AllState("Locked"),
            $"exit codes {everyone},{admins},{otherFile},{extra},{plain}; ACLs same {aclsAfter == acls}; {Disk.States()}");
        Check(sc, "no elevation was ever requested", "no runas request recorded", !ElevationRequested,
            ElevationRequested ? File.ReadAllText(ElevationLog) : "none");
        App.Kill();
    }
}
