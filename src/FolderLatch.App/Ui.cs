namespace FolderLatch.App;

/// <summary>Small helpers for building forms in code (no designer files).</summary>
internal static class Ui
{
    public const int WrapWidth = 440;

    /// <summary>Applies the shared look: system font, DPI scaling, auto-size to content.</summary>
    public static void ApplyDialogDefaults(Form form)
    {
        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.Font = SystemFonts.MessageBoxFont ?? Control.DefaultFont;
        form.AutoSize = true;
        form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MaximizeBox = false;
        form.MinimizeBox = false;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.Padding = new Padding(12);
    }

    public static TableLayoutPanel Column()
    {
        var panel = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return panel;
    }

    public static Label Label(string text, bool bold = false, float sizeDelta = 0, Color? color = null)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            MaximumSize = new Size(WrapWidth, 0),
            Margin = new Padding(3, 3, 3, 6),
        };

        if (bold || sizeDelta != 0)
        {
            var baseFont = SystemFonts.MessageBoxFont ?? Control.DefaultFont;
            label.Font = new Font(baseFont.FontFamily, baseFont.Size + sizeDelta, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        if (color is not null)
        {
            label.ForeColor = color.Value;
        }

        return label;
    }

    public static Button Button(string text, EventHandler? onClick = null)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(88, 0),
            Padding = new Padding(6, 2, 6, 2),
        };

        if (onClick is not null)
        {
            button.Click += onClick;
        }

        return button;
    }

    public static FlowLayoutPanel ButtonRow(params Control[] buttons)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0, 6, 0, 0),
        };
        row.Controls.AddRange(buttons);
        return row;
    }

    public static FlowLayoutPanel RightAlignedButtonRow(params Control[] buttons)
    {
        var row = ButtonRow(buttons);
        row.Anchor = AnchorStyles.Right;
        return row;
    }

    public static void ShowError(IWin32Window? owner, string message) =>
        MessageBox.Show(owner, message, "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
