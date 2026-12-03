using System; // explicit: tools/New-AppIcon.ps1 compiles this file without the project's implicit usings
using System.Drawing;
using System.Drawing.Drawing2D;

namespace FolderLatch.App;

/// <summary>
/// The FolderLatch padlock, drawn with plain System.Drawing (no WinForms) so that both the app (tray and window
/// icons) and tools/New-AppIcon.ps1 (the exe's .ico) use exactly the same artwork.
/// </summary>
public static class PadlockArt
{
    public static readonly Color LockedColor = Color.FromArgb(0x00, 0x5F, 0xB8);
    public static readonly Color UnlockedColor = Color.FromArgb(0xD9, 0x8A, 0x10);
    public static readonly Color MissingColor = Color.FromArgb(0x8A, 0x8A, 0x8A);
    public static readonly Color AttentionColor = Color.FromArgb(0xC4, 0x2B, 0x1C);

    /// <summary>Draws the padlock on a transparent square bitmap. The caller disposes it.</summary>
    public static Bitmap Render(int size, Color color, bool open)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float s = size;
        var stroke = Math.Max(1.6f, s * 0.115f);
        var body = new RectangleF(s * 0.16f, s * 0.43f, s * 0.68f, s * 0.53f);

        // Shackle: an arch whose legs go down into the body. Open = lifted, left leg free.
        var archWidth = s * 0.42f;
        var arch = new RectangleF((s - archWidth) / 2f, s * 0.07f, archWidth, archWidth);
        if (open)
        {
            arch.Offset(0, -s * 0.04f);
        }

        using (var pen = new Pen(color, stroke) { StartCap = LineCap.Flat, EndCap = LineCap.Flat })
        {
            var mid = arch.Y + (arch.Height / 2f);
            g.DrawArc(pen, arch, 180, 180);
            g.DrawLine(pen, arch.Right, mid - 0.5f, arch.Right, body.Y + 1);
            var leftEnd = open ? body.Y - (s * 0.13f) : body.Y + 1;
            g.DrawLine(pen, arch.X, mid - 0.5f, arch.X, leftEnd);
        }

        using (var path = Rounded(body, s * 0.11f))
        using (var brush = new SolidBrush(color))
        {
            g.FillPath(brush, path);
        }

        // Keyhole.
        if (size >= 20)
        {
            using var hole = new SolidBrush(Color.FromArgb(235, Color.White));
            var r = s * 0.065f;
            var cx = s / 2f;
            var cy = body.Y + (body.Height * 0.42f);
            g.FillEllipse(hole, cx - r, cy - r, r * 2, r * 2);
            g.FillRectangle(hole, cx - (r * 0.45f), cy, r * 0.9f, body.Height * 0.28f);
        }
        else
        {
            using var hole = new SolidBrush(Color.FromArgb(235, Color.White));
            var d = Math.Max(2f, s * 0.16f);
            g.FillEllipse(hole, (s - d) / 2f, body.Y + ((body.Height - d) / 2f), d, d);
        }

        return bmp;
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
