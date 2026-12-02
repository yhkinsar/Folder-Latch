using System.Drawing.Drawing2D;

namespace FolderLatch.App;

/// <summary>Drawing helpers for the custom controls.</summary>
internal static class Draw
{
    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 1)
        {
            path.AddRectangle(r);
            return path;
        }

        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics g, Color color, RectangleF r, float radius)
    {
        using var path = RoundedRect(r, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    public static void StrokeRounded(Graphics g, Color color, RectangleF r, float radius, float width = 1f)
    {
        using var path = RoundedRect(r, radius);
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    /// <summary>Background colour behind a control (for anti-aliased rounded corners).</summary>
    public static Color BackgroundOf(Control control) =>
        control.Parent?.BackColor is { A: 255 } c ? c : Theme.Current.Window;

    public static Color WithAlpha(Color c, int alpha) => Color.FromArgb(alpha, c);

    public static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        (int)(a.R + ((b.R - a.R) * t)),
        (int)(a.G + ((b.G - a.G) * t)),
        (int)(a.B + ((b.B - a.B) * t)));
}
