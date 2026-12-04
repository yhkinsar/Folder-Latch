using FolderLatch.Core;

namespace FolderLatch.App;

internal static class Program
{
    /// <summary>
    /// Arguments: (none) tray + window · --tray tray only · --lock lock all configured folders and exit.
    /// Exit codes for --lock: 0 all locked (missing folders skipped), 1 error, 2 not configured.
    /// Hidden: <c>--recover-ownership --sid &lt;SID&gt; --settings &lt;file&gt;</c>, the elevated helper of "Recover folders"
    /// (<see cref="RecoverOwnership"/>; started only by <see cref="ElevatedRecovery"/>).
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == OwnershipRepair.Switch)
        {
            return RecoverOwnership(args);
        }

        var lockOnly = HasArg(args, "--lock");
        var trayOnly = HasArg(args, "--tray");

        ApplicationConfiguration.Initialize();

        // Dark scrollbars and system parts of standard controls when Windows apps use dark mode.
#pragma warning disable WFO5001 // SetColorMode is marked experimental in .NET 9/10 WinForms
        Application.SetColorMode(Theme.Current.IsDark ? SystemColorMode.Dark : SystemColorMode.Classic);
#pragma warning restore WFO5001

        var store = AppPaths.CreateSettingsStore();

        if (lockOnly)
        {
            return LockAndExit(store);
        }

        using var instance = new SingleInstance();
        if (!instance.IsFirst)
        {
            if (!trayOnly)
            {
                instance.SignalFirstInstance();
            }

            return 0;
        }

        var settings = LoadSettings(store, out var damaged, out var unreadable);
        if (unreadable)
        {
            return 1; // the file may be intact: never Setup over it
        }

        if (settings is null || !settings.IsConfigured)
        {
            settings = RunSetup(store, settings, damaged);
            if (settings is null)
            {
                return 0;
            }
        }

        using var context = new TrayContext(store, settings, showWindow: !trayOnly);
        instance.ShowRequested += (_, _) => context.ShowMainWindowFromAnyThread();
        instance.RefreshRequested += (_, _) => context.RefreshFromAnyThread();
        Application.Run(context);
        return 0;
    }

    /// <summary>
    /// The elevated helper of "Recover folders" (the only code that runs elevated): no window, no settings written, no
    /// single-instance check. It re-derives everything from the settings file and only sets owners
    /// (<see cref="OwnershipRepair"/>). Exit codes: 0 done, 1 some objects could not be changed, 2 input refused (nothing
    /// changed), 3 failed.
    /// </summary>
    private static int RecoverOwnership(string[] args)
    {
        try
        {
            var (sid, settingsPath) = OwnershipRepair.ParseArguments(args);
            var user = OwnershipRepair.ValidateUser(sid);
            var allowed = OwnershipRepair.AllowedSettingsDirectories(AppPaths.ExeDirectory, user).ToList();
            if (AppPaths.TestSettingsDirectory is { } test)
            {
                allowed.Add(test); // Debug builds only: the test copy's settings folder
            }

            var report = OwnershipRepair.Run(settingsPath, user, allowed);
            return report.Errors > 0 ? OwnershipRepair.ExitPartly : OwnershipRepair.ExitDone;
        }
        catch (RecoveryRefusedException)
        {
            return OwnershipRepair.ExitRefused;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return OwnershipRepair.ExitFailed;
        }
    }

    private static bool HasArg(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(a, "/" + name.TrimStart('-'), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// <c>--lock</c> (runs before the single-instance check, so also while the tray app runs): locks every folder without
    /// writing settings; the store gates keep it off folders the running app is working on. Folders being converted stay
    /// hidden and are skipped. Then it tells a running copy to re-read its folders (<see cref="SingleInstance.SignalRefresh"/>).
    /// </summary>
    private static int LockAndExit(SettingsStoreV3 store)
    {
        try
        {
            var settings = store.Load();
            if (settings is null || !settings.IsConfigured)
            {
                return 2;
            }

            var results = LatchWorker.LockEntries(settings.Folders, AppScanner.Create(), CancellationToken.None);

            // The running copy (if any) re-reads its folders now: its tray and window show the new state at once.
            SingleInstance.SignalRefresh();
            // Anyone can run --lock: only folders that still show Unlocked count (EntryLatch.ToPublic).
            var failed = EntryLatch.CountVisibleFailures(results);
            if (failed == 0)
            {
                return 0;
            }

            // No folder names: anyone can run --lock.
            MessageBox.Show($"Could not lock {failed} folder(s). Close programs using them or check the drive.",
                "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show($"Could not read the settings.\n\n{ex.Message}", "FolderLatch",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>
    /// Loads settings. A damaged file (it can't be parsed, or its data is invalid) is treated like a missing one (setup
    /// still refuses latched folders); Setup keeps it as <c>folderlatch2.settings.damaged.json</c> before its first save
    /// (<paramref name="damaged"/>). A file that can't be READ (in use, access denied: maybe for a moment) is not damaged:
    /// the app says so and ends (<paramref name="unreadable"/>), so the file is never set aside or saved over.
    /// </summary>
    private static LatchSettings? LoadSettings(SettingsStoreV3 store, out bool damaged, out bool unreadable)
    {
        damaged = false;
        unreadable = false;
        try
        {
            var settings = store.Load();
            if (settings is { HasCode: true, HasReadableCode: false })
            {
                // Otherwise the first Unlock… would fail with an unhandled FormatException.
                throw new InvalidDataException("The stored unlock code is damaged.");
            }

            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            unreadable = true;
            MessageBox.Show(
                $"The settings file can't be read right now:\n{store.SettingsPath}\n\n{ex.Message}\n\n" +
                "Nothing was changed. Close programs that may use it, then start FolderLatch again.",
                "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException)
        {
            damaged = true;
            MessageBox.Show(
                $"The settings file can't be read:\n{store.SettingsPath}\n\n{ex.Message}\n\n" +
                "Setup will start. When Setup saves, the damaged file is kept next to it as " +
                $"{Path.GetFileName(store.DamagedPath)}. A folder that is still latched can't be chosen again until it is " +
                "unlocked manually (see docs/RECOVERY.md).",
                "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
    }

    /// <summary>
    /// First run: the folders and code from Setup. Each folder is adopted right away (moved into FolderLatch's storage,
    /// a link left in its place); its entry is saved before the move. A folder that can't be adopted (something inside is
    /// open) is left out and named; if none could be adopted, Setup opens again. Settings that could not be read
    /// (<paramref name="damaged"/>) are renamed to <see cref="SettingsStoreV3.DamagedPath"/> before the first save.
    /// </summary>
    private static LatchSettings? RunSetup(SettingsStoreV3 store, LatchSettings? existing, bool damaged)
    {
        while (true)
        {
            // Start with Windows is ticked by default in first-run Setup: the tray icon is a reminder that
            // folders are latched, and auto-lock and the shortcut only work while the app runs.
            using var form = new SettingsForm(existing, AppPaths.CreatePathGuard(store), startWithWindows: true);
            if (form.ShowDialog() != DialogResult.OK || form.Result is null)
            {
                return null;
            }

            var settings = form.Result;
            var paths = settings.FolderPaths.ToList();
            settings.Folders = [];
            var errors = new List<string>();
            var previousCursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                if (damaged)
                {
                    store.SetAsideDamaged(); // independent review L17: never save over the damaged file
                    damaged = false;
                }

                store.Save(settings); // options and code first; each folder is added by Convert below
                foreach (var path in paths)
                {
                    var entry = new FolderEntry(path);
                    settings.Folders.Add(entry);
                    try
                    {
                        using var gate = StoreGate.TryEnter([path], EntryLatch.UnlockWait) ?? throw new IOException(EntryLatch.BusyMessage);
                        if (FolderMigration.Convert(settings, entry, store) == FolderStatus.NotAdopted)
                        {
                            throw new IOException("Folder not found.");
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                                   or ArgumentException or System.ComponentModel.Win32Exception)
                    {
                        if (entry.EffectiveStatus == FolderStatus.NotAdopted)
                        {
                            settings.Folders.Remove(entry); // nothing was moved
                        }

                        // Else it is already in the store (the link failed after the move): kept, finished at the next start.
                        errors.Add($"{entry.Name} ({path}): {ex.Message}");
                    }
                }

                if (settings.Folders.Count > 0)
                {
                    store.Save(settings);
                    StartupRegistration.Set(form.StartWithWindows, AppPaths.ExePath);
                }
                else
                {
                    store.Delete();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Cursor.Current = previousCursor;
                MessageBox.Show($"Could not save settings.\n\n{ex.Message}", "FolderLatch",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return null;
            }

            Cursor.Current = previousCursor;
            if (errors.Count > 0)
            {
                MessageBox.Show(
                    "These folders could not be added:\n\n" + string.Join("\n", errors) +
                    (settings.Folders.Count > 0 ? "\n\nYou can add them later in Settings." : string.Empty),
                    "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            if (settings.Folders.Count > 0)
            {
                return settings;
            }

            existing = settings; // nothing was added: Setup again, keeping the options and the code just set
        }
    }
}
