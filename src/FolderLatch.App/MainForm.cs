using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// Status window. Until the unlock code is entered it shows only the overall state, never folder names or paths.
/// After the code, it shows the folder list with Unlock / Lock / Open. Closing only hides it (and the list).
/// </summary>
internal sealed class MainForm : Form
{
    private readonly Label _stateLabel;
    private readonly Label _detailLabel;
    private readonly Label _shortcutLabel;
    private readonly Button _unlockButton;
    private readonly Button _lockAllButton;
    private readonly ListView _list;
    private readonly FlowLayoutPanel _listButtons;
    private readonly Button _unlockSelected;
    private readonly Button _lockSelected;
    private readonly Button _openSelected;
    private IReadOnlyList<FolderRow> _rows = [];

    public MainForm()
    {
        Ui.ApplyDialogDefaults(this);
        MinimizeBox = true;
        ShowInTaskbar = true;

        _stateLabel = Ui.Label(string.Empty, bold: true, sizeDelta: 5);
        _detailLabel = Ui.Label(string.Empty, color: SystemColors.GrayText);

        _list = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Size = new Size(440, 150),
            Visible = false,
        };
        _list.Columns.Add("Folder", 130);
        _list.Columns.Add("State", 80);
        _list.Columns.Add("Location", 220);
        _list.SelectedIndexChanged += (_, _) => UpdateListButtons();
        _list.DoubleClick += (_, _) => OnSelected(OpenFolderRequested);

        _unlockSelected = Ui.Button("&Unlock", (_, _) => OnSelected(UnlockFolderRequested));
        _lockSelected = Ui.Button("&Lock", (_, _) => OnSelected(LockFolderRequested));
        _openSelected = Ui.Button("&Open", (_, _) => OnSelected(OpenFolderRequested));
        var hide = Ui.Button("&Hide list", (_, _) => HideListRequested?.Invoke(this, EventArgs.Empty));
        _listButtons = Ui.ButtonRow(_unlockSelected, _lockSelected, _openSelected, hide);
        _listButtons.Visible = false;

        _unlockButton = Ui.Button("&Unlock…", (_, _) => UnlockRequested?.Invoke(this, EventArgs.Empty));
        _lockAllButton = Ui.Button("Lock &all", (_, _) => LockAllRequested?.Invoke(this, EventArgs.Empty));
        var settingsButton = Ui.Button("&Settings…", (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty));

        _shortcutLabel = Ui.Label(string.Empty);
        _shortcutLabel.Margin = new Padding(3, 12, 3, 0);

        var note = Ui.Label(
            "FolderLatch hides folders and blocks casual access. It does not encrypt anything.",
            color: SystemColors.GrayText);
        note.Margin = new Padding(3, 6, 3, 0);

        var layout = Ui.Column();
        layout.Controls.Add(_stateLabel);
        layout.Controls.Add(_detailLabel);
        layout.Controls.Add(_list);
        layout.Controls.Add(_listButtons);
        layout.Controls.Add(Ui.ButtonRow(_unlockButton, _lockAllButton, settingsButton));
        layout.Controls.Add(_shortcutLabel);
        layout.Controls.Add(note);
        Controls.Add(layout);
    }

    /// <summary>"Unlock…": ask for the code (then the list is shown).</summary>
    public event EventHandler? UnlockRequested;

    public event EventHandler? LockAllRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? HideListRequested;

    public event EventHandler<string>? UnlockFolderRequested;

    public event EventHandler<string>? LockFolderRequested;

    public event EventHandler<string>? OpenFolderRequested;

    /// <summary>Set before exiting so FormClosing really closes instead of hiding.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    /// <param name="overall">Locked (all present folders locked), Unlocked (any unlocked) or Missing (none found).</param>
    /// <param name="folders">The folder list, or null to keep it hidden (code not entered).</param>
    public void UpdateView(string title, LatchState overall, string detail, IReadOnlyList<FolderRow>? folders,
        string shortcutText, bool shortcutProblem)
    {
        Text = title;
        Icon = LatchIcons.For(overall);
        _stateLabel.Text = overall switch
        {
            LatchState.Locked => "Locked",
            LatchState.Unlocked => "Unlocked",
            _ => "Folders not found",
        };
        _stateLabel.ForeColor = overall switch
        {
            LatchState.Locked => Color.FromArgb(0x1F, 0x6F, 0xD1),
            LatchState.Unlocked => Color.FromArgb(0xB0, 0x60, 0x00),
            _ => SystemColors.GrayText,
        };
        _detailLabel.Text = detail;
        _detailLabel.Visible = !string.IsNullOrEmpty(detail);

        var revealed = folders is not null;
        _list.Visible = revealed;
        _listButtons.Visible = revealed;
        _unlockButton.Visible = !revealed;
        _lockAllButton.Enabled = overall == LatchState.Unlocked;
        if (revealed)
        {
            FillList(folders!);
        }
        else
        {
            _rows = [];
            _list.Items.Clear();
        }

        _shortcutLabel.Text = shortcutText;
        _shortcutLabel.ForeColor = shortcutProblem ? Color.Firebrick : SystemColors.GrayText;
    }

    public void ShowAndActivate()
    {
        if (!Visible)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        BringToFront();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnFormClosing(e);
    }

    private void FillList(IReadOnlyList<FolderRow> rows)
    {
        var selected = SelectedPath();
        _rows = rows;

        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var row in rows)
        {
            var state = row.State switch
            {
                LatchState.Locked => "Locked",
                LatchState.Unlocked => string.IsNullOrEmpty(row.AutoLock) ? "Unlocked" : $"Unlocked ({row.AutoLock})",
                _ => "Not found",
            };
            var item = new ListViewItem([row.Name, state, Path.GetDirectoryName(row.Path) ?? row.Path]) { Tag = row.Path };
            _list.Items.Add(item);
            if (selected is not null && FolderList.IsSamePath(selected, row.Path))
            {
                item.Selected = true;
            }
        }

        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0)
        {
            var firstLocked = _list.Items.Cast<ListViewItem>()
                .FirstOrDefault(i => rows[i.Index].State == LatchState.Locked) ?? _list.Items[0];
            firstLocked.Selected = true;
        }

        _list.EndUpdate();
        UpdateListButtons();
    }

    private string? SelectedPath() =>
        _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as string : null;

    private void UpdateListButtons()
    {
        var index = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Index : -1;
        var state = index >= 0 && index < _rows.Count ? _rows[index].State : LatchState.Missing;
        _unlockSelected.Enabled = state == LatchState.Locked;
        _lockSelected.Enabled = state == LatchState.Unlocked;
        _openSelected.Enabled = state == LatchState.Unlocked;
    }

    private void OnSelected(EventHandler<string>? handler)
    {
        if (SelectedPath() is { } path)
        {
            handler?.Invoke(this, path);
        }
    }
}
