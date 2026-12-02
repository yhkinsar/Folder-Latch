using System.Drawing.Drawing2D;

namespace FolderLatch.App;

/// <summary>A rounded card that stacks its children top to bottom.</summary>
internal sealed class CardPanel : FlowLayoutPanel
{
    public CardPanel(int padding = 16)
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw
                 | ControlStyles.UserPaint, true);
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Theme.Current.Card;
        Padding = new Padding(padding);
        Margin = new Padding(0, 0, 0, 12);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Draw.BackgroundOf(this));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        var radius = LogicalToDeviceUnits(8);
        Draw.FillRounded(g, Theme.Current.Card, rect, radius);
        Draw.StrokeRounded(g, Theme.Current.Border, rect, radius);
    }
}
