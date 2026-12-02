namespace FolderLatch.App;

/// <summary>Helpers for building themed forms in code (no designer files). Sizes are in 96-DPI units.</summary>
internal static class Ui
{
    /// <summary>Shared window setup: theme colours, Windows 11 frame, DPI scaling, auto-size to content.</summary>
    public static void ApplyWindow(Form form)
    {
        form.AutoScaleDimensions = new SizeF(96F, 96F);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.Font = Theme.Body;
        form.BackColor = Theme.Current.Window;
        form.ForeColor = Theme.Current.Text;
        form.AutoSize = true;
        form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        form.FormBorderStyle = FormBorderStyle.FixedSingle;
        form.MaximizeBox = false;
        form.MinimizeBox = false;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.Padding = new Padding(0);
        WindowChrome.Apply(form);
    }

    /// <summary>
    /// Puts the window's content in place with equal margins on all sides. (A Form's own Padding does not move an
    /// undocked child, so the margin lives on the content panel instead.)
    /// </summary>
    public static void SetContent(Form form, Control content)
    {
        content.Padding = new Padding(20, 16, 20, 16);
        content.Margin = new Padding(0);
        content.Location = Point.Empty;
        form.Controls.Add(content);
    }

    /// <summary>Vertical stack.</summary>
    public static FlowLayoutPanel Column(int bottomMargin = 0) => new()
    {
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Margin = new Padding(0, 0, 0, bottomMargin),
        Padding = new Padding(0),
    };

    /// <summary>Horizontal row.</summary>
    public static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        row.Controls.AddRange(controls);
        return row;
    }

    public static Label Text(string text, int maxWidth = 0) => MakeLabel(text, Theme.Body, Theme.Current.Text, maxWidth);

    public static Label Strong(string text, int maxWidth = 0) => MakeLabel(text, Theme.BodyStrong, Theme.Current.Text, maxWidth);

    public static Label Caption(string text, int maxWidth = 0) =>
        MakeLabel(text, Theme.Caption, Theme.Current.TextSecondary, maxWidth);

    public static Label Heading(string text, int maxWidth = 0)
    {
        var label = MakeLabel(text, Theme.Subtitle, Theme.Current.Text, maxWidth);
        label.Margin = new Padding(0, 0, 0, 8);
        return label;
    }

    /// <summary>Small section title above a card.</summary>
    public static Label Section(string text)
    {
        var label = MakeLabel(text, Theme.BodyStrong, Theme.Current.Text, 0);
        label.Margin = new Padding(2, 4, 0, 6);
        return label;
    }

    /// <summary>An icon glyph as a label.</summary>
    public static Label GlyphLabel(string glyph, float points, Color color) => new()
    {
        Text = glyph,
        Font = Theme.Icon(points),
        ForeColor = color,
        AutoSize = true,
        UseMnemonic = false,
        Margin = new Padding(0, 1, 6, 0),
    };

    public static TextBox TextBox(int width, bool password = false)
    {
        var box = new TextBox
        {
            Width = width,
            UseSystemPasswordChar = password,
            Margin = new Padding(0, 2, 0, 8),
        };
        Style(box);
        return box;
    }

    public static void Style(Control input)
    {
        input.BackColor = Theme.Current.IsDark ? Theme.Current.Control : Color.White;
        input.ForeColor = Theme.Current.Text;
        input.Font = Theme.Body;
        if (input is TextBoxBase tb)
        {
            tb.BorderStyle = BorderStyle.FixedSingle;
        }
        else if (input is UpDownBase ud)
        {
            ud.BorderStyle = BorderStyle.FixedSingle;
        }
    }

    public static void ShowError(IWin32Window? owner, string message) =>
        MessageBox.Show(owner, message, "FolderLatch", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static Label MakeLabel(string text, Font font, Color color, int maxWidth) => new()
    {
        Text = text,
        Font = font,
        ForeColor = color,
        AutoSize = true,
        UseMnemonic = false,
        MaximumSize = new Size(maxWidth, 0),
        Margin = new Padding(0, 0, 0, 4),
    };
}
