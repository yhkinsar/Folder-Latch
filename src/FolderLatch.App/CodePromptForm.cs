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

    public CodePromptForm(string title, string prompt, Func<string, bool> verify, AttemptLimiter limiter)
    {
        _verify = verify;
        _limiter = limiter;

        Ui.ApplyDialogDefaults(this);
        Text = title;
        Icon = LatchIcons.For(LatchState.Locked);
        ShowInTaskbar = true;
        TopMost = true;

        _codeBox = new TextBox
        {
            UseSystemPasswordChar = true,
            Width = 280,
            Margin = new Padding(3, 3, 3, 6),
        };

        _message = Ui.Label(string.Empty, color: Color.Firebrick);
        _okButton = Ui.Button("OK", (_, _) => TryAccept());
        var cancel = Ui.Button("Cancel");
        cancel.DialogResult = DialogResult.Cancel;

        var layout = Ui.Column();
        layout.Controls.Add(Ui.Label(prompt));
        layout.Controls.Add(_codeBox);
        layout.Controls.Add(_message);
        layout.Controls.Add(Ui.RightAlignedButtonRow(_okButton, cancel));
        Controls.Add(layout);

        AcceptButton = _okButton;
        CancelButton = cancel;

        _countdown = new System.Windows.Forms.Timer { Interval = 500 };
        _countdown.Tick += (_, _) => UpdateBlockedState();
        _countdown.Start();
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
