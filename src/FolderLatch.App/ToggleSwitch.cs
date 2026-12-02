using System.Drawing.Drawing2D;

namespace FolderLatch.App;

/// <summary>Windows 11 style on/off switch with its label on the right. Keeps all CheckBox behaviour.</summary>
internal sealed class ToggleSwitch : CheckBox
{
    private const TextFormatFlags TextFlags =
        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;

    private bool _hover;

    public ToggleSwitch(string text, bool value)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw, true);
        Text = text;
        Checked = value;
        Font = Theme.Body;
        ForeColor = Theme.Current.Text;
        AutoSize = true;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 4, 0, 4);
    }

    private int TrackWidth => LogicalToDeviceUnits(40);

    private int TrackHeight => LogicalToDeviceUnits(20);

    private (string Text, Font Font, int Dpi, Size Min) _measuredFor;
    private Size _measured;

    /// <summary>Cached like <see cref="ModernButton.GetPreferredSize"/>: re-measured only when text, font or DPI change.</summary>
    public override Size GetPreferredSize(Size proposedSize)
    {
        var key = (Text, Font, DeviceDpi, MinimumSize);
        if (key != _measuredFor)
        {
            _measured = Measure();
            _measuredFor = key;
        }

        return _measured;
    }

    private Size Measure()
    {
        var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFlags);
        return new Size(
            Math.Max(MinimumSize.Width, TrackWidth + LogicalToDeviceUnits(12) + text.Width + 2),
            Math.Max(MinimumSize.Height, Math.Max(TrackHeight, text.Height) + LogicalToDeviceUnits(8)));
    }

    protected override void OnMouseEnter(EventArgs eventargs)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(eventargs);
    }

    protected override void OnMouseLeave(EventArgs eventargs)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(eventargs);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        var p = Theme.Current;
        g.Clear(Draw.BackgroundOf(this));
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var top = (Height - TrackHeight) / 2f;
        var track = new RectangleF(1, top, TrackWidth - 2, TrackHeight - 1);
        var radius = track.Height / 2f;
        var knobSize = track.Height - LogicalToDeviceUnits(Checked ? 8 : 10);
        var knobY = track.Y + ((track.Height - knobSize) / 2f);
        var inset = (track.Height - knobSize) / 2f;

        if (Checked)
        {
            Draw.FillRounded(g, !Enabled ? p.TextMuted : _hover ? p.AccentHover : p.Accent, track, radius);
            using var knob = new SolidBrush(p.OnAccent);
            g.FillEllipse(knob, track.Right - inset - knobSize, knobY, knobSize, knobSize);
        }
        else
        {
            if (_hover && Enabled)
            {
                Draw.FillRounded(g, p.ControlHover, track, radius);
            }

            var outline = Enabled ? p.TextSecondary : p.TextMuted;
            Draw.StrokeRounded(g, outline, track, radius);
            using var knob = new SolidBrush(outline);
            g.FillEllipse(knob, track.X + inset, knobY, knobSize, knobSize);
        }

        if (Focused && ShowFocusCues)
        {
            Draw.StrokeRounded(g, p.Text, RectangleF.Inflate(track, 2.5f, 2.5f), radius + 2.5f, 1.5f);
        }

        var textLeft = TrackWidth + LogicalToDeviceUnits(12);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(textLeft, 0, Width - textLeft, Height),
            Enabled ? p.Text : p.TextMuted, TextFlags);
    }
}
