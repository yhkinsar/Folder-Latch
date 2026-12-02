using System.Drawing.Drawing2D;

namespace FolderLatch.App;

/// <summary>Tray menu in the app's light/dark colours, with rounded hover highlights.</summary>
internal sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
{
    public ThemedMenuRenderer()
        : base(new ThemedColors())
    {
        RoundedEdges = false;
    }

    public static void Apply(ContextMenuStrip menu)
    {
        menu.Renderer = new ThemedMenuRenderer();
        menu.Font = Theme.Body;
        menu.BackColor = Theme.Current.Card;
        menu.ForeColor = Theme.Current.Text;
        menu.ShowImageMargin = false;
        menu.Padding = new Padding(4);
        foreach (ToolStripItem item in menu.Items)
        {
            item.ForeColor = Theme.Current.Text;
            item.Padding = new Padding(8, 5, 8, 5);
        }
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled)
        {
            return;
        }

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2);
        Draw.FillRounded(g, Theme.Current.ControlHover, r, 4);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Current.Text : Theme.Current.TextMuted;
        base.OnRenderItemText(e);
    }

    private sealed class ThemedColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Current.Card;

        public override Color MenuBorder => Theme.Current.Border;

        public override Color MenuItemBorder => Color.Transparent;

        public override Color MenuItemSelected => Theme.Current.ControlHover;

        public override Color SeparatorDark => Theme.Current.Border;

        public override Color SeparatorLight => Theme.Current.Border;

        public override Color ImageMarginGradientBegin => Theme.Current.Card;

        public override Color ImageMarginGradientMiddle => Theme.Current.Card;

        public override Color ImageMarginGradientEnd => Theme.Current.Card;
    }
}
