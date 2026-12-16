using System.Diagnostics;
using FolderLatch.Core;
using Microsoft.Win32;

namespace FolderLatch.App;

/// <summary>
/// The running app: tray icon, status window, hotkey and Windows session events, for all latched folders. Every lock,
/// unlock, repair and state read runs on the <see cref="LatchWorker"/>; this class only shows what the worker reports
/// (<see cref="WorkerView"/>) and never decides a state itself.
/// <para>
/// Event-driven (REVIEW-PLAN B): no polling. States are re-read after the app's own operations, when a
/// <see cref="ParentWatchers"/> event arrives, when the window is shown or activated, the tray menu opens, Settings opens,
/// after resume and after session unlock. Auto-lock is one one-shot timer for the earliest deadline, running only while a
/// folder is unlocked and auto-lock is on. With everything locked and the window closed nothing runs.
/// </para>
/// Privacy rule: the tray, tooltips and balloons never show folder names, paths or counts of latched folders; the status
/// window shows the folder list only after the unlock code was entered (<see cref="_revealed"/>). Before the code every
/// folder shows only Locked or Unlocked (<see cref="WorkerView.PublicStates"/>); details and fixes show after the code.
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    // While the folder list is visible with an unlocked folder, its "locks in N min" text is redrawn this often (no disk).
    private static readonly TimeSpan RowTick = TimeSpan.FromSeconds(15);

    private readonly SettingsStoreV3 _store;
    private readonly AttemptLimiter _limiter = new();
    private readonly NotifyIcon _tray;
    private readonly MainForm _main;
    private readonly HotkeyWindow _hotkey;
    private readonly SynchronizationContext _ui;
    private readonly LatchWorker _worker;
    private readonly ParentWatchers _watchers;
    private readonly System.Windows.Forms.Timer _autoLockTimer;
    private readonly System.Windows.Forms.Timer _rowTimer;
    private readonly System.Windows.Forms.Timer _trimTimer;
    private readonly ToolStripMenuItem _lockAllItem;

    // When each folder was seen unlocked, in Environment.TickCount64 ms: unlike the wall clock it can't be set back
    // to postpone auto-lock, and it keeps counting during sleep (a folder due to lock locks right after resume).
    private readonly Dictionary<string, long> _unlockedSince = new(StringComparer.OrdinalIgnoreCase);

    // Rows with an operation the user started (buttons disabled): path → "Locking…" / "Unlocking…".
    private readonly Dictionary<string, string> _busy = new(StringComparer.OrdinalIgnoreCase);

    private LatchSettings _settings;
    private WorkerView _view;
    // _overall: the real combined state (after the code: folder list, its Lock all). _publicOverall: what anyone may see
    // before the code (tray icon, tooltip, menu, balloons, start screen): only Unlocked, Locked or Missing.
    private LatchState _overall = LatchState.Missing;
    private LatchState _publicOverall = LatchState.Missing;
    private LatchState? _trayIconState;
    private bool _revealed;
    private bool _dialogOpen;
    private bool _applying;
    private bool _recovering;
    private volatile bool _exiting;
    private Hotkey? _hotkeyTaken;
    private Hotkey? _hotkeyWarnedFor;

    /// <param name="settings">Loaded settings; the latch worker owns them from now on.</param>
    public TrayContext(SettingsStoreV3 store, LatchSettings settings, bool showWindow)
    {
        _store = store;

        _main = new MainForm();
        _main.UnlockRequested += (_, _) => UnlockInteractive();
        _main.LockAllRequested += (_, _) => LockAll(showErrors: true, attended: true);
        _main.SettingsRequested += (_, _) => OpenSettings();
        _main.RecoverRequested += (_, _) => RecoverFolders();
        _main.HideListRequested += (_, _) => HideList();
        _main.UnlockFolderRequested += (_, path) => UnlockFolder(path);
        _main.LockFolderRequested += (_, path) => LockFolder(path);
        _main.OpenFolderRequested += (_, path) => OpenFolder(path);
        _main.Activated += (_, _) => RefreshAll();
        _main.VisibleChanged += (_, _) =>
        {
            if (!_main.Visible)
            {
                HideList();
                ScheduleTrim();
            }

            UpdateRowTimer();
        };

        // A minimized window can be restored from the taskbar by anyone: hide the list like closing does.
        _main.Resize += (_, _) =>
        {
            if (_main.WindowState == FormWindowState.Minimized)
            {
                HideList();
            }
        };

        // Marshal from other threads through the UI thread's own context, never through a form (REVIEW-PLAN D).
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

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

        _autoLockTimer = new System.Windows.Forms.Timer();
        _autoLockTimer.Tick += (_, _) => AutoLockDue();
        _rowTimer = new System.Windows.Forms.Timer { Interval = (int)RowTick.TotalMilliseconds };
        _rowTimer.Tick += (_, _) => UpdateUi();

        _worker = new LatchWorker(store, settings, AppScanner.Create(), _ui);
        _view = _worker.View;
        _settings = _view.Settings;
        _worker.Changed += OnWorkerChanged;
        _watchers = new ParentWatchers(_ui, paths => _worker.Refresh(paths));

        // No folder names or paths in the tray menu, by design.
        _lockAllItem = new ToolStripMenuItem("&Lock all", null, (_, _) => LockAll(showErrors: true, attended: true));
        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("&Open FolderLatch", null, (_, _) => ShowMainWindow());
        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripMenuItem("&Unlock…", null, (_, _) => UnlockInteractive()));
        menu.Items.Add(_lockAllItem);
        menu.Items.Add(new ToolStripMenuItem("&Settings…", null, (_, _) => OpenSettings()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("E&xit", null, (_, _) => ExitApp()));
        menu.Opening += (_, _) => RefreshAll();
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
        _hotkey.Pressed += (_, _) => LockAll(showErrors: false, attended: false, notify: true);

        // A close tool that sends WM_CLOSE to every window of the process would otherwise destroy the hidden hotkey, tray
        // and SystemEvents windows and leave the app running without its shortcut, tray icon and Win+L/sign-out locking.
        // Treat it like Exit: lock all, then end (REVIEW-PLAN A, docs/TESTING.md B29).
        _hotkey.CloseRequested += (_, _) =>
        {
            if (!_exiting)
            {
                ExitApp();
            }
        };

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.SessionEnded += OnSessionEnded;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Application.ApplicationExit += OnApplicationExit;

        ApplyView(_view);

        // After the first view: the tray icon must have an image, or Windows drops the warning balloon.
        ApplyHotkey();
        _worker.Start(lockOnStart: _settings.LockOnStart);
        _watchers.Sync(_settings.FolderPaths);

        if (showWindow)
        {
            ShowMainWindow();
        }
        else
        {
            ScheduleTrim();
        }
    }

    /// <summary>A tray balloon. Its text never names a folder.</summary>
    private void ShowBalloon(int milliseconds, string text, ToolTipIcon icon)
    {
        TestUiLog.Write("balloon", text);
        _tray.ShowBalloonTip(milliseconds, _settings.DisplayName, text, icon);
    }

    private void ScheduleTrim()
    {
        _trimTimer.Stop();
        _trimTimer.Start();
    }

    /// <summary>Called by <see cref="SingleInstance"/> from a thread-pool thread.</summary>
    public void ShowMainWindowFromAnyThread() => _ui.Post(_ =>
    {
        if (!_exiting && !_main.IsDisposed)
        {
            ShowMainWindow();
        }
    }, null);

    /// <summary>
    /// Called by <see cref="SingleInstance"/> from a thread-pool thread after <c>--lock</c> in another process: re-read
    /// every folder, so the tray and window follow also where no watcher saw the change.
    /// </summary>
    public void RefreshFromAnyThread() => _ui.Post(_ => RefreshAll(), null);

    private void ShowMainWindow()
    {
        RefreshAll();
        UpdateUi(window: true);
        _main.ShowAndActivate();
    }

    // ---- State ---------------------------------------------------------------------------------------

    /// <summary>Asks the worker to re-read every folder, and re-creates watchers that are missing (drive back, error).</summary>
    private void RefreshAll()
    {
        if (_exiting)
        {
            return;
        }

        _worker.Refresh();
        _watchers.Sync(_settings.FolderPaths);
    }

    private void OnWorkerChanged(WorkerView view)
    {
        if (_exiting || _main.IsDisposed)
        {
            return;
        }

        var foldersChanged = !_view.Settings.FolderPaths.SequenceEqual(view.Settings.FolderPaths, StringComparer.OrdinalIgnoreCase);
        ApplyView(view);
        if (foldersChanged)
        {
            _watchers.Sync(_settings.FolderPaths);
        }
    }

    private void ApplyView(WorkerView view)
    {
        var previous = _view;
        _view = view;
        _settings = view.Settings;

        // Auto-lock follows what anyone sees (2.0.2): every folder that shows Unlocked before the code is locked
        // automatically, also one put back by hand (the lock sets it up again) or one whose storage this account can't
        // open while its junction is there. So "Unlocked folders lock automatically after N min" is true for all of them.
        var now = Environment.TickCount64;
        foreach (var (path, state) in view.PublicStates)
        {
            if (state == LatchState.Unlocked)
            {
                _unlockedSince.TryAdd(path, now);
            }
            else
            {
                _unlockedSince.Remove(path);
            }
        }

        foreach (var stale in _unlockedSince.Keys.Where(k => !view.PublicStates.ContainsKey(k)).ToList())
        {
            _unlockedSince.Remove(stale);
        }

        _overall = view.Overall;
        _publicOverall = view.PublicOverall;

        // A lock just finished (any way: its Lock button, Lock all, the shortcut, Win+L, auto-lock) or the last unlocked
        // folder was locked outside the app, and every folder is fully locked now: close the list and go back to the start
        // screen, which always means that. Not while a lock is still running (the rows show "Locking…"), not after a lock
        // that failed partway (the list shows the problem), not when the list opens with everything locked.
        if (_revealed && WorkerView.BackToStartScreen(previous, view))
        {
            _revealed = false;
        }

        ScheduleAutoLock();
        UpdateUi();
    }

    private TimeSpan? AutoLockRemaining(string path)
    {
        if (_settings.AutoLockMinutes <= 0 || !_unlockedSince.TryGetValue(path, out var since))
        {
            return null;
        }

        return TimeSpan.FromMinutes(_settings.AutoLockMinutes) - TimeSpan.FromMilliseconds(Environment.TickCount64 - since);
    }

    /// <summary>One-shot timer for the earliest auto-lock deadline; stopped when nothing is unlocked or auto-lock is off.</summary>
    private void ScheduleAutoLock()
    {
        _autoLockTimer.Stop();
        if (_exiting || _settings.AutoLockMinutes <= 0 || _unlockedSince.Count == 0)
        {
            return;
        }

        var period = (long)TimeSpan.FromMinutes(_settings.AutoLockMinutes).TotalMilliseconds;
        var wait = _unlockedSince.Values.Min() + period - Environment.TickCount64;
        _autoLockTimer.Interval = (int)Math.Clamp(wait, 1, int.MaxValue);
        _autoLockTimer.Start();
    }

    private void AutoLockDue()
    {
        _autoLockTimer.Stop();
        var now = Environment.TickCount64;
        foreach (var path in _unlockedSince.Keys.ToList())
        {
            if (AutoLockRemaining(path) is not { } r || r > TimeSpan.Zero)
            {
                continue;
            }

            _unlockedSince[path] = now; // if the lock fails, try again one period later (never in a loop)
            _worker.Lock(path, results =>
            {
                if (_exiting)
                {
                    return;
                }

                // Auto-lock is unattended: a lock that failed partway still closes an open folder list (the start
                // screen shows the honest state before the code; the problem shows after the code).
                var failed = results.Any(x => x.Error is not null && FolderList.IsSamePath(x.Path, path));
                if (_revealed && WorkerView.CloseListWhenLockEnds(_view, attended: false, failed))
                {
                    HideList();
                }

                if (results.Any(x => x.Succeeded && FolderList.IsSamePath(x.Path, path)))
                {
                    ShowBalloon(2000, "A folder was locked automatically.", ToolTipIcon.Info);
                }
            });
        }

        ScheduleAutoLock();
    }

    /// <summary>
    /// Updates the tray, and the status window while it is visible. A hidden window is brought up to date by
    /// <see cref="ShowMainWindow"/> just before it shows.
    /// </summary>
    private void UpdateUi(bool window = false)
    {
        if (_exiting || _main.IsDisposed)
        {
            return;
        }

        // The tray is visible to anyone: only the state before the code (Locked / Unlocked / not found).
        var name = _settings.DisplayName;
        var stateText = _publicOverall switch
        {
            LatchState.Unlocked => "unlocked",
            LatchState.Missing => "not found",
            _ => "locked",
        };
        var tooltip = $"{name} ({stateText})";
        tooltip = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        if (_tray.Text != tooltip)
        {
            TestUiLog.Write("tooltip", tooltip);
        }

        _tray.Text = tooltip;
        if (_trayIconState != _publicOverall)
        {
            TestUiLog.Write("icon", _publicOverall.ToString()); // the functional test can't see the tray icon itself
            _trayIconState = _publicOverall;
        }

        _tray.Icon = LatchIcons.ForTray(_publicOverall);
        _lockAllItem.Enabled = _view.PublicCanLockAll;

        if (window || _main.Visible)
        {
            UpdateWindow();
        }

        UpdateRowTimer();
    }

    private void UpdateRowTimer()
    {
        var needed = !_exiting && !_main.IsDisposed && _main.Visible && _revealed && _settings.AutoLockMinutes > 0
                     && _unlockedSince.Count > 0;
        if (needed != _rowTimer.Enabled)
        {
            _rowTimer.Enabled = needed;
        }
    }

    private void UpdateWindow()
    {
        var name = _settings.DisplayName;

        // Without the code: no names, no paths, no counts, and only Locked / Unlocked / not found (the public state). After
        // the code (list shown): the real state, with "needs attention" and the fixes in the rows.
        var overall = _revealed ? _overall : _publicOverall;
        // A one-time update of a folder shows only on its row after the code ("Updating… N items").
        var detail = overall switch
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
                .Select(BuildRow)
                .ToList();
        }

        var hotkey = _settings.GetLockHotkey();
        var shortcutText = !_settings.HotkeyEnabled
            ? "The lock shortcut is off (see Settings)."
            : _hotkeyTaken is not null
                ? $"The lock shortcut {_hotkeyTaken} is used by another app, so it doesn't work. Choose a different one in Settings."
                : $"Press {hotkey} in any app to lock all folders.";

        _main.UpdateView(name, overall, detail, rows, shortcutText, _hotkeyTaken is not null,
            offerRecover: _revealed && AnyNeedsRecovery,
            canLockAll: _revealed ? _view.CanLockAllNow : _view.PublicCanLockAll);
    }

    /// <summary>Some folder's storage can't be opened on this Windows account: "Recover folders…" is offered after the code only.</summary>
    private bool AnyNeedsRecovery => _view.States.Values.Contains(LatchState.NeedsRecovery);

    /// <summary>One row of the folder list (after the code).</summary>
    private FolderRow BuildRow(FolderEntry f)
    {
        var path = f.Path;
        var state = _view.StateOf(path);
        // A lock that has started shows "Locking…" until it is done (L7), whichever way it was started.
        var busy = _busy.GetValueOrDefault(path) ?? (_view.IsLocking(path) ? "Locking…" : null);
        var updating = _view.Updating.TryGetValue(path, out var done);
        var waiting = _view.UnlockAfterUpdate.Contains(path, StringComparer.OrdinalIgnoreCase);
        var note = _view.Notes.GetValueOrDefault(path);

        string status;
        var warning = false;
        if (busy is not null)
        {
            status = busy;
        }
        else if (updating)
        {
            status = (done > 0 ? $"Updating… {done:N0} items" : "Updating…") + (waiting ? " · unlocks when done" : string.Empty);
        }
        else
        {
            status = state switch
            {
                LatchState.Locked => "Locked",
                LatchState.Unlocked => AutoLockRemaining(path) is { } r
                    ? $"Locks in {Math.Max(1, (int)Math.Ceiling(r.TotalMinutes))} min"
                    : "Unlocked",
                LatchState.Missing => "Not found. Is the drive connected?",
                LatchState.Conflict when _view.EmptyAtPath.Contains(path) =>
                    "An empty folder is now at this path. Delete it (it holds nothing), then lock again.",
                LatchState.Conflict => "Something else is now at this path. Move or rename it, then lock again.",
                LatchState.NotAdopted => "A normal folder again (put back by hand). Lock to set it up again, or remove it in Settings.",
                LatchState.NeedsRecovery => "This Windows account can't open its storage (after reinstalling Windows?). Use Recover folders.",
                _ => "Needs attention. Lock all to repair it.",
            };
            warning = EntryLatch.NeedsAttention(state);
            if (note is not null && state is LatchState.Locked or LatchState.Unlocked)
            {
                status += " · " + note;
                warning = true;
            }
        }

        return new FolderRow(
            path,
            f.Name,
            state,
            status,
            warning,
            CanOpen: state == LatchState.Unlocked && !updating,
            CanLock: state is LatchState.Unlocked or LatchState.NotAdopted && !updating,
            CanUnlock: state == LatchState.Locked,
            Enabled: busy is null && !waiting);
    }

    // ---- Actions -------------------------------------------------------------------------------------

    /// <summary>
    /// Locks every folder (on the worker). An open folder list stays while the lock runs (its rows show "Locking…") and
    /// closes once every folder is fully locked (<see cref="ApplyView"/>). After a failure it stays and shows the problem
    /// only when the user pressed Lock all (<paramref name="attended"/>: window button, tray menu); after the shortcut or
    /// Win+L it closes when the job ends (<see cref="WorkerView.CloseListWhenLockEnds"/>). A hidden window or the start
    /// screen is left as it is: it shows Locked only once the lock is done. Messages never name a folder.
    /// </summary>
    private void LockAll(bool showErrors, bool attended, bool notify = false)
    {
        var wasUnlocked = _publicOverall == LatchState.Unlocked;
        _worker.LockAll(results =>
        {
            if (_exiting)
            {
                return;
            }

            // Also when Lock all had nothing to do (everything was locked already): the start screen. After a failure
            // only an unattended lock (shortcut, Win+L) closes the list.
            if (_revealed && WorkerView.CloseListWhenLockEnds(_view, attended, failed: results.Any(r => r.Error is not null)))
            {
                HideList();
            }

            // Shown without the code: only folders that still show Unlocked count. Other problems (e.g. something else at
            // a folder's path; its data is locked) show in the folder list after the code.
            var failed = EntryLatch.CountVisibleFailures(results);
            if (failed > 0)
            {
                var message = $"Could not lock {failed} folder(s). Close programs using them or check the drive, then try again.";
                if (showErrors)
                {
                    Ui.ShowError(_main.Visible ? _main : null, message);
                }
                else
                {
                    ShowBalloon(4000, message, ToolTipIcon.Warning);
                }
            }
            else if (notify && wasUnlocked)
            {
                ShowBalloon(2000, "All folders locked.", ToolTipIcon.Info);
            }
        });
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

    /// <summary>Asks for the code. One folder: unlock it. Several: show the list.</summary>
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
        RefreshAll();

        var paths = _settings.FolderPaths.ToList();
        if (paths.Count == 1 && _view.StateOf(paths[0]) == LatchState.Locked)
        {
            UnlockFolder(paths[0]);
        }

        UpdateUi(window: true);
        _main.ShowAndActivate();
    }

    /// <summary>
    /// Only reachable from the revealed list (the code was already entered). Unlocks only: it never opens
    /// File Explorer by itself (use the row's Open button). Runs on the worker; the row shows "Unlocking…".
    /// </summary>
    private void UnlockFolder(string path)
    {
        if (!_revealed || _busy.ContainsKey(path))
        {
            return;
        }

        _busy[path] = "Unlocking…";
        UpdateUi();
        _worker.Unlock(path, (outcome, error) =>
        {
            _busy.Remove(path);
            if (outcome == UnlockOutcome.Unlocked)
            {
                _unlockedSince[path] = Environment.TickCount64;
                ScheduleAutoLock();
            }
            else if (outcome == UnlockOutcome.Failed && !_exiting)
            {
                Ui.ShowError(_main.Visible ? _main : null, $"Could not unlock the folder.\n\n{error}");
            }

            UpdateUi();
        });
    }

    private void LockFolder(string path)
    {
        if (_busy.ContainsKey(path))
        {
            return;
        }

        _busy[path] = "Locking…";
        UpdateUi();
        _worker.Lock(path, results =>
        {
            _busy.Remove(path);
            // A Lock all that came in meanwhile may have taken this request over: look for this folder's result.
            if (!_exiting && results.FirstOrDefault(r => FolderList.IsSamePath(r.Path, path))?.Error is { } error)
            {
                Ui.ShowError(_main.Visible ? _main : null, $"Could not lock the folder.\n\n{error}");
            }

            UpdateUi();
        });
    }

    /// <summary>Opens the folder at its own (visible) path, never its storage path.</summary>
    private void OpenFolder(string path)
    {
        if (!_revealed || _view.StateOf(path) != LatchState.Unlocked)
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

        if (_applying || _recovering)
        {
            Ui.ShowError(_main.Visible ? _main : null, "FolderLatch is still saving your last changes. Try again in a moment.");
            return;
        }

        var recover = false;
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

            RefreshAll();
            using var form = new SettingsForm(
                _settings, AppPaths.CreatePathGuard(_store), StartupRegistration.IsEnabled(), _hotkey.Current, _view);
            var answer = form.ShowDialog();
            recover = form.RecoverRequested;
            if (answer != DialogResult.OK || form.Result is null)
            {
                return;
            }

            var startWithWindows = form.StartWithWindows;
            _applying = true;
            _worker.Apply(new SettingsChange(form.Result, form.AddedFolders, form.RemovedFolders),
                outcome => OnApplied(outcome, startWithWindows));
        }
        finally
        {
            _dialogOpen = false;
            if (recover)
            {
                RecoverFolders(); // Settings → Recover folders… closed Settings without saving
            }
        }
    }

    /// <summary>
    /// "Recover folders" (status window, or Settings): for folders whose storage this Windows account can't open (store id
    /// unreadable after a reinstall or from another account). Asks for the code first (the code in these settings, i.e.
    /// the old one): no code, no recovery. Then finds the folders again (<see cref="FolderRecovery"/>). Only if their
    /// storage belongs to another account does it ask for administrator rights, ONCE, for a helper that only gives the
    /// storage to this account (<see cref="ElevatedRecovery"/>); cancelled → nothing changed. Messages give counts, never
    /// names (they are shown only after the code, and never as balloons).
    /// </summary>
    private async void RecoverFolders()
    {
        if (_dialogOpen || _recovering || _applying || _exiting)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            using var prompt = new CodePromptForm(
                "Recover folders", "Enter your unlock code", _settings.VerifyCode, _limiter, acceptText: "Continue");
            if (prompt.ShowDialog() != DialogResult.OK)
            {
                return;
            }
        }
        finally
        {
            _dialogOpen = false;
        }

        _recovering = true;
        try
        {
            var (plan, error) = await Ask<RecoveryPlan>(_worker.AnalyzeRecovery);
            if (_exiting)
            {
                return;
            }

            if (plan is null)
            {
                Ui.ShowError(Owner, $"Could not recover the folders. Nothing was changed.\n\n{error}");
                return;
            }

            if (plan.Total == 0)
            {
                Inform("No folder needs to be recovered.");
                return;
            }

            if (plan.NeedsElevation)
            {
                var go = MessageBox.Show(Owner,
                    "The storage of some folders belongs to another Windows account (for example the one used before " +
                    "Windows was reinstalled). FolderLatch needs administrator permission once to give it to this account. " +
                    "Windows asks for it next.\n\nContinue?",
                    "FolderLatch", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                if (go != DialogResult.OK)
                {
                    Inform(RecoveryCancelled);
                    return;
                }

                int? exit;
                try
                {
                    exit = await ElevatedRecovery.RunAsync(_store.SettingsPath);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
                {
                    Ui.ShowError(Owner, $"Could not start the administrator step. Nothing was changed.\n\n{ex.Message}");
                    return;
                }

                if (_exiting)
                {
                    return;
                }

                if (exit is null)
                {
                    Inform(RecoveryCancelled);
                    return;
                }

                if (exit is OwnershipRepair.ExitRefused or OwnershipRepair.ExitFailed)
                {
                    Ui.ShowError(Owner, $"The administrator step did not finish (code {exit}). Nothing was recovered.");
                    return;
                }
            }

            var (result, recoverError) = await Ask<RecoveryResult>(_worker.Recover);
            if (_exiting)
            {
                return;
            }

            if (result is null)
            {
                Ui.ShowError(Owner, $"Could not recover the folders.\n\n{recoverError}");
                return;
            }

            var message = result.Recovered > 0 ? $"{result.Recovered} folder(s) recovered." : "No folder could be recovered.";
            if (result.NotRecovered > 0)
            {
                message += $"\n\n{result.NotRecovered} folder(s) could not be recovered and still need attention. " +
                           "See docs/RECOVERY.md, section 3.";
            }

            Inform(message);
        }
        finally
        {
            _recovering = false;
            RefreshAll();
        }
    }

    private const string RecoveryCancelled = "Recovery was cancelled. Nothing was changed.";

    private IWin32Window? Owner => _main.Visible ? _main : null;

    private void Inform(string message) =>
        MessageBox.Show(Owner, message, "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Information);

    /// <summary>Runs a worker request that answers with a callback (on the UI thread) and awaits it.</summary>
    private static Task<(T? Value, string? Error)> Ask<T>(Action<Action<T?, string?>> request)
        where T : class
    {
        var answer = new TaskCompletionSource<(T?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        request((value, error) => answer.TrySetResult((value, error)));
        return answer.Task;
    }

    /// <summary>The worker saved the Settings changes (added folders adopted, removed ones released).</summary>
    private void OnApplied(ApplyOutcome outcome, bool startWithWindows)
    {
        _applying = false;
        if (_exiting)
        {
            return;
        }

        if (outcome.Errors.Count > 0)
        {
            Ui.ShowError(null,
                "Some folders could not be added or removed. Folders that could not be removed stay in FolderLatch.\n\n" +
                string.Join("\n\n", outcome.Errors));
        }

        if (outcome.Unconfigured)
        {
            Unconfigure(outcome.SaveError);
            return;
        }

        if (outcome.SaveError is not null)
        {
            Ui.ShowError(null, outcome.SaveError);
        }
        else
        {
            try
            {
                StartupRegistration.Set(startWithWindows, AppPaths.ExePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Ui.ShowError(null, $"Could not change Start with Windows.\n\n{ex.Message}");
            }
        }

        _limiter.Reset();
        ApplyHotkey();
    }

    /// <summary>The last folder was removed: settings deleted (by the worker); stop starting with Windows, exit without locking.</summary>
    private void Unconfigure(string? deleteError)
    {
        try
        {
            StartupRegistration.Set(false, AppPaths.ExePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            deleteError ??= ex.Message;
        }

        if (deleteError is not null)
        {
            Ui.ShowError(null, deleteError);
        }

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
                ShowBalloon(6000,
                    $"{hotkey} is already used by another app, so the lock shortcut doesn't work. " +
                    "Choose a different one in Settings.", ToolTipIcon.Warning);
            }
        }

        UpdateUi();
    }

    /// <summary>Exit from the tray: lock everything now (synchronous, hide first), then close.</summary>
    private void ExitApp()
    {
        HideList();
        var failed = EntryLatch.CountVisibleFailures(_worker.LockNow()); // shown without the code
        if (failed > 0)
        {
            Ui.ShowError(_main.Visible ? _main : null,
                $"Could not lock {failed} folder(s). Close programs using them or check the drive, then try again.");
        }

        _exiting = true;
        ExitThread();
    }

    // ---- Windows events ------------------------------------------------------------------------------

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _ui.Post(_ =>
            {
                if (_exiting)
                {
                    return;
                }

                if (_settings.LockOnWindowsLock)
                {
                    LockAll(showErrors: false, attended: false);
                }
                else
                {
                    HideList();
                }
            }, null);
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _ui.Post(_ => RefreshAll(), null);
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _ui.Post(_ =>
            {
                RefreshAll();
                ScheduleAutoLock(); // the monotonic clock counted the sleep: a due folder locks now
            }, null);
        }
    }

    /// <summary>
    /// Sign-out or shutdown is about to start: lock every folder now, on this thread (hide first, ~ms). Windows can still
    /// cancel it (an app with unsaved work blocks it), so the app keeps running normally; it only hides the list.
    /// </summary>
    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        _worker.LockNow();
        _ui.Post(_ => HideList(), null);
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e) => LockForShutdown();

    private void OnApplicationExit(object? sender, EventArgs e) => LockForShutdown();

    /// <summary>Sign-out, shutdown or exit: lock every folder without any UI. Safe from any thread, more than once.</summary>
    private void LockForShutdown()
    {
        _exiting = true;
        _worker.LockNow();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.SessionEnded -= OnSessionEnded;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            Application.ApplicationExit -= OnApplicationExit;

            _autoLockTimer.Dispose();
            _rowTimer.Dispose();
            _trimTimer.Dispose();
            _watchers.Dispose();
            _worker.Dispose();
            _hotkey.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _main.AllowClose = true;
            _main.Dispose();
        }

        base.Dispose(disposing);
    }
}
