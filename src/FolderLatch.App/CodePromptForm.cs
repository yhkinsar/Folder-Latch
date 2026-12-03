using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>Asks for the unlock code, checks it, and applies the wrong-code delay.</summary>
internal sealed class CodePromptForm : Form
{
    private readonly Func<string, bool> _verify;
    private readonly AttemptLimiter _limiter;
    private readonly TextBox _codeBox;
    private readonly Label _message;
    private readonly Button _okButton;
    private readonly System.Windows.Forms.Timer _countdown;

    public CodePromptForm(string title, string prompt, Func<string, bool> verify, AttemptLimiter limiter,
        string acceptText = "Unlock")
    {
        const int width = 300; // 96-DPI units
        _verify = verify;
        _limiter = limiter;

        Ui.ApplyWindow(this);
        Text = title;
        Icon = LatchIcons.For(LatchState.Locked);
        ShowInTaskbar = true;
        TopMost = true;

        _codeBox = Ui.TextBox(width, password: true);
        _codeBox.Margin = new Padding(0, 10, 0, 6);
        _codeBox.AccessibleName = "Unlock code";

        _message = Ui.Caption(string.Empty, width);
        _message.ForeColor = Theme.Current.Danger;
        _message.MinimumSize = new Size(width, 0);

        _okButton = new ModernButton(acceptText, ButtonKind.Primary) { MinimumSize = new Size(96, 0), Margin = new Padding(0) };
        _okButton.Click += (_, _) => TryAccept();
        var cancel = new ModernButton("Cancel") { MinimumSize = new Size(96, 0), DialogResult = DialogResult.Cancel };

        var buttons = Ui.Row(cancel, _okButton);
        buttons.Margin = new Padding(width - 96 - 96 - 8, 10, 0, 0);

        var layout = Ui.Column();
        layout.Controls.Add(Ui.Heading(prompt, width));
        layout.Controls.Add(Ui.Caption("This is your FolderLatch code, not your Windows PIN.", width));
        layout.Controls.Add(_codeBox);
        layout.Controls.Add(_message);
        layout.Controls.Add(buttons);
        Ui.SetContent(this, layout);

        AcceptButton = _okButton;
        CancelButton = cancel;

        // Runs only while a wrong-code delay is active (UpdateBlockedState starts and stops it): no wake-ups otherwise.
        _countdown = new System.Windows.Forms.Timer { Interval = 500 };
        _countdown.Tick += (_, _) => UpdateBlockedState();
        UpdateBlockedState();

        Shown += (_, _) => { Activate(); _codeBox.Focus(); };
    }

    private void TryAccept()
    {
        if (!_limiter.CanAttempt)
        {
            UpdateBlockedState();
            return;
        }

        bool ok;
        UseWaitCursor = true;
        try
        {
            ok = _verify(_codeBox.Text);
        }
        finally
        {
            UseWaitCursor = false;
        }

        if (ok)
        {
            _limiter.Reset();
            DialogResult = DialogResult.OK;
            Close();
            return;
        }

        var delay = _limiter.RegisterFailure();
        _codeBox.Clear();
        _codeBox.Focus();
        _message.Text = delay > TimeSpan.Zero
            ? $"Wrong code. Too many wrong codes: wait {Seconds(delay)} s before trying again."
            : "Wrong code.";
        UpdateBlockedState();
    }

    private void UpdateBlockedState()
    {
        var remaining = _limiter.RemainingDelay;
        var blocked = remaining > TimeSpan.Zero;
        if (_countdown.Enabled != blocked)
        {
            _countdown.Enabled = blocked;
        }

        _okButton.Enabled = !blocked;
        _codeBox.Enabled = !blocked;
        if (blocked)
        {
            _message.Text = $"Too many wrong codes. Try again in {Seconds(remaining)} s.";
        }
        else if (_message.Text.StartsWith("Too many", StringComparison.Ordinal))
        {
            _message.Text = string.Empty;
            _codeBox.Focus();
        }
    }

    private static int Seconds(TimeSpan t) => (int)Math.Ceiling(t.TotalSeconds);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _countdown.Dispose();
        }

        base.Dispose(disposing);
    }
}
