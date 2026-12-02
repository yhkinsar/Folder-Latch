using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// Setup (first run) and Settings. Validates the folder with <see cref="PathGuard"/> and refuses to adopt a
/// folder that is already latched, or to switch away from a folder that is still locked.
/// </summary>
internal sealed class SettingsForm : Form
{
    private readonly LatchSettings? _current;
    private readonly PathGuard _guard;
    private readonly TextBox _folderBox;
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
    /// <param name="activeHotkey">The shortcut this running app already holds (so it isn't reported as taken).</param>
    public SettingsForm(LatchSettings? current, PathGuard guard, bool startWithWindows, Hotkey? activeHotkey = null)
    {
        _current = current;
        _guard = guard;
        _activeHotkey = activeHotkey;
        var isSetup = current is null || !current.IsConfigured;
        var hasCode = current?.HasCode == true;

        Ui.ApplyDialogDefaults(this);
        Text = isSetup ? "FolderLatch setup" : $"{current!.DisplayName} settings";
        Icon = LatchIcons.For(LatchState.Locked);
        ShowInTaskbar = true;

        var defaults = current ?? new LatchSettings();

        _folderBox = new TextBox { Width = 320, Text = defaults.FolderPath ?? string.Empty };
        var browse = Ui.Button("&Browse…", (_, _) => BrowseFolder());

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
        _lockOnWindowsLock = Check("Lock when Windows is locked (Win+L)", defaults.LockOnWindowsLock);
        _lockOnStart = Check("Lock when FolderLatch starts", defaults.LockOnStart);
        _hotkey = Check("Lock shortcut (works in any app):", defaults.HotkeyEnabled);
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

        AddRow(grid, "&Folder:", Ui.ButtonRow(_folderBox, browse));
        AddRow(grid, hasCode ? "&New code:" : "Unlock &code:", _codeBox);
        AddRow(grid, "Con&firm code:", _confirmBox);
        var codeHint = Ui.Label(
            (hasCode ? "Leave both empty to keep the current code. " : string.Empty) +
            $"At least {UnlockCode.MinimumLength} characters. Don't reuse your Windows PIN.",
            color: SystemColors.GrayText);
        grid.Controls.Add(new Label { AutoSize = true });
        grid.Controls.Add(codeHint);
        AddRow(grid, "Tray &name:", _nameBox);
        AddRow(grid, "&Auto-lock after:", Ui.ButtonRow(_autoLock, new Label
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
        if (isSetup)
        {
            layout.Controls.Add(Ui.Label(
                "Choose the folder to latch and an unlock code. Locked, the folder is hidden and blocked " +
                "for casual browsing. FolderLatch does not encrypt anything; see docs/RECOVERY.md to undo a " +
                "lock without the app."));
        }

        layout.Controls.Add(grid);
        layout.Controls.Add(options);
        layout.Controls.Add(Ui.RightAlignedButtonRow(ok, cancel));
        Controls.Add(layout);

        AcceptButton = ok;
        CancelButton = cancel;
    }

    /// <summary>The new settings after OK (code already hashed).</summary>
    public LatchSettings? Result { get; private set; }

    public bool StartWithWindows => _startWithWindows.Checked;

    private static CheckBox Check(string text, bool value) =>
        new() { Text = text, Checked = value, AutoSize = true, Margin = new Padding(3, 2, 3, 2) };

    private static void AddRow(TableLayoutPanel grid, string label, Control control)
    {
        grid.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 6, 6, 3),
        });
        control.Anchor = AnchorStyles.Left;
        grid.Controls.Add(control);
    }

    private void BrowseFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose the folder to latch",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (Directory.Exists(_folderBox.Text))
        {
            dialog.InitialDirectory = _folderBox.Text;
        }

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _folderBox.Text = dialog.SelectedPath;
        }
    }

    private void TryAccept()
    {
        var error = Validate(out var folder);
        if (error is not null)
        {
            Ui.ShowError(this, error);
            return;
        }

        var result = _current?.Clone() ?? new LatchSettings();
        result.FolderPath = folder;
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

    private string? Validate(out string folder)
    {
        folder = string.Empty;
        var input = _folderBox.Text.Trim().Trim('"');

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

        var currentFolder = _current?.IsConfigured == true ? _current.FolderPath : null;
        var switching = currentFolder is null
            || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentFolder)), folder,
                StringComparison.OrdinalIgnoreCase);

        if (switching)
        {
            if (currentFolder is not null && SafeState(currentFolder) == LatchState.Locked)
            {
                return "The current folder is locked. Unlock it before switching to another folder.";
            }

            if (SafeState(folder) == LatchState.Locked)
            {
                return "This folder is already latched, and FolderLatch can't take over a latched folder " +
                       "without its settings. Unlock it manually first (see docs/RECOVERY.md).";
            }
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

    private static LatchState SafeState(string path)
    {
        try
        {
            return Latch.GetState(path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Can't read the ACL: treat as latched so it is never adopted by accident.
            return LatchState.Locked;
        }
    }
}
