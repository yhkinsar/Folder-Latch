using System.Drawing.Drawing2D;
using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>Big padlock badge with the overall state and one line of explanation, centred. Drawn in one piece.</summary>
internal sealed class StatusHeader : Control
{
    private const TextFormatFlags CenterFlags =
        TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

    private LatchState _state = LatchState.Locked;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;

    public StatusHeader()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw, true);
        Margin = new Padding(0);
        TabStop = false;
    }

    public void SetContent(LatchState state, string title, string subtitle)
    {
        if (state == _state && title == _title && subtitle == _subtitle)
        {
            return;
        }

        _state = state;
        _title = title;
        _subtitle = subtitle;
        AccessibleName = $"{title}. {subtitle}";
        UpdateHeight();
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateHeight();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateHeight();
    }

    private int BadgeSize => LogicalToDeviceUnits(72);

    private int Gap => LogicalToDeviceUnits(12);

    private void UpdateHeight()
    {
        if (Width <= 0)
        {
            return;
        }

        var titleHeight = Theme.Title.Height;
        var subtitleHeight = string.IsNullOrEmpty(_subtitle)
            ? 0
            : TextRenderer.MeasureText(_subtitle, Theme.Caption, new Size(Width, int.MaxValue), CenterFlags).Height + Gap / 2;
        var height = BadgeSize + Gap + titleHeight + (Gap / 3) + subtitleHeight;
        if (Height != height)
        {
            Height = height;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var p = Theme.Current;
        g.Clear(Draw.BackgroundOf(this));
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var (tint, fore, glyph) = _state switch
        {
            LatchState.Locked => (p.LockedTint, p.Accent, Glyphs.Lock),
            LatchState.Unlocked => (p.UnlockedTint, p.Warning, Glyphs.Unlock),
            LatchState.Missing => (p.MissingTint, p.TextSecondary, Glyphs.Warning),
            _ => (p.MissingTint, p.Danger, Glyphs.Warning), // needs attention
        };

        var badge = new Rectangle((Width - BadgeSize) / 2, 0, BadgeSize, BadgeSize);
        using (var brush = new SolidBrush(tint))
        {
            g.FillEllipse(brush, badge);
        }

        TextRenderer.DrawText(g, glyph, Theme.Icon(22f), badge, fore,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        var y = badge.Bottom + Gap;
        TextRenderer.DrawText(g, _title, Theme.Title, new Rectangle(0, y, Width, Theme.Title.Height), p.Text, CenterFlags);
        y += Theme.Title.Height + (Gap / 3);

        if (!string.IsNullOrEmpty(_subtitle))
        {
            TextRenderer.DrawText(g, _subtitle, Theme.Caption, new Rectangle(0, y, Width, Height - y), p.TextSecondary, CenterFlags);
        }
    }
}
