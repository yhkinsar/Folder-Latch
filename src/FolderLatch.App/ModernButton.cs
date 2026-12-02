using System.Drawing.Drawing2D;

namespace FolderLatch.App;

/// <summary>Rounded, theme-aware button with an optional icon glyph. Keeps all normal Button behaviour.</summary>
internal sealed class ModernButton : Button
{
    private const TextFormatFlags TextFlags =
        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

    private bool _hover;
    private bool _pressed;

    public ModernButton(string text, ButtonKind kind = ButtonKind.Secondary, string? glyph = null, string? toolTip = null)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw, true);
        Text = text;
        Kind = kind;
        Glyph = glyph;
        Font = kind == ButtonKind.Primary ? Theme.BodyStrong : Theme.Body;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0, 0, 8, 0);
        UseMnemonic = true;
        AccessibleName = string.IsNullOrEmpty(text) ? toolTip : text.Replace("&", string.Empty, StringComparison.Ordinal);

        if (toolTip is not null)
        {
            var tip = new ToolTip();
            tip.SetToolTip(this, toolTip);
            Disposed += (_, _) => tip.Dispose();
        }
    }

    public ButtonKind Kind { get; }

    public string? Glyph { get; }

    private (string Text, Font Font, int Dpi, Size Min) _measuredFor;
    private Size _measured;

    /// <summary>
    /// Content size, clamped to MinimumSize (layout panels use this, not the control's Size). Cached: layout asks
    /// many times while a window rescales, and measuring text with GDI each time made monitor switches lag.
    /// </summary>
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
        var height = Math.Max(LogicalToDeviceUnits(32), Font.Height + LogicalToDeviceUnits(14));
        var label = DisplayText;
        Size size;
        if (label.Length == 0)
        {
            size = new Size(height, height); // icon-only: square
        }
        else
        {
            var textWidth = TextRenderer.MeasureText(label, Font, Size.Empty, TextFlags).Width;
            var glyphWidth = Glyph is null ? 0 : GlyphFont.Height + LogicalToDeviceUnits(6);
            size = new Size(textWidth + glyphWidth + LogicalToDeviceUnits(28), height);
        }

        return new Size(Math.Max(size.Width, MinimumSize.Width), Math.Max(size.Height, MinimumSize.Height));
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }

        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        var p = Theme.Current;
        g.Clear(Draw.BackgroundOf(this));
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        var radius = LogicalToDeviceUnits(5);

        Color fill;
        Color fore;
        Color? border = null;
        switch (Kind)
        {
            case ButtonKind.Primary:
                fill = _pressed ? p.AccentPressed : _hover ? p.AccentHover : p.Accent;
                fore = p.OnAccent;
                break;
            case ButtonKind.Subtle:
                fill = _pressed ? p.ControlPressed : _hover ? p.ControlHover : Draw.BackgroundOf(this);
                fore = p.Text;
                break;
            default:
                fill = _pressed ? p.ControlPressed : _hover ? p.ControlHover : p.Control;
                fore = p.Text;
                border = p.Border;
                break;
        }

        if (!Enabled)
        {
            fill = Kind == ButtonKind.Subtle ? Draw.BackgroundOf(this) : Draw.Blend(fill, Draw.BackgroundOf(this), 0.55f);
            fore = p.TextMuted;
            if (Kind == ButtonKind.Primary)
            {
                fill = p.Control;
                border = p.Border;
            }
        }

        Draw.FillRounded(g, fill, rect, radius);
        if (border is { } b)
        {
            Draw.StrokeRounded(g, b, rect, radius);
        }

        if (Focused && ShowFocusCues)
        {
            var ring = RectangleF.Inflate(rect, -2f, -2f);
            Draw.StrokeRounded(g, p.Text, ring, Math.Max(1, radius - 2), 1.5f);
        }

        var label = DisplayText;
        var glyphSize = Glyph is null ? Size.Empty : TextRenderer.MeasureText(Glyph, GlyphFont, Size.Empty, TextFlags);
        var textSize = label.Length == 0 ? Size.Empty : TextRenderer.MeasureText(label, Font, Size.Empty, TextFlags);
        var gap = Glyph is not null && label.Length > 0 ? LogicalToDeviceUnits(6) : 0;
        var x = (Width - (glyphSize.Width + gap + textSize.Width)) / 2;

        if (Glyph is not null)
        {
            TextRenderer.DrawText(g, Glyph, GlyphFont, new Rectangle(x, 0, glyphSize.Width, Height), fore, TextFlags);
            x += glyphSize.Width + gap;
        }

        if (label.Length > 0)
        {
            var flags = TextFlags & ~TextFormatFlags.NoPrefix;
            if (!ShowKeyboardCues)
            {
                flags |= TextFormatFlags.HidePrefix;
            }

            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, textSize.Width + 2, Height), fore, flags);
        }
    }

    private Font GlyphFont => Theme.Icon(Font.SizeInPoints);

    private string DisplayText => Text.Replace("&&", "\u0001", StringComparison.Ordinal)
        .Replace("&", string.Empty, StringComparison.Ordinal).Replace('\u0001', '&');
}
