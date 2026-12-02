using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>Padlock icons drawn in code (no binary resources), one per state.</summary>
internal static partial class LatchIcons
{
    private static readonly Dictionary<(LatchState, int), Icon> Cache = [];

    public static Icon For(LatchState state, int size = 32)
    {
        if (!Cache.TryGetValue((state, size), out var icon))
        {
            icon = Draw(state, size);
            Cache[(state, size)] = icon;
        }

        return icon;
    }

    public static Icon ForTray(LatchState state) => For(state, SystemInformation.SmallIconSize.Width);

    private static Icon Draw(LatchState state, int size)
    {
        var body = state switch
        {
            LatchState.Locked => Color.FromArgb(0x1F, 0x6F, 0xD1),
            LatchState.Unlocked => Color.FromArgb(0xD9, 0x82, 0x1E),
            _ => Color.FromArgb(0x80, 0x80, 0x80),
        };

        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            float s = size;
            var bodyRect = new RectangleF(s * 0.16f, s * 0.44f, s * 0.68f, s * 0.50f);
            var shackleWidth = Math.Max(1.5f, s * 0.11f);
            var shackleRect = new RectangleF(s * 0.29f, s * 0.08f, s * 0.42f, s * 0.60f);
            if (state == LatchState.Unlocked)
            {
                shackleRect.Offset(s * 0.20f, -s * 0.04f);
            }

            using (var pen = new Pen(Color.FromArgb(0x50, 0x50, 0x50), shackleWidth))
            {
                g.DrawArc(pen, shackleRect, 180, 180);
                var bottom = bodyRect.Top + 1;
                var mid = shackleRect.Top + shackleRect.Height / 2;
                g.DrawLine(pen, shackleRect.Right, mid, shackleRect.Right, bottom);
                if (state != LatchState.Unlocked)
                {
                    g.DrawLine(pen, shackleRect.Left, mid, shackleRect.Left, bottom);
                }
            }

            using (var brush = new SolidBrush(body))
            {
                g.FillRectangle(brush, bodyRect);
            }

            using (var hole = new SolidBrush(Color.White))
            {
                var r = s * 0.07f;
                g.FillEllipse(hole, s * 0.5f - r, bodyRect.Top + bodyRect.Height * 0.35f, r * 2, r * 2);
            }
        }

        var handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);
}
