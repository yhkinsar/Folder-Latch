using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// Setup (first run) and Settings. Edits the folder list (Add / Remove), the code and the options.
/// Every added folder is checked with <see cref="PathGuard"/>, <see cref="FolderList"/>, <see cref="LatchedElsewhere"/>
/// (a folder latched by another setup is never taken over) and <see cref="JunctionLatch.CheckAdoptable(string)"/> (local
/// NTFS, not a link, not cloud-synced, same drive as its parent). Nothing changes on disk here: the caller adopts added
/// folders and releases removed ones after Save.
/// </summary>
internal sealed class SettingsForm : Form
{
    private const int ContentWidth = 460; // 96-DPI units
    private const int CardInner = ContentWidth - 32;

    private readonly LatchSettings? _current;
    private readonly WorkerView? _view;
    private readonly PathGuard _guard;
    private readonly bool _isSetup;
    private readonly List<string> _folders;
    private readonly List<string> _removed = [];
    private readonly FlowLayoutPanel _folderRows;
    private readonly Label _noFolders;
    private readonly Panel _scroll;
    private readonly FlowLayoutPanel _content;
    private readonly FlowLayoutPanel _footer;
    private readonly TextBox _codeBox;
    private readonly TextBox _confirmBox;
    private readonly TextBox _nameBox;
    private readonly NumericUpDown _autoLock;
    private readonly ToggleSwitch _lockOnWindowsLock;
    private readonly ToggleSwitch _lockOnStart;
    private readonly ToggleSwitch _hotkey;
    private readonly HotkeyBox _hotkeyBox;
    private readonly Hotkey? _activeHotkey;
    private readonly ToggleSwitch _startWithWindows;
    private bool _scaled;

    /// <param name="current">Current settings, or null on first run / when the settings file was lost.</param>
    /// <param name="startWithWindows">Initial state of the Start with Windows switch.</param>
    /// <param name="activeHotkey">The shortcut this running app already holds (so it isn't reported as taken).</param>
    /// <param name="view">The latch worker's latest view (folder states), or null in Setup.</param>
    public SettingsForm(LatchSettings? current, PathGuard guard, bool startWithWindows, Hotkey? activeHotkey = null,
        WorkerView? view = null)
    {
        _current = current;
        _view = view;
        _guard = guard;
        _activeHotkey = activeHotkey;
        _isSetup = current is null || !current.IsConfigured;
        var hasCode = current?.HasCode == true;
        var defaults = current ?? new LatchSettings();

        // Setup never takes folders over from an unfinished settings file (e.g. one whose code was deleted):
        // every folder is added again and checked, so a latched folder can't get a new code.
        _folders = _isSetup ? [] : defaults.FolderPaths.ToList();

        Ui.ApplyWindow(this);
        AutoSize = false;
        Padding = new Padding(0);
        Text = _isSetup ? "Set up FolderLatch" : $"{defaults.DisplayName} settings";
        Icon = LatchIcons.For(LatchState.Locked);
        ShowInTaskbar = true;

        // --- Folders ---------------------------------------------------------------------------------
        _folderRows = Ui.Column();
        _noFolders = Ui.Caption("No folders yet. Add the folder you want to latch.", CardInner);
        var addFolder = new ModernButton("&Add folder", ButtonKind.Secondary, Glyphs.Add) { Margin = new Padding(0, 8, 0, 6) };
        addFolder.Click += (_, _) => AddFolder();
        var foldersCard = new CardPanel();
        foldersCard.Controls.AddRange([
            _noFolders, _folderRows, addFolder,
            Ui.Caption($"Up to {FolderList.MaxFolders} folders on local NTFS drives. Removing a folder puts it back as a " +
                       "normal folder.", CardInner),
        ]);

        // Folders whose storage this Windows account can't open (e.g. after a reinstall): offer "Recover folders".
        if (!_isSetup && view?.States.Values.Contains(LatchState.NeedsRecovery) == true)
        {
            var recover = new ModernButton("&Recover folders…", ButtonKind.Secondary, Glyphs.Warning) { Margin = new Padding(0, 10, 0, 6) };
            recover.Click += (_, _) =>
            {
                RecoverRequested = true;
                DialogResult = DialogResult.Cancel;
                Close();
            };
            foldersCard.Controls.AddRange([
                recover,
                Ui.Caption("Some folders can't be opened on this Windows account (for example after reinstalling Windows). " +
                           "Recover folders closes Settings without saving and asks for your code.", CardInner),
            ]);
        }

        // --- Unlock code -----------------------------------------------------------------------------
        _codeBox = Ui.TextBox(CardInner, password: true);
        _codeBox.AccessibleName = hasCode ? "New code" : "Unlock code";
        _confirmBox = Ui.TextBox(CardInner, password: true);
        _confirmBox.AccessibleName = "Confirm code";
        var codeCard = new CardPanel();
        codeCard.Controls.AddRange([
            Ui.Strong(hasCode ? "New code" : "Unlock code"), _codeBox,
            Ui.Strong("Confirm code"), _confirmBox,
            Ui.Caption(
                (hasCode ? "Leave both empty to keep your current code. " : string.Empty) +
                $"One code for all folders, at least {UnlockCode.MinimumLength} characters. Don't reuse your Windows PIN.",
                CardInner),
        ]);

        // --- Locking ---------------------------------------------------------------------------------
        _autoLock = new NumericUpDown
        {
            Minimum = 0,
            Maximum = LatchSettings.MaxAutoLockMinutes,
            Value = Math.Clamp(defaults.AutoLockMinutes, 0, LatchSettings.MaxAutoLockMinutes),
            Width = 64,
            Margin = new Padding(8, 0, 8, 0),
            AccessibleName = "Auto-lock minutes",
        };
        Ui.Style(_autoLock);
        var autoLabel = Ui.Text("Lock after");
        var autoUnit = Ui.Text("minutes unlocked (0 = off)");
        autoLabel.Margin = autoUnit.Margin = new Padding(0, 4, 0, 0);
        var autoRow = Ui.Row(autoLabel, _autoLock, autoUnit);
        autoRow.Margin = new Padding(0, 0, 0, 8);

        _lockOnWindowsLock = new ToggleSwitch("Lock all when Windows is locked (Win+L)", defaults.LockOnWindowsLock);
        _lockOnStart = new ToggleSwitch("Lock all when FolderLatch starts", defaults.LockOnStart);
        _hotkey = new ToggleSwitch("Lock-all shortcut", defaults.HotkeyEnabled);
        _hotkeyBox = new HotkeyBox { Value = defaults.GetLockHotkey(), Enabled = defaults.HotkeyEnabled, Margin = new Padding(12, 6, 0, 0) };
        Ui.Style(_hotkeyBox);
        _hotkey.CheckedChanged += (_, _) => _hotkeyBox.Enabled = _hotkey.Checked;

        var lockingCard = new CardPanel();
        lockingCard.Controls.AddRange([
            autoRow, _lockOnWindowsLock, _lockOnStart, Ui.Row(_hotkey, _hotkeyBox),
            Ui.Caption("Click the shortcut box and press the keys: Ctrl, Alt or Shift with a letter, digit or F1–F24.", CardInner),
        ]);

        // --- General ---------------------------------------------------------------------------------
        _nameBox = Ui.TextBox(240);
        _nameBox.Text = defaults.DisplayName;
        _nameBox.MaxLength = 60;
        _nameBox.AccessibleName = "Tray name";
        _startWithWindows = new ToggleSwitch("Start with Windows (in the tray)", startWithWindows);
        var generalCard = new CardPanel();
        generalCard.Controls.AddRange([Ui.Strong("Tray name"), _nameBox, _startWithWindows]);

        // --- Page ------------------------------------------------------------------------------------
        _content = Ui.Column();
        _content.Padding = new Padding(20, 16, 20, 4);
        if (_isSetup)
        {
            _content.Controls.Add(Ui.Heading("Choose a folder and a code", ContentWidth));
            _content.Controls.Add(Ui.Caption(
                "Locked folders are hidden and blocked for casual browsing. FolderLatch doesn't encrypt anything; " +
                "docs/RECOVERY.md shows how to undo a lock without the app. You can add more folders later.",
                ContentWidth));
            _content.Controls[^1].Margin = new Padding(0, 0, 0, 12);
        }

        _content.Controls.AddRange([
            Ui.Section("Folders"), foldersCard,
            Ui.Section("Unlock code"), codeCard,
            Ui.Section("Locking"), lockingCard,
            Ui.Section("General"), generalCard,
        ]);
        foreach (var card in new[] { foldersCard, codeCard, lockingCard, generalCard })
        {
            card.MinimumSize = new Size(ContentWidth, 0);
        }

        _scroll = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Current.Window };
        _scroll.Controls.Add(_content);

        // Vertical scrolling only: the page is never wider than the window.
        _scroll.AutoScroll = false;
        _scroll.HorizontalScroll.Enabled = false;
        _scroll.HorizontalScroll.Visible = false;
        _scroll.HorizontalScroll.Maximum = 0;
        _scroll.AutoScroll = true;
        _scroll.Layout += (_, _) => CenterPage();
        _scroll.ClientSizeChanged += (_, _) => CenterPage();

        var save = new ModernButton(_isSetup ? "Start" : "Save", ButtonKind.Primary)
        {
            MinimumSize = new Size(110, 0),
            Margin = new Padding(0),
        };
        save.Click += (_, _) => TryAccept();
        var cancel = new ModernButton("Cancel") { MinimumSize = new Size(110, 0), DialogResult = DialogResult.Cancel };

        _footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(20, 12, 20, 16),
            BackColor = Theme.Current.Window,
        };
        _footer.Controls.AddRange([save, cancel]);
        cancel.Margin = new Padding(0, 0, 8, 0);

        Controls.Add(_scroll);
        Controls.Add(_footer);

        AcceptButton = save;
        CancelButton = cancel;
        UpdateFolderRows();
    }

    /// <summary>The new settings after Save (code already hashed). May have no folders: see <see cref="RemovesEverything"/>.</summary>
    public LatchSettings? Result { get; private set; }

    /// <summary>Folders from the old list that were removed; the caller releases them (moves them back).</summary>
    public IReadOnlyList<string> RemovedFolders => _removed;

    /// <summary>Folders that were not in the old list; the caller adopts them.</summary>
    public IReadOnlyList<string> AddedFolders => _folders.Where(p => !WasInOriginalList(p)).ToList();

    /// <summary>True when the user removed every folder: the caller unlocks them and forgets all settings.</summary>
    public bool RemovesEverything => Result is not null && Result.Folders.Count == 0;

    public bool StartWithWindows => _startWithWindows.Checked;

    /// <summary>"Recover folders…" was clicked: Settings closed without saving; the caller starts the recovery.</summary>
    public bool RecoverRequested { get; private set; }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _scaled = true;
        UpdateFolderRows();
        FitToContent();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(FitToContent); // after WinForms has rescaled the controls
    }

    /// <summary>
    /// As tall as the content, but at most 85 % of the screen (then the page scrolls). The window is always wide
    /// enough for the page plus a vertical scrollbar, and <see cref="CenterPage"/> keeps the page centred in
    /// whatever width the scrollbar leaves, so nothing is ever hidden behind it and the margins stay equal.
    /// </summary>
    private void FitToContent()
    {
        var area = Screen.FromControl(this).WorkingArea;
        var content = _content.GetPreferredSize(Size.Empty);
        var fullHeight = content.Height + _footer.GetPreferredSize(Size.Empty).Height;
        var scrollbar = SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi);
        ClientSize = new Size(content.Width + scrollbar, Math.Min(fullHeight, (int)(area.Height * 0.85)));
        if (Top + Height > area.Bottom)
        {
            Top = Math.Max(area.Top, area.Bottom - Height);
        }

        CenterPage();
    }

    /// <summary>Centres the page horizontally in the scroll area (runs on every layout of the scroll area).</summary>
    private void CenterPage()
    {
        var left = Math.Max(0, (_scroll.ClientSize.Width - _content.Width) / 2);
        if (_content.Left != left)
        {
            _content.Left = left;
        }
    }

    private bool WasInOriginalList(string path) =>
        !_isSetup && _current?.FolderPaths.Any(p => FolderList.IsSamePath(p, path)) == true;

    /// <summary>Rebuilds the folder rows. Before DPI scaling (constructor) only the empty-state text is updated.</summary>
    private void UpdateFolderRows()
    {
        _noFolders.Visible = _folders.Count == 0;
        if (!_scaled)
        {
            return;
        }

        _folderRows.SuspendLayout();
        foreach (Control c in _folderRows.Controls.Cast<Control>().ToList())
        {
            c.Dispose();
        }

        var width = _codeBox.Width; // same width as the other cards' contents, whatever DPI scaling was applied
        foreach (var path in _folders)
        {
            var known = WasInOriginalList(path);
            var state = known ? StateOf(path) : LatchState.Unlocked;
            var stateText = !known ? "Added when you save"
                : _view?.IsUpdating(path) == true ? "Updating…"
                : state switch
                {
                    LatchState.Locked => "Locked",
                    LatchState.Unlocked => "Unlocked",
                    LatchState.Missing => "Not found",
                    _ => "Needs attention",
                };
            var location = Path.GetDirectoryName(path) ?? path;
            var row = new FolderRowView(path) { ShowSeparator = _folderRows.Controls.Count > 0 };
            var folderPath = path;
            var remove = new ModernButton(string.Empty, ButtonKind.Subtle, Glyphs.Delete, "Remove from FolderLatch");
            remove.Click += (_, _) => RemoveFolder(folderPath);
            row.AddAction(remove);
            row.SetRowWidth(width);
            row.SetContent(new FolderEntry(path).Name, $"{stateText} · {location}", state);
            _folderRows.Controls.Add(row);
        }

        _folderRows.ResumeLayout(true);
    }

    private void AddFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose a folder to latch",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var error = CheckNewFolder(dialog.SelectedPath, out var folder);
        if (error is not null)
        {
            Ui.ShowError(this, error);
            return;
        }

        _folders.Add(folder);
        _removed.RemoveAll(p => FolderList.IsSamePath(p, folder));
        UpdateFolderRows();
        FitToContent();
    }

    private string? CheckNewFolder(string input, out string folder)
    {
        folder = string.Empty;
        input = input.Trim().Trim('"');

        var guardError = _guard.Check(input);
        if (guardError is not null)
        {
            return guardError;
        }

        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (!Directory.Exists(folder))
        {
            return "That folder doesn't exist. Create it first, or choose another one.";
        }

        var listError = FolderList.CheckCanAdd(folder, _folders);
        if (listError is not null)
        {
            return listError;
        }

        // A folder this app already manages (removed and re-added in this dialog) is fine as it is.
        if (WasInOriginalList(folder))
        {
            return null;
        }

        // Any other latched folder is refused, so deleting the settings file can't be used to set a new code.
        var known = _isSetup ? [] : _current?.FolderPaths.ToList() ?? [];
        try
        {
            return LatchedElsewhere.Check(folder, known) ?? JunctionLatch.CheckAdoptable(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or System.ComponentModel.Win32Exception)
        {
            return $"FolderLatch can't check this folder.\n\n{ex.Message}";
        }
    }

    private LatchState StateOf(string path) => _view?.StateOf(path) ?? LatchState.Missing;

    private void RemoveFolder(string path)
    {
        var name = new FolderEntry(path).Name;
        var known = WasInOriginalList(path);
        var state = known ? StateOf(path) : LatchState.Unlocked;
        // Also a conversion that stopped with an error (still Migrating): the release would be refused at Save.
        if (known && (_view?.IsUpdating(path) == true
                      || _current?.Folders.FirstOrDefault(f => FolderList.IsSamePath(f.Path, path))?.EffectiveStatus == FolderStatus.Migrating))
        {
            Ui.ShowError(this, $"“{name}” is being updated. Remove it again when the update has finished.");
            return;
        }

        if (known && state == LatchState.NeedsRecovery)
        {
            Ui.ShowError(this, $"FolderLatch can't open the storage of “{name}” on this Windows account. Use Recover folders " +
                               "first, or put it back by hand (docs/RECOVERY.md, section 3).");
            return;
        }

        if (known && state == LatchState.Conflict)
        {
            Ui.ShowError(this, $"Something else is now at the path of “{name}” while FolderLatch's storage still holds this " +
                               "folder. Move or rename it, then try again. If you were putting the folder back by hand, " +
                               "finish that first (docs/RECOVERY.md).");
            return;
        }

        var message = !known
            ? $"Remove “{name}” from the list?"
            : state switch
            {
                LatchState.Missing =>
                    $"“{name}” wasn't found (is the drive connected?). It will be removed from FolderLatch without " +
                    "being changed. If it comes back still locked, unlock it manually (see docs/RECOVERY.md)." +
                    "\n\nRemove it?",
                LatchState.Locked =>
                    $"“{name}” is locked. When you save, it will be unlocked and put back as a normal folder." +
                    "\n\nRemove it?",
                LatchState.NotAdopted =>
                    $"“{name}” is already a normal folder again. When you save, FolderLatch forgets it and removes only its " +
                    "own leftovers; your files are not changed.\n\nRemove it?",
                _ => $"When you save, “{name}” will be put back as a normal folder. Close programs and File Explorer " +
                     "windows using it first.\n\nRemove it?",
            };

        if (MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        _folders.RemoveAll(p => FolderList.IsSamePath(p, path));
        if (WasInOriginalList(path))
        {
            _removed.Add(path);
        }

        UpdateFolderRows();
        FitToContent();
    }

    private void TryAccept()
    {
        var error = ValidateInput();
        if (error is not null)
        {
            Ui.ShowError(this, error);
            return;
        }

        if (!_isSetup && _folders.Count == 0)
        {
            var confirm = MessageBox.Show(this,
                "You removed every folder. When you continue, FolderLatch puts them back as normal folders, forgets " +
                "all its settings (including your code), turns off Start with Windows and closes.\n\nContinue?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes)
            {
                return;
            }
        }

        var result = _current?.Clone() ?? new LatchSettings();
        result.Folders = _folders.Select(p => new FolderEntry(p)).ToList();
        result.FolderPath = null;
        result.SchemaVersion = LatchSettings.V3SchemaVersion;
        result.TrayName = string.IsNullOrWhiteSpace(_nameBox.Text) ? LatchSettings.DefaultTrayName : _nameBox.Text.Trim();
        result.AutoLockMinutes = (int)_autoLock.Value;
        result.LockOnWindowsLock = _lockOnWindowsLock.Checked;
        result.LockOnStart = _lockOnStart.Checked;
        result.HotkeyEnabled = _hotkey.Checked;
        result.LockHotkey = _hotkeyBox.Value.ToString();

        if (_codeBox.Text.Length > 0)
        {
            UseWaitCursor = true;
            try
            {
                result.SetCode(UnlockCode.Create(_codeBox.Text));
            }
            finally
            {
                UseWaitCursor = false;
            }
        }

        Result = result;
        DialogResult = DialogResult.OK;
        Close();
    }

    private string? ValidateInput()
    {
        if (_isSetup && _folders.Count == 0)
        {
            return "Add the folder you want to latch.";
        }

        if (_folders.Count == 0)
        {
            return null; // removing everything: no code or shortcut checks needed
        }

        var needsCode = _current?.HasCode != true;
        if (needsCode || _codeBox.Text.Length > 0 || _confirmBox.Text.Length > 0)
        {
            if (!UnlockCode.IsValidNewCode(_codeBox.Text))
            {
                return $"The unlock code must be at least {UnlockCode.MinimumLength} characters.";
            }

            if (!string.Equals(_codeBox.Text, _confirmBox.Text, StringComparison.Ordinal))
            {
                return "The two codes don't match.";
            }
        }

        if (_hotkey.Checked && _hotkeyBox.Value != _activeHotkey && !HotkeyWindow.IsAvailable(_hotkeyBox.Value))
        {
            return $"{_hotkeyBox.Value} is already used by another app (or reserved by Windows). " +
                   "Click the shortcut box and press a different combination.";
        }

        return null;
    }
}
