using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>Status window. Closing it only hides it; the app keeps running in the tray.</summary>
internal sealed class MainForm : Form
{
    private readonly Label _stateLabel;
    private readonly Label _folderLabel;
    private readonly Label _detailLabel;
    private readonly Label _shortcutLabel;
    private readonly Button _unlockButton;
    private readonly Button _lockButton;
    private readonly Button _openButton;

    public MainForm()
    {
        Ui.ApplyDialogDefaults(this);
        MinimizeBox = true;
        ShowInTaskbar = true;

        _stateLabel = Ui.Label(string.Empty, bold: true, sizeDelta: 5);
        _folderLabel = Ui.Label(string.Empty);
        _detailLabel = Ui.Label(string.Empty, color: SystemColors.GrayText);

        _unlockButton = Ui.Button("&Unlock…", (_, _) => UnlockRequested?.Invoke(this, EventArgs.Empty));
        _lockButton = Ui.Button("&Lock now", (_, _) => LockRequested?.Invoke(this, EventArgs.Empty));
        _openButton = Ui.Button("&Open folder", (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty));
        var settingsButton = Ui.Button("&Settings…", (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty));

        _shortcutLabel = Ui.Label(string.Empty);
        _shortcutLabel.Margin = new Padding(3, 12, 3, 0);

        var note = Ui.Label(
            "FolderLatch hides the folder and blocks casual access. It does not encrypt anything.",
            color: SystemColors.GrayText);
        note.Margin = new Padding(3, 6, 3, 0);

        var layout = Ui.Column();
        layout.Controls.Add(_stateLabel);
        layout.Controls.Add(_folderLabel);
        layout.Controls.Add(_detailLabel);
        layout.Controls.Add(Ui.ButtonRow(_unlockButton, _lockButton, _openButton, settingsButton));
        layout.Controls.Add(_shortcutLabel);
        layout.Controls.Add(note);
        Controls.Add(layout);
    }

    public event EventHandler? UnlockRequested;

    public event EventHandler? LockRequested;

    public event EventHandler? OpenRequested;

    public event EventHandler? SettingsRequested;

    /// <summary>Set before exiting so FormClosing really closes instead of hiding.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    /// <param name="shortcutText">Line about the lock shortcut.</param>
    /// <param name="shortcutProblem">True if the shortcut couldn't be registered (shown as a warning).</param>
    public void UpdateView(string title, string? folder, LatchState state, string detail, string shortcutText, bool shortcutProblem)
    {
        _shortcutLabel.Text = shortcutText;
        _shortcutLabel.ForeColor = shortcutProblem ? Color.Firebrick : SystemColors.GrayText;

        Text = title;
        Icon = LatchIcons.For(state);
        _stateLabel.Text = state switch
        {
            LatchState.Locked => "Locked",
            LatchState.Unlocked => "Unlocked",
            _ => "Folder not found",
        };
        _stateLabel.ForeColor = state switch
        {
            LatchState.Locked => Color.FromArgb(0x1F, 0x6F, 0xD1),
            LatchState.Unlocked => Color.FromArgb(0xB0, 0x60, 0x00),
            _ => SystemColors.GrayText,
        };
        _folderLabel.Text = string.IsNullOrEmpty(folder) ? "No folder chosen." : folder;
        _detailLabel.Text = detail;
        _detailLabel.Visible = !string.IsNullOrEmpty(detail);

        _unlockButton.Enabled = state == LatchState.Locked;
        _lockButton.Enabled = state == LatchState.Unlocked;
        _openButton.Enabled = state == LatchState.Unlocked;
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
}
