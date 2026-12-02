using System.Diagnostics;
using FolderLatch.Core;
using Microsoft.Win32;

namespace FolderLatch.App;

/// <summary>
/// The running app: tray icon, status window, auto-lock timer, hotkey and Windows session events.
/// Lock state always comes from <see cref="Latch.GetState"/>.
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
    private readonly ToolStripMenuItem _unlockItem;
    private readonly ToolStripMenuItem _lockItem;

    private LatchSettings _settings;
    private LatchState _state = LatchState.Missing;
    private DateTime? _unlockedSinceUtc;
    private bool _dialogOpen;
    private bool _exiting;
    private Hotkey? _hotkeyTaken;
    private Hotkey? _hotkeyWarnedFor;

    public TrayContext(SettingsStore store, LatchSettings settings, bool showWindow)
    {
        _store = store;
        _settings = settings;

        _main = new MainForm();
        _main.UnlockRequested += (_, _) => UnlockInteractive();
        _main.LockRequested += (_, _) => LockNow(showErrors: true);
        _main.OpenRequested += (_, _) => OpenFolder();
        _main.SettingsRequested += (_, _) => OpenSettings();
        _ = _main.Handle; // create the handle now so other threads can marshal to the UI thread

        _unlockItem = new ToolStripMenuItem("&Unlock…", null, (_, _) => UnlockInteractive());
        _lockItem = new ToolStripMenuItem("&Lock now", null, (_, _) => LockNow(showErrors: true));
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("&Open FolderLatch", null, (_, _) => ShowMainWindow()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(_unlockItem);
        menu.Items.Add(_lockItem);
        menu.Items.Add(new ToolStripMenuItem("&Settings…", null, (_, _) => OpenSettings()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("E&xit", null, (_, _) => ExitApp()));

        _tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };

        _hotkey = new HotkeyWindow();
        _hotkey.Pressed += (_, _) => LockNow(showErrors: false, notify: true);

        _timer = new System.Windows.Forms.Timer { Interval = (int)TickInterval.TotalMilliseconds };
        _timer.Tick += (_, _) => Refresh();

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.SessionEnded += OnSessionEnded;
        Application.ApplicationExit += OnApplicationExit;

        if (_settings.LockOnStart && SafeGetState() == LatchState.Unlocked)
        {
            LockNow(showErrors: false);
        }

        Refresh();

        // After Refresh: the tray icon must have an image, or Windows drops the warning balloon.
        ApplyHotkey();
        _timer.Start();

        if (showWindow)
        {
            ShowMainWindow();
        }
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
        _main.ShowAndActivate();
    }

    // ---- State ---------------------------------------------------------------------------------------

    private LatchState SafeGetState()
    {
        try
        {
            return Latch.GetState(_settings.FolderPath);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return LatchState.Missing;
        }
    }

    /// <summary>Reads the state, runs the auto-lock and updates tray + window.</summary>
    private void Refresh()
    {
        _state = SafeGetState();

        if (_state == LatchState.Unlocked)
        {
            _unlockedSinceUtc ??= DateTime.UtcNow;
            var remaining = AutoLockRemaining();
            if (remaining is { } r && r <= TimeSpan.Zero)
            {
                LockNow(showErrors: false, notify: true);
                return;
            }
        }
        else
        {
            _unlockedSinceUtc = null;
        }

        UpdateUi();
    }

    private TimeSpan? AutoLockRemaining()
    {
        if (_settings.AutoLockMinutes <= 0 || _unlockedSinceUtc is null)
        {
            return null;
        }

        return _unlockedSinceUtc.Value + TimeSpan.FromMinutes(_settings.AutoLockMinutes) - DateTime.UtcNow;
    }

    private void UpdateUi()
    {
        var name = _settings.DisplayName;
        var stateText = _state switch
        {
            LatchState.Locked => "locked",
            LatchState.Unlocked => "unlocked",
            _ => "folder not found",
        };

        var tooltip = $"{name} ({stateText})";
        _tray.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        _tray.Icon = LatchIcons.ForTray(_state);

        _unlockItem.Enabled = _state == LatchState.Locked;
        _lockItem.Enabled = _state == LatchState.Unlocked;

        var detail = _state switch
        {
            LatchState.Unlocked when AutoLockRemaining() is { } r =>
                $"Locks automatically in {Math.Max(1, (int)Math.Ceiling(r.TotalMinutes))} min.",
            LatchState.Unlocked => "Auto-lock is off.",
            LatchState.Missing => "Check that the drive is connected, or choose the folder again in Settings.",
            _ => string.Empty,
        };
        var hotkey = _settings.GetLockHotkey();
        var shortcutText = !_settings.HotkeyEnabled
            ? "The lock shortcut is off (see Settings)."
            : _hotkeyTaken is not null
                ? $"The lock shortcut {_hotkeyTaken} is used by another app, so it doesn't work. Choose a different one in Settings."
                : $"Press {hotkey} in any app to lock the folder.";
        _main.UpdateView(name, _settings.FolderPath, _state, detail, shortcutText, _hotkeyTaken is not null);
    }

    // ---- Actions -------------------------------------------------------------------------------------

    private bool LockNow(bool showErrors, bool notify = false)
    {
        var folder = _settings.FolderPath;
        if (string.IsNullOrWhiteSpace(folder))
        {
            return false;
        }

        try
        {
            var wasUnlocked = Latch.GetState(folder) == LatchState.Unlocked;
            Latch.Lock(folder);
            ShellNotify.FolderChanged(folder);
            _unlockedSinceUtc = null;
            if (notify && wasUnlocked && !_exiting)
            {
                _tray.ShowBalloonTip(2000, _settings.DisplayName, "Folder locked.", ToolTipIcon.Info);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException)
        {
            if (showErrors)
            {
                Ui.ShowError(_main.Visible ? _main : null, $"Could not lock the folder.\n\n{ex.Message}");
            }
            else if (!_exiting)
            {
                _tray.ShowBalloonTip(4000, _settings.DisplayName, $"Could not lock the folder: {ex.Message}", ToolTipIcon.Warning);
            }

            return false;
        }
        finally
        {
            if (!_exiting)
            {
                _state = SafeGetState();
                UpdateUi();
            }
        }
    }

    private void UnlockInteractive()
    {
        if (_dialogOpen)
        {
            return;
        }

        var state = SafeGetState();
        if (state == LatchState.Unlocked)
        {
            OpenFolder();
            return;
        }

        if (state == LatchState.Missing)
        {
            Ui.ShowError(null, $"The folder was not found:\n{_settings.FolderPath}");
            return;
        }

        _dialogOpen = true;
        try
        {
            using var prompt = new CodePromptForm(
                $"Unlock {_settings.DisplayName}", "Enter your unlock code:", _settings.VerifyCode, _limiter);
            if (prompt.ShowDialog() != DialogResult.OK)
            {
                return;
            }
        }
        finally
        {
            _dialogOpen = false;
        }

        try
        {
            Latch.Unlock(_settings.FolderPath!);
            ShellNotify.FolderChanged(_settings.FolderPath!);
            _unlockedSinceUtc = DateTime.UtcNow;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Ui.ShowError(null, $"Could not unlock the folder.\n\n{ex.Message}");
            return;
        }
        finally
        {
            Refresh();
        }

        OpenFolder();
    }

    private void OpenFolder()
    {
        if (SafeGetState() != LatchState.Unlocked)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_settings.FolderPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Ui.ShowError(null, $"Could not open the folder.\n\n{ex.Message}");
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
                    $"{_settings.DisplayName} settings", "Enter your current unlock code to change settings:",
                    _settings.VerifyCode, _limiter);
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

            try
            {
                _store.Save(form.Result);
                StartupRegistration.Set(form.StartWithWindows, AppPaths.ExePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Ui.ShowError(null, $"Could not save settings.\n\n{ex.Message}");
                return;
            }

            _settings = form.Result;
            _limiter.Reset();
            ApplyHotkey();
        }
        finally
        {
            _dialogOpen = false;
            Refresh();
        }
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
        _exiting = true;
        LockNow(showErrors: true);
        ExitThread();
    }

    // ---- Windows events ------------------------------------------------------------------------------

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock && _settings.LockOnWindowsLock)
        {
            RunOnUi(() => LockNow(showErrors: false));
        }
    }

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e) => LockForShutdown();

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => LockForShutdown();

    private void OnApplicationExit(object? sender, EventArgs e) => LockForShutdown();

    /// <summary>Sign-out, shutdown or exit: lock without any UI. Safe to call from any thread, more than once.</summary>
    private void LockForShutdown()
    {
        _exiting = true;
        var folder = _settings.FolderPath;
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        try
        {
            Latch.Lock(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException)
        {
            // Nothing useful to show while Windows is shutting down.
        }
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
            _hotkey.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _main.AllowClose = true;
            _main.Dispose();
        }

        base.Dispose(disposing);
    }
}
