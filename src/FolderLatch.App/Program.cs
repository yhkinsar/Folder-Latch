using FolderLatch.Core;

namespace FolderLatch.App;

internal static class Program
{
    /// <summary>
    /// Arguments: (none) tray + window · --tray tray only · --lock lock all configured folders and exit.
    /// Exit codes for --lock: 0 all locked (missing folders skipped), 1 error, 2 not configured.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        var lockOnly = HasArg(args, "--lock");
        var trayOnly = HasArg(args, "--tray");

        ApplicationConfiguration.Initialize();

        // Dark scrollbars and system parts of standard controls when Windows apps use dark mode.
#pragma warning disable WFO5001 // SetColorMode is marked experimental in .NET 9/10 WinForms
        Application.SetColorMode(Theme.Current.IsDark ? SystemColorMode.Dark : SystemColorMode.Classic);
#pragma warning restore WFO5001

        var store = SettingsStore.CreateDefault(AppPaths.ExeDirectory);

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

        var settings = LoadSettings(store);
        if (settings is null || !settings.IsConfigured)
        {
            settings = RunSetup(store, settings);
            if (settings is null)
            {
                return 0;
            }
        }

        using var context = new TrayContext(store, settings, showWindow: !trayOnly);
        instance.ShowRequested += (_, _) => context.ShowMainWindowFromAnyThread();
        Application.Run(context);
        return 0;
    }

    private static bool HasArg(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(a, "/" + name.TrimStart('-'), StringComparison.OrdinalIgnoreCase));

    private static int LockAndExit(SettingsStore store)
    {
        try
        {
            var settings = store.Load();
            if (settings is null || !settings.IsConfigured)
            {
                return 2;
            }

            var results = FolderList.LockAll(settings.FolderPaths);
            foreach (var r in results.Where(r => r.Succeeded))
            {
                ShellNotify.FolderChanged(r.Path);
            }

            var failed = results.Count(r => r.Error is not null);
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

    /// <summary>Loads settings. A damaged file is treated like a missing one (setup still refuses latched folders).</summary>
    private static LatchSettings? LoadSettings(SettingsStore store)
    {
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
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                                       or FormatException)
        {
            MessageBox.Show(
                $"The settings file can't be read:\n{store.SettingsPath}\n\n{ex.Message}\n\n" +
                "Setup will start. A folder that is still latched can't be chosen again until it is " +
                "unlocked manually (see docs/RECOVERY.md).",
                "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
    }

    private static LatchSettings? RunSetup(SettingsStore store, LatchSettings? existing)
    {
        // Start with Windows is ticked by default in first-run Setup: the tray icon is a reminder that
        // folders are latched, and auto-lock and the shortcut only work while the app runs.
        using var form = new SettingsForm(existing, AppPaths.CreatePathGuard(store), startWithWindows: true);
        if (form.ShowDialog() != DialogResult.OK || form.Result is null)
        {
            return null;
        }

        try
        {
            store.Save(form.Result);
            StartupRegistration.Set(form.StartWithWindows, AppPaths.ExePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Could not save settings.\n\n{ex.Message}", "FolderLatch",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }

        return form.Result;
    }
}
