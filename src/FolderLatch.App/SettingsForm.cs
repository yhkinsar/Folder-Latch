using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// Setup (first run) and Settings. Edits the folder list (Add… / Remove), the code and the options.
/// Every added folder is checked with <see cref="PathGuard"/> and <see cref="FolderList"/>, and a folder that is
/// already latched is never adopted. Removed folders are only unlocked by the caller after OK.
/// </summary>
internal sealed class SettingsForm : Form
{
    private readonly LatchSettings? _current;
    private readonly PathGuard _guard;
    private readonly bool _isSetup;
    private readonly List<string> _folders;
    private readonly List<string> _removed = [];
    private readonly ListView _folderList;
    private readonly Button _removeButton;
    private readonly TextBox _codeBox;
    private readonly TextBox _confirmBox;
    private readonly TextBox _nameBox;
    private readonly NumericUpDown _autoLock;
    private readonly CheckBox _lockOnWindowsLock;
    private readonly CheckBox _lockOnStart;
    private readonly CheckBox _hotkey;
    private readonly HotkeyBox _hotkeyBox;
    private readonly Hotkey? _activeHotkey;
    private readonly CheckBox _startWithWindows;

    /// <param name="current">Current settings, or null on first run / when the settings file was lost.</param>
    /// <param name="startWithWindows">Initial state of the Start with Windows box.</param>
    /// <param name="activeHotkey">The shortcut this running app already holds (so it isn't reported as taken).</param>
    public SettingsForm(LatchSettings? current, PathGuard guard, bool startWithWindows, Hotkey? activeHotkey = null)
    {
        _current = current;
        _guard = guard;
        _activeHotkey = activeHotkey;
        _isSetup = current is null || !current.IsConfigured;
        var hasCode = current?.HasCode == true;
        var defaults = current ?? new LatchSettings();
        _folders = defaults.FolderPaths.ToList();

        Ui.ApplyDialogDefaults(this);
        Text = _isSetup ? "FolderLatch setup" : $"{defaults.DisplayName} settings";
        Icon = LatchIcons.For(LatchState.Locked);
        ShowInTaskbar = true;

        _folderList = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Size = new Size(380, 130),
        };
        _folderList.Columns.Add("Folder", 290);
        _folderList.Columns.Add("State", 80);
        _folderList.SelectedIndexChanged += (_, _) => _removeButton!.Enabled = _folderList.SelectedItems.Count > 0;

        var add = Ui.Button("&Add…", (_, _) => AddFolder());
        _removeButton = Ui.Button("&Remove", (_, _) => RemoveSelected());
        _removeButton.Enabled = false;
        var folderButtons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            Margin = new Padding(0),
        };
        folderButtons.Controls.AddRange([add, _removeButton]);

        var folderRow = Ui.ButtonRow(_folderList, folderButtons);
        folderRow.Margin = new Padding(0);

        _codeBox = new TextBox { Width = 200, UseSystemPasswordChar = true };
        _confirmBox = new TextBox { Width = 200, UseSystemPasswordChar = true };
        _nameBox = new TextBox { Width = 200, Text = defaults.DisplayName, MaxLength = 60 };
        _autoLock = new NumericUpDown
        {
            Minimum = 0,
            Maximum = LatchSettings.MaxAutoLockMinutes,
            Value = Math.Clamp(defaults.AutoLockMinutes, 0, LatchSettings.MaxAutoLockMinutes),
            Width = 80,
        };
        _lockOnWindowsLock = Check("Lock all folders when Windows is locked (Win+L)", defaults.LockOnWindowsLock);
        _lockOnStart = Check("Lock all folders when FolderLatch starts", defaults.LockOnStart);
        _hotkey = Check("Lock-all shortcut (works in any app):", defaults.HotkeyEnabled);
        _hotkeyBox = new HotkeyBox { Value = defaults.GetLockHotkey(), Enabled = defaults.HotkeyEnabled };
        _hotkey.CheckedChanged += (_, _) => _hotkeyBox.Enabled = _hotkey.Checked;
        _startWithWindows = Check("Start with Windows (in the tray)", startWithWindows);

        var grid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        AddRow(grid, "&Folders:", folderRow);
        AddHint(grid, $"Up to {FolderList.MaxFolders} folders. Removing a locked folder unlocks it first.");
        AddRow(grid, hasCode ? "&New code:" : "Unlock &code:", _codeBox);
        AddRow(grid, "Con&firm code:", _confirmBox);
        AddHint(grid,
            (hasCode ? "Leave both empty to keep the current code. " : string.Empty) +
            $"One code for all folders, at least {UnlockCode.MinimumLength} characters. Don't reuse your Windows PIN.");
        AddRow(grid, "Tray &name:", _nameBox);
        AddRow(grid, "Auto-loc&k after:", Ui.ButtonRow(_autoLock, new Label
        {
            Text = "minutes unlocked (0 = off)",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 6, 3, 3),
        }));

        var options = Ui.Column();
        options.Controls.Add(_lockOnWindowsLock);
        options.Controls.Add(_lockOnStart);
        var hotkeyRow = Ui.ButtonRow(_hotkey, _hotkeyBox);
        hotkeyRow.Margin = new Padding(0);
        _hotkey.Anchor = AnchorStyles.Left;
        options.Controls.Add(hotkeyRow);
        options.Controls.Add(Ui.Label(
            "Click the box and press the keys you want: Ctrl, Alt and/or Shift with a letter, digit or F1–F24.",
            color: SystemColors.GrayText));
        options.Controls.Add(_startWithWindows);

        var ok = Ui.Button("OK", (_, _) => TryAccept());
        var cancel = Ui.Button("Cancel");
        cancel.DialogResult = DialogResult.Cancel;

        var layout = Ui.Column();
        if (_isSetup)
        {
            layout.Controls.Add(Ui.Label(
                "Add the folder to latch and choose an unlock code (you can add more folders later in Settings). " +
                "Locked, a folder is hidden and blocked for casual browsing. FolderLatch does not encrypt " +
                "anything; see docs/RECOVERY.md to undo a lock without the app."));
        }

        layout.Controls.Add(grid);
        layout.Controls.Add(options);
        layout.Controls.Add(Ui.RightAlignedButtonRow(ok, cancel));
        Controls.Add(layout);

        AcceptButton = ok;
        CancelButton = cancel;
        RefreshList();
    }

    /// <summary>The new settings after OK (code already hashed). May have no folders: see <see cref="RemovesEverything"/>.</summary>
    public LatchSettings? Result { get; private set; }

    /// <summary>Folders from the old list that were removed; the caller unlocks them.</summary>
    public IReadOnlyList<string> RemovedFolders => _removed;

    /// <summary>True when the user removed every folder: the caller unlocks them and forgets all settings.</summary>
    public bool RemovesEverything => Result is not null && Result.Folders.Count == 0;

    public bool StartWithWindows => _startWithWindows.Checked;

    private static CheckBox Check(string text, bool value) =>
        new() { Text = text, Checked = value, AutoSize = true, Margin = new Padding(3, 2, 3, 2) };

    private static void AddRow(TableLayoutPanel grid, string label, Control control)
    {
        grid.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(3, 6, 6, 3),
        });
        control.Anchor = AnchorStyles.Left;
        grid.Controls.Add(control);
    }

    private static void AddHint(TableLayoutPanel grid, string text)
    {
        grid.Controls.Add(new Label { AutoSize = true });
        grid.Controls.Add(Ui.Label(text, color: SystemColors.GrayText));
    }

    private bool WasInOriginalList(string path) =>
        _current?.FolderPaths.Any(p => FolderList.IsSamePath(p, path)) == true;

    private void RefreshList()
    {
        _folderList.BeginUpdate();
        _folderList.Items.Clear();
        foreach (var path in _folders)
        {
            var state = SafeState(path, missingIsLocked: false) switch
            {
                LatchState.Locked => "Locked",
                LatchState.Unlocked => "Unlocked",
                _ => "Not found",
            };
            _folderList.Items.Add(new ListViewItem([path, state]) { Tag = path });
        }

        _folderList.EndUpdate();
        _removeButton.Enabled = false;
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
        RefreshList();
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

        // A folder this app already managed (removed and re-added in this dialog) is fine; any other latched
        // folder is refused, so deleting the settings file can't be used to set a new code.
        if (!WasInOriginalList(folder) && SafeState(folder, missingIsLocked: true) == LatchState.Locked)
        {
            return "This folder is already latched, and FolderLatch can't take over a latched folder " +
                   "without its settings. Unlock it manually first (see docs/RECOVERY.md).";
        }

        return null;
    }

    private void RemoveSelected()
    {
        if (_folderList.SelectedItems.Count == 0 || _folderList.SelectedItems[0].Tag is not string path)
        {
            return;
        }

        var name = new FolderEntry(path).Name;
        var state = SafeState(path, missingIsLocked: false);
        var message = !WasInOriginalList(path)
            ? $"Remove “{name}” from the list?"
            : state switch
            {
                LatchState.Locked =>
                    $"“{name}” is locked. When you click OK in Settings, it will be unlocked and removed from " +
                    "FolderLatch, so it becomes a normal folder again.\n\nRemove it?",
                LatchState.Missing =>
                    $"“{name}” wasn't found (is the drive connected?). It will be removed from FolderLatch without " +
                    "being unlocked. If it comes back still locked, unlock it manually (see docs/RECOVERY.md)." +
                    "\n\nRemove it?",
                _ => $"Remove “{name}” from FolderLatch? The folder itself isn't changed.",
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

        RefreshList();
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
                "You removed every folder. When you continue, FolderLatch unlocks them, forgets all its " +
                "settings (including your code), turns off Start with Windows and closes.\n\nContinue?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (confirm != DialogResult.Yes)
            {
                return;
            }
        }

        var result = _current?.Clone() ?? new LatchSettings();
        result.Folders = _folders.Select(p => new FolderEntry(p)).ToList();
        result.FolderPath = null;
        result.SchemaVersion = LatchSettings.CurrentSchemaVersion;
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

    /// <param name="missingIsLocked">
    /// True when adopting a folder: an unreadable ACL counts as latched so it is never adopted by accident.
    /// </param>
    private static LatchState SafeState(string path, bool missingIsLocked)
    {
        try
        {
            return Latch.GetState(path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return missingIsLocked ? LatchState.Locked : LatchState.Missing;
        }
    }
}
