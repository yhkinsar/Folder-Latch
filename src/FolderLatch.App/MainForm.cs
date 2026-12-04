using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// Status window. Until the unlock code is entered it shows only the overall state (padlock badge), never folder
/// names, paths or counts. After the code it shows "Your folders" with Open / Lock / Unlock on each row.
/// Closing only hides it (and the list).
/// </summary>
internal sealed class MainForm : Form
{
    private const int ContentWidth = 360; // 96-DPI units

    private readonly StatusHeader _header;
    private readonly ModernButton _unlockButton;
    private readonly ModernButton _recoverButton;
    private readonly ModernButton _lockAllButton;
    private readonly CardPanel _listCard;
    private readonly FlowLayoutPanel _rowsPanel;
    private readonly Label _shortcutGlyph;
    private readonly Label _shortcutLabel;
    private readonly Dictionary<string, (FolderRowView Row, ModernButton Open, ModernButton Lock, ModernButton Unlock)> _rows =
        new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<FolderRow>? _pendingRows;
    private bool _scaled;

    // What the window shows now (after OnLoad): UpdateView with the same content does nothing (no re-layout, no repaint).
    private (string Title, LatchState Overall, string Detail, string Shortcut, bool Problem, bool Recover, bool CanLockAll)? _shown;
    private IReadOnlyList<FolderRow>? _shownRows;

    public MainForm()
    {
        Ui.ApplyWindow(this);
        MinimizeBox = true;
        ShowInTaskbar = true;

        _header = new StatusHeader { Width = ContentWidth, Margin = new Padding(0, 4, 0, 18) };

        _unlockButton = new ModernButton("&Unlock…", ButtonKind.Primary, Glyphs.Unlock)
        {
            MinimumSize = new Size(ContentWidth, 0),
            Margin = new Padding(0, 0, 0, 8),
        };
        _unlockButton.Click += (_, _) => UnlockRequested?.Invoke(this, EventArgs.Empty);

        // Only while a folder's storage can't be opened on this Windows account (e.g. after a reinstall). Asks for the code.
        _recoverButton = new ModernButton("&Recover folders…", ButtonKind.Secondary, Glyphs.Warning)
        {
            MinimumSize = new Size(ContentWidth, 0),
            Margin = new Padding(0, 0, 0, 8),
            Visible = false,
        };
        _recoverButton.Click += (_, _) => RecoverRequested?.Invoke(this, EventArgs.Empty);

        _lockAllButton = new ModernButton("Lock &all", ButtonKind.Secondary, Glyphs.Lock)
        {
            MinimumSize = new Size((ContentWidth - 8) / 2, 0),
        };
        _lockAllButton.Click += (_, _) => LockAllRequested?.Invoke(this, EventArgs.Empty);

        var settingsButton = new ModernButton("&Settings", ButtonKind.Secondary, Glyphs.Settings)
        {
            MinimumSize = new Size((ContentWidth - 8) / 2, 0),
            Margin = new Padding(0),
        };
        settingsButton.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);

        _listCard = new CardPanel(padding: 12) { Visible = false, Margin = new Padding(0, 0, 0, 12) };
        var listTitle = Ui.Heading("Your folders");
        listTitle.Margin = new Padding(4, 2, 0, 4);
        _rowsPanel = Ui.Column();
        var hide = new ModernButton("&Hide list", ButtonKind.Subtle, Glyphs.Hide) { Margin = new Padding(0, 6, 0, 0) };
        hide.Click += (_, _) => HideListRequested?.Invoke(this, EventArgs.Empty);
        _listCard.Controls.AddRange([listTitle, _rowsPanel, hide]);

        _shortcutGlyph = Ui.GlyphLabel(Glyphs.Keyboard, 10f, Theme.Current.TextSecondary);
        _shortcutLabel = Ui.Caption(string.Empty, ContentWidth - 24);
        var shortcutRow = Ui.Row(_shortcutGlyph, _shortcutLabel);
        shortcutRow.Margin = new Padding(0, 14, 0, 4);

        var note = Ui.Caption("FolderLatch hides folders and blocks casual access. It doesn't encrypt anything.", ContentWidth);
        note.ForeColor = Theme.Current.TextMuted;

        var layout = Ui.Column();
        layout.Controls.AddRange([_header, _listCard, _recoverButton, _unlockButton, Ui.Row(_lockAllButton, settingsButton), shortcutRow, note]);
        Ui.SetContent(this, layout);
    }

    /// <summary>"Unlock…": ask for the code (then the list is shown).</summary>
    public event EventHandler? UnlockRequested;

    public event EventHandler? LockAllRequested;

    public event EventHandler? SettingsRequested;

    /// <summary>"Recover folders…": ask for the code, then find the folders again (see <see cref="FolderRecovery"/>).</summary>
    public event EventHandler? RecoverRequested;

    public event EventHandler? HideListRequested;

    public event EventHandler<string>? UnlockFolderRequested;

    public event EventHandler<string>? LockFolderRequested;

    public event EventHandler<string>? OpenFolderRequested;

    /// <summary>Set before exiting so FormClosing really closes instead of hiding.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    /// <param name="overall">
    /// Before the code only Unlocked (any unlocked), Locked or Missing (<see cref="WorkerView.PublicOverall"/>); after the
    /// code (list shown) the real state, which can be "needs attention" (Conflict, NotAdopted, NeedsRecovery).
    /// </param>
    /// <param name="folders">The folder list, or null to keep it hidden (code not entered).</param>
    /// <param name="offerRecover">Show "Recover folders…" (after the code only: some folder's storage can't be opened on this account).</param>
    /// <param name="canLockAll">Enable Lock all (<see cref="WorkerView.PublicCanLockAll"/> before the code, <see cref="WorkerView.CanLockAll"/> after).</param>
    public void UpdateView(string title, LatchState overall, string detail, IReadOnlyList<FolderRow>? folders,
        string shortcutText, bool shortcutProblem, bool offerRecover, bool canLockAll)
    {
        var content = (title, overall, detail, shortcutText, shortcutProblem, offerRecover, canLockAll);
        if (_scaled && _shown == content && SameRows(_shownRows, folders))
        {
            return; // nothing visible changed (e.g. a re-read that found the same states, or the row timer within a minute)
        }

        if (_scaled)
        {
            _shown = content;
            _shownRows = folders;
        }

        Text = title;
        Icon = LatchIcons.For(overall);

        var stateTitle = overall switch
        {
            LatchState.Locked => "Locked",
            LatchState.Unlocked => "Unlocked",
            LatchState.Missing => "Folders not found",
            _ => "Needs attention",
        };
        _header.SetContent(overall, stateTitle, detail);

        var revealed = folders is not null;
        SuspendLayout();
        _header.Visible = !revealed;
        _unlockButton.Visible = !revealed;
        _listCard.Visible = revealed;
        _recoverButton.Visible = offerRecover;
        _lockAllButton.Enabled = canLockAll; // after the code also "needs attention" and a folder that needs a repair

        if (revealed)
        {
            if (_scaled)
            {
                FillRows(folders!);
            }
            else
            {
                _pendingRows = folders; // built after DPI scaling in OnLoad
            }
        }
        else
        {
            _pendingRows = null;
            ClearRows();
        }

        _shortcutLabel.Text = shortcutText;
        _shortcutLabel.ForeColor = shortcutProblem ? Theme.Current.Danger : Theme.Current.TextSecondary;
        _shortcutGlyph.ForeColor = _shortcutLabel.ForeColor;
        _shortcutGlyph.Text = shortcutProblem ? Glyphs.Warning : Glyphs.Keyboard;
        ResumeLayout(true);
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

    private static bool SameRows(IReadOnlyList<FolderRow>? a, IReadOnlyList<FolderRow>? b) =>
        a is null || b is null ? a is null && b is null : a.SequenceEqual(b);

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _scaled = true;
        if (_pendingRows is not null)
        {
            FillRows(_pendingRows);
            _pendingRows = null;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // The X button (UserClosing) and a plain WM_CLOSE, e.g. Task Manager's "End task" (TaskManagerClosing), only
        // hide the window. Closing it for real would leave the tray app without a status window. Sign-out and
        // shutdown must never be cancelled here, or Windows would report that FolderLatch blocks it.
        if (!AllowClose && e.CloseReason is CloseReason.UserClosing or CloseReason.TaskManagerClosing or CloseReason.None)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnFormClosing(e);
    }

    private void ClearRows()
    {
        foreach (var (row, _, _, _) in _rows.Values)
        {
            row.Dispose();
        }

        _rows.Clear();
        _rowsPanel.Controls.Clear();
    }

    private void FillRows(IReadOnlyList<FolderRow> rows)
    {
        var samePaths = rows.Count == _rows.Count && rows.All(r => _rows.ContainsKey(r.Path));
        if (!samePaths)
        {
            ClearRows();
            var width = _header.Width - _listCard.Padding.Horizontal; // card content width at the current scaling
            foreach (var r in rows)
            {
                var path = r.Path;
                var view = new FolderRowView(path) { ShowSeparator = _rows.Count > 0 };
                var open = SmallButton(string.Empty, ButtonKind.Secondary, Glyphs.FolderOpen, "Open in File Explorer", () => OpenFolderRequested?.Invoke(this, path));
                var lockB = SmallButton(string.Empty, ButtonKind.Secondary, Glyphs.Lock, "Lock this folder", () => LockFolderRequested?.Invoke(this, path));
                var unlock = SmallButton("Unlock", ButtonKind.Secondary, null, null, () => UnlockFolderRequested?.Invoke(this, path));
                view.AddAction(open);
                view.AddAction(lockB);
                view.AddAction(unlock);
                view.SetRowWidth(width);
                _rows[path] = (view, open, lockB, unlock);
                _rowsPanel.Controls.Add(view);
            }
        }

        foreach (var r in rows)
        {
            var (view, open, lockB, unlock) = _rows[r.Path];
            view.SetContent(r.Name, r.Status, r.State, r.Warning);
            open.Visible = r.CanOpen;
            lockB.Visible = r.CanLock;
            unlock.Visible = r.CanUnlock;
            open.Enabled = lockB.Enabled = unlock.Enabled = r.Enabled;
        }
    }

    private static ModernButton SmallButton(string text, ButtonKind kind, string? glyph, string? tip, Action onClick)
    {
        var button = new ModernButton(text, kind, glyph, tip) { Font = Theme.Caption };
        button.Click += (_, _) => onClick();
        return button;
    }
}
