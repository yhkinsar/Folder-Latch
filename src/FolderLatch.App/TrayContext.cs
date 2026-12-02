using System.Diagnostics;
using FolderLatch.Core;
using Microsoft.Win32;

namespace FolderLatch.App;

/// <summary>
/// The running app: tray icon, status window, auto-lock timer, hotkey and Windows session events, for all latched
/// folders. Lock state always comes from <see cref="Latch.GetState"/>.
/// Privacy rule: the tray, tooltips and balloons never show folder names or paths; the status window shows the
/// folder list only after the unlock code was entered (<see cref="_revealed"/>).
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(5);

    private readonly SettingsStore _store;
    private readonly AttemptLimiter _limiter = new();
    private readonly NotifyIcon _tray;
    private readonly MainForm _main;
    private readonly HotkeyWindow _hotkey;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly ToolStripMenuItem _lockAllItem;
    // When each folder was seen unlocked, in Environment.TickCount64 ms: unlike the wall clock it can't be set back
    // to postpone auto-lock, and it keeps counting during sleep (a folder due to lock locks right after resume).
    private readonly Dictionary<string, long> _unlockedSince = new(StringComparer.OrdinalIgnoreCase);

    private LatchSettings _settings;
    private Dictionary<string, LatchState> _states = new(StringComparer.OrdinalIgnoreCase);
    private LatchState _overall = LatchState.Missing;
    private bool _revealed;
    private bool _dialogOpen;
    private readonly System.Windows.Forms.Timer _trimTimer;
    private bool _exiting;
    private Hotkey? _hotkeyTaken;
    private Hotkey? _hotkeyWarnedFor;

    public TrayContext(SettingsStore store, LatchSettings settings, bool showWindow)
    {
        _store = store;
        _settings = settings;

        _main = new MainForm();
        _main.UnlockRequested += (_, _) => UnlockInteractive();
        _main.LockAllRequested += (_, _) => LockAll(showErrors: true);
        _main.SettingsRequested += (_, _) => OpenSettings();
        _main.HideListRequested += (_, _) => HideList();
        _main.UnlockFolderRequested += (_, path) => UnlockFolder(path);
        _main.LockFolderRequested += (_, path) => LockFolder(path);
        _main.OpenFolderRequested += (_, path) => OpenFolder(path);
        _main.VisibleChanged += (_, _) =>
        {
            if (!_main.Visible)
            {
                HideList();
                ScheduleTrim();
            }
        };

        // A minimized window can be restored from the taskbar by anyone: hide the list like closing does.
        _main.Resize += (_, _) =>
        {
            if (_main.WindowState == FormWindowState.Minimized)
            {
                HideList();
            }
        };

        // One-shot: give memory back to Windows a few seconds after the app becomes tray-only.
        _trimTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer.Stop();
            if (!_main.Visible && !_dialogOpen && !_exiting)
            {
                MemoryTrim.Now();
            }
        };
        _ = _main.Handle; // create the handle now so other threads can marshal to the UI thread

        // No folder names or paths in the tray menu, by design.
        _lockAllItem = new ToolStripMenuItem("&Lock all", null, (_, _) => LockAll(showErrors: true));
        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("&Open FolderLatch", null, (_, _) => ShowMainWindow());
        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripMenuItem("&Unlock…", null, (_, _) => UnlockInteractive()));
        menu.Items.Add(_lockAllItem);
        menu.Items.Add(new ToolStripMenuItem("&Settings…", null, (_, _) => OpenSettings()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("E&xit", null, (_, _) => ExitApp()));
        ThemedMenuRenderer.Apply(menu);
        openItem.Font = Theme.BodyStrong; // default action (double-click) in bold

        _tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };

        _hotkey = new HotkeyWindow();
        _hotkey.Pressed += (_, _) => LockAll(showErrors: false, notify: true);

        _timer = new System.Windows.Forms.Timer { Interval = (int)TickInterval.TotalMilliseconds };
        _timer.Tick += (_, _) => Refresh();

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.SessionEnded += OnSessionEnded;
        Application.ApplicationExit += OnApplicationExit;

        if (_settings.LockOnStart)
        {
            LockAll(showErrors: false);
        }

        Refresh();

        // After Refresh: the tray icon must have an image, or Windows drops the warning balloon.
        ApplyHotkey();
        _timer.Start();

        if (showWindow)
        {
            ShowMainWindow();
        }
        else
        {
            ScheduleTrim();
        }
    }

    private void ScheduleTrim()
    {
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    /// <summary>Called by <see cref="SingleInstance"/> from a thread-pool thread.</summary>
    public void ShowMainWindowFromAnyThread()
    {
        if (_main.IsHandleCreated && !_main.IsDisposed)
        {
            _main.BeginInvoke(ShowMainWindow);
        }
    }

    private void ShowMainWindow()
    {
        Refresh();
        UpdateUi(window: true);
        _main.ShowAndActivate();
    }

    // ---- State ---------------------------------------------------------------------------------------

    private static LatchState SafeGetState(string path)
    {
        try
        {
            return Latch.GetState(path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return LatchState.Missing;
        }
    }

    /// <summary>Reads every folder's state, runs the per-folder auto-lock and updates tray + window.</summary>
    private void Refresh()
    {
        var states = new Dictionary<string, LatchState>(StringComparer.OrdinalIgnoreCase);
        var autoLocked = false;

        foreach (var path in _settings.FolderPaths)
        {
            var state = SafeGetState(path);
            if (state == LatchState.Unlocked)
            {
                _unlockedSince.TryAdd(path, Environment.TickCount64);
                if (AutoLockRemaining(path) is { } r && r <= TimeSpan.Zero && TryLock(path, out _))
                {
                    state = SafeGetState(path);
                    autoLocked = true;
                }
            }

            if (state != LatchState.Unlocked)
            {
                _unlockedSince.Remove(path);
            }

            states[path] = state;
        }

        foreach (var stale in _unlockedSince.Keys.Where(k => !states.ContainsKey(k)).ToList())
        {
            _unlockedSince.Remove(stale);
        }

        _states = states;
        var previous = _overall;
        _overall = Combine(states.Values);

        // The last unlocked folder was just locked (its Lock button, auto-lock, or outside the app):
        // close the list and go back to the start screen. Not when the list opens with everything locked.
        if (_revealed && previous == LatchState.Unlocked && _overall != LatchState.Unlocked)
        {
            _revealed = false;
        }

        if (autoLocked && !_exiting)
        {
            _tray.ShowBalloonTip(2000, _settings.DisplayName, "A folder was locked automatically.", ToolTipIcon.Info);
        }

        UpdateUi();
    }

    /// <summary>Unlocked if any folder is unlocked; Locked if every folder that exists is locked; else Missing.</summary>
    private static LatchState Combine(IEnumerable<LatchState> states)
    {
        var list = states.ToList();
        if (list.Contains(LatchState.Unlocked))
        {
            return LatchState.Unlocked;
        }

        return list.Contains(LatchState.Locked) ? LatchState.Locked : LatchState.Missing;
    }

    private TimeSpan? AutoLockRemaining(string path)
    {
        if (_settings.AutoLockMinutes <= 0 || !_unlockedSince.TryGetValue(path, out var since))
        {
            return null;
        }

        return TimeSpan.FromMinutes(_settings.AutoLockMinutes) - TimeSpan.FromMilliseconds(Environment.TickCount64 - since);
    }

    /// <summary>
    /// Updates the tray, and the status window while it is visible. A hidden window is brought up to date by
    /// <see cref="ShowMainWindow"/> just before it shows, so the 5-second refresh doesn't lay it out for nothing.
    /// </summary>
    private void UpdateUi(bool window = false)
    {
        if (_exiting || _main.IsDisposed)
        {
            return;
        }

        var name = _settings.DisplayName;
        var stateText = _overall switch
        {
            LatchState.Locked => "locked",
            LatchState.Unlocked => "unlocked",
            _ => "not found",
        };

        var tooltip = $"{name} ({stateText})";
        _tray.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        _tray.Icon = LatchIcons.ForTray(_overall);
        _lockAllItem.Enabled = _overall == LatchState.Unlocked;

        if (window || _main.Visible)
        {
            UpdateWindow();
        }
    }

    private void UpdateWindow()
    {
        var name = _settings.DisplayName;

        // Without the code: no names, no paths, no counts.
        var detail = _overall switch
        {
            LatchState.Unlocked when _settings.AutoLockMinutes > 0 =>
                $"Unlocked folders lock automatically after {_settings.AutoLockMinutes} min.",
            LatchState.Unlocked => "Auto-lock is off.",
            LatchState.Missing => "Check that the drive is connected.",
            _ => _revealed ? string.Empty : "Enter your code to see your folders.",
        };

        IReadOnlyList<FolderRow>? rows = null;
        if (_revealed)
        {
            rows = _settings.Folders
                .Where(f => !string.IsNullOrWhiteSpace(f.Path))
                .Select(f =>
                {
                    var state = _states.TryGetValue(f.Path, out var s) ? s : LatchState.Missing;
                    var auto = state == LatchState.Unlocked && AutoLockRemaining(f.Path) is { } r
                        ? $"locks in {Math.Max(1, (int)Math.Ceiling(r.TotalMinutes))} min"
                        : string.Empty;
                    return new FolderRow(f.Path, f.Name, state, auto);
                })
                .ToList();
        }

        var hotkey = _settings.GetLockHotkey();
        var shortcutText = !_settings.HotkeyEnabled
            ? "The lock shortcut is off (see Settings)."
            : _hotkeyTaken is not null
                ? $"The lock shortcut {_hotkeyTaken} is used by another app, so it doesn't work. Choose a different one in Settings."
                : $"Press {hotkey} in any app to lock all folders.";

        _main.UpdateView(name, _overall, detail, rows, shortcutText, _hotkeyTaken is not null);
    }

    // ---- Actions -------------------------------------------------------------------------------------

    private static bool TryLock(string path, out string? error)
    {
        try
        {
            Latch.Lock(path);
            ShellNotify.FolderChanged(path);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Locks every folder and hides the list. Messages never name a folder.</summary>
    private void LockAll(bool showErrors, bool notify = false)
    {
        var wasUnlocked = _overall == LatchState.Unlocked;
        var results = FolderList.LockAll(_settings.FolderPaths);
        foreach (var r in results.Where(r => r.Succeeded))
        {
            ShellNotify.FolderChanged(r.Path);
        }

        HideList();
        Refresh();

        var failed = results.Count(r => r.Error is not null);
        if (failed > 0)
        {
            var message = $"Could not lock {failed} folder(s). Close programs using them or check the drive, then try again.";
            if (showErrors)
            {
                Ui.ShowError(_main.Visible ? _main : null, message);
            }
            else if (!_exiting)
            {
                _tray.ShowBalloonTip(4000, _settings.DisplayName, message, ToolTipIcon.Warning);
            }
        }
        else if (notify && wasUnlocked && !_exiting)
        {
            _tray.ShowBalloonTip(2000, _settings.DisplayName, "All folders locked.", ToolTipIcon.Info);
        }
    }

    /// <summary>Hides the folder list. The rows are removed even when the window is already hidden.</summary>
    private void HideList()
    {
        if (_revealed)
        {
            _revealed = false;
            UpdateUi(window: true);
        }
    }

    /// <summary>Asks for the code. One folder: unlock and open it. Several: show the list.</summary>
    private void UnlockInteractive()
    {
        if (_dialogOpen)
        {
            return;
        }

        if (_revealed)
        {
            ShowMainWindow();
            return;
        }

        _dialogOpen = true;
        try
        {
            using var prompt = new CodePromptForm(
                $"Unlock {_settings.DisplayName}", "Enter your unlock code", _settings.VerifyCode, _limiter);
            if (prompt.ShowDialog() != DialogResult.OK)
            {
                return;
            }
        }
        finally
        {
            _dialogOpen = false;
        }

        _revealed = true;
        Refresh();

        var paths = _settings.FolderPaths.ToList();
        if (paths.Count == 1 && _states.GetValueOrDefault(paths[0]) == LatchState.Locked)
        {
            UnlockFolder(paths[0]);
        }

        UpdateUi(window: true);
        _main.ShowAndActivate();
    }

    /// <summary>
    /// Only reachable from the revealed list (the code was already entered). Unlocks only: it never opens
    /// File Explorer by itself (use the row's Open button).
    /// </summary>
    private void UnlockFolder(string path)
    {
        if (!_revealed)
        {
            return;
        }

        try
        {
            Latch.Unlock(path);
            ShellNotify.FolderChanged(path);
            _unlockedSince[path] = Environment.TickCount64;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Ui.ShowError(_main, $"Could not unlock the folder.\n\n{ex.Message}");
        }
        finally
        {
            Refresh();
        }
    }

    private void LockFolder(string path)
    {
        if (!TryLock(path, out var error))
        {
            Ui.ShowError(_main, $"Could not lock the folder.\n\n{error}");
        }

        Refresh();
    }

    private void OpenFolder(string path)
    {
        if (!_revealed || SafeGetState(path) != LatchState.Unlocked)
        {
            return;
        }

        try
        {
            // Dispose at once: the returned Process holds a handle to explorer.exe until it is collected.
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Ui.ShowError(_main, $"Could not open the folder.\n\n{ex.Message}");
        }
    }

    private void OpenSettings()
    {
        if (_dialogOpen)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            if (_settings.HasCode)
            {
                using var prompt = new CodePromptForm(
                    $"{_settings.DisplayName} settings", "Enter your code to open Settings",
                    _settings.VerifyCode, _limiter, acceptText: "Continue");
                if (prompt.ShowDialog() != DialogResult.OK)
                {
                    return;
                }
            }

            using var form = new SettingsForm(
                _settings, AppPaths.CreatePathGuard(_store), StartupRegistration.IsEnabled(), _hotkey.Current);
            if (form.ShowDialog() != DialogResult.OK || form.Result is null)
            {
                return;
            }

            ApplySettings(form.Result, form.RemovedFolders, form.StartWithWindows);
        }
        finally
        {
            _dialogOpen = false;
            if (!_exiting)
            {
                Refresh();
            }
        }
    }

    /// <summary>
    /// Unlocks removed folders (so nothing stays latched without the app), then saves. If no folder is left,
    /// forgets everything and exits.
    /// </summary>
    private void ApplySettings(LatchSettings result, IReadOnlyList<string> removed, bool startWithWindows)
    {
        var failed = new List<string>();
        foreach (var path in removed)
        {
            if (SafeGetState(path) != LatchState.Locked)
            {
                continue; // unlocked already, or missing (the user was warned)
            }

            try
            {
                Latch.Unlock(path);
                ShellNotify.FolderChanged(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed.Add($"{path}: {ex.Message}");
                result.Folders.Add(new FolderEntry(path)); // keep tracking it
            }
        }

        if (failed.Count > 0)
        {
            Ui.ShowError(null,
                "These folders could not be unlocked, so they stay in FolderLatch:\n\n" + string.Join("\n", failed));
        }

        if (result.Folders.Count == 0)
        {
            Unconfigure();
            return;
        }

        try
        {
            _store.Save(result);
            StartupRegistration.Set(startWithWindows, AppPaths.ExePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ui.ShowError(null, $"Could not save settings.\n\n{ex.Message}");
            return;
        }

        _settings = result;
        _limiter.Reset();
        ApplyHotkey();
    }

    /// <summary>The last folder was removed: delete settings, stop starting with Windows, exit without locking.</summary>
    private void Unconfigure()
    {
        try
        {
            _store.Delete();
            StartupRegistration.Set(false, AppPaths.ExePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Ui.ShowError(null, $"Could not delete the settings file:\n{_store.SettingsPath}\n\n{ex.Message}");
        }

        _settings = new LatchSettings();
        MessageBox.Show(
            "FolderLatch no longer latches any folder and has forgotten its settings. " +
            "Start it again to set it up.",
            "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Information);

        _exiting = true;
        ExitThread();
    }

    private void ApplyHotkey()
    {
        _hotkeyTaken = null;
        var hotkey = _settings.GetLockHotkey();

        if (!_settings.HotkeyEnabled)
        {
            _hotkey.Unregister();
        }
        else if (_hotkey.Current != hotkey && !_hotkey.Register(hotkey))
        {
            _hotkeyTaken = hotkey;
            if (_hotkeyWarnedFor != hotkey)
            {
                _hotkeyWarnedFor = hotkey;
                _tray.ShowBalloonTip(6000, _settings.DisplayName,
                    $"{hotkey} is already used by another app, so the lock shortcut doesn't work. " +
                    "Choose a different one in Settings.", ToolTipIcon.Warning);
            }
        }

        UpdateUi();
    }

    private void ExitApp()
    {
        LockAll(showErrors: true);
        _exiting = true;
        ExitThread();
    }

    // ---- Windows events ------------------------------------------------------------------------------

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            RunOnUi(() =>
            {
                if (_settings.LockOnWindowsLock)
                {
                    LockAll(showErrors: false);
                }
                else
                {
                    HideList();
                }
            });
        }
    }

    /// <summary>
    /// Sign-out or shutdown is about to start: lock every folder now. Windows can still cancel it (an app with
    /// unsaved work blocks it), so the app keeps running normally; it only hides the list and refreshes.
    /// </summary>
    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        FolderList.LockAll(_settings.FolderPaths);
        if (!_main.IsDisposed && _main.IsHandleCreated)
        {
            _main.BeginInvoke(() =>
            {
                HideList();
                Refresh();
            });
        }
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => LockForShutdown();

    private void OnApplicationExit(object? sender, EventArgs e) => LockForShutdown();

    /// <summary>Sign-out, shutdown or exit: lock every folder without any UI. Safe from any thread, more than once.</summary>
    private void LockForShutdown()
    {
        _exiting = true;
        FolderList.LockAll(_settings.FolderPaths);
    }

    private void RunOnUi(Action action)
    {
        if (_main.IsDisposed || !_main.IsHandleCreated)
        {
            return;
        }

        if (_main.InvokeRequired)
        {
            _main.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.SessionEnded -= OnSessionEnded;
            Application.ApplicationExit -= OnApplicationExit;

            _timer.Dispose();
            _trimTimer.Dispose();
            _hotkey.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _main.AllowClose = true;
            _main.Dispose();
        }

        base.Dispose(disposing);
    }
}
