using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// One folder line: coloured folder icon, name, a one-line status (cut with "…") and action buttons on the right.
/// Used in the status window (after the code) and in Settings. Rows are created after their window was DPI-scaled,
/// so all sizes here are device pixels (LogicalToDeviceUnits), never logical units. Laid out by hand so the text
/// always gets exactly the width the visible buttons leave.
/// </summary>
internal sealed class FolderRowView : Panel
{
    private readonly Label _icon;
    private readonly Label _name;
    private readonly Label _status;
    private readonly FlowLayoutPanel _actions;

    public FolderRowView(string path)
    {
        Path = path;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        Margin = new Padding(0);
        BackColor = Theme.Current.Card;

        _icon = new Label { AutoSize = true, Font = Theme.Icon(15f), Text = Glyphs.Folder, UseMnemonic = false };
        _name = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            Font = Theme.BodyStrong,
            ForeColor = Theme.Current.Text,
            UseMnemonic = false,
        };
        _status = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            Font = Theme.Caption,
            ForeColor = Theme.Current.TextSecondary,
            UseMnemonic = false,
        };
        _actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        Controls.AddRange([_icon, _name, _status, _actions]);
    }

    public string Path { get; }

    /// <summary>Draw a hairline above this row (all rows but the first).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ShowSeparator { get; set; }

    private int PadY => LogicalToDeviceUnits(10);

    /// <summary>Width of the whole row (device pixels). The height follows from the fonts.</summary>
    public void SetRowWidth(int width)
    {
        var textHeight = Theme.BodyStrong.Height + LogicalToDeviceUnits(2) + Theme.Caption.Height;
        var height = (PadY * 2) + Math.Max(textHeight, _actions.GetPreferredSize(Size.Empty).Height);
        Size = new Size(width, height);
        MinimumSize = MaximumSize = Size;
        PerformLayout();
    }

    public void SetContent(string name, string status, LatchState state, bool statusIsWarning = false)
    {
        var p = Theme.Current;
        _name.Text = name;
        _name.ForeColor = state == LatchState.Missing ? p.TextSecondary : p.Text;
        _status.Text = status;
        _status.ForeColor = statusIsWarning ? p.Danger : p.TextSecondary;
        _icon.Text = state == LatchState.Unlocked ? Glyphs.FolderOpen : Glyphs.Folder;
        _icon.ForeColor = state switch
        {
            LatchState.Locked => p.Accent,
            LatchState.Unlocked => p.Warning,
            LatchState.Missing => p.TextMuted,
            _ => p.Danger, // needs attention
        };
        AccessibleName = $"{name}, {status}";
        PerformLayout();
    }

    public void AddAction(Control button)
    {
        button.Margin = new Padding(LogicalToDeviceUnits(6), 0, 0, 0);
        button.VisibleChanged += (_, _) => PerformLayout();
        _actions.Controls.Add(button);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (Width <= 0)
        {
            return;
        }

        var left = LogicalToDeviceUnits(6);
        var icon = _icon.PreferredSize;
        _icon.Bounds = new Rectangle(left, (Height - icon.Height) / 2, icon.Width, icon.Height);

        var actions = _actions.GetPreferredSize(Size.Empty);
        _actions.Bounds = new Rectangle(Width - actions.Width, (Height - actions.Height) / 2, actions.Width, actions.Height);

        var textLeft = _icon.Right + LogicalToDeviceUnits(12);
        var textWidth = Math.Max(LogicalToDeviceUnits(40), _actions.Left - LogicalToDeviceUnits(10) - textLeft);
        var nameHeight = Theme.BodyStrong.Height;
        var statusHeight = Theme.Caption.Height;
        var top = (Height - (nameHeight + LogicalToDeviceUnits(2) + statusHeight)) / 2;
        _name.Bounds = new Rectangle(textLeft, top, textWidth, nameHeight);
        _status.Bounds = new Rectangle(textLeft, _name.Bottom + LogicalToDeviceUnits(2), textWidth, statusHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (ShowSeparator)
        {
            using var pen = new Pen(Theme.Current.Border);
            e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }
    }
}
