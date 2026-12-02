using System.Media;
using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>Read-only text box that records the shortcut the user presses (e.g. Ctrl+Alt+L).</summary>
internal sealed class HotkeyBox : TextBox
{
    private Hotkey _value = Hotkey.DefaultLock;

    public HotkeyBox()
    {
        ReadOnly = true;
        BackColor = SystemColors.Window;
        Width = 160;
        ShortcutsEnabled = false;
        Text = _value.ToString();
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Hotkey Value
    {
        get => _value;
        set
        {
            _value = value;
            Text = value.ToString();
        }
    }

    /// <summary>Takes every key combination while focused, so Alt combos don't trigger menu mnemonics.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        var modifiers = keyData & Keys.Modifiers;

        if (key is Keys.ControlKey or Keys.Menu or Keys.ShiftKey or Keys.LWin or Keys.RWin)
        {
            return true;
        }

        // Plain Tab / Enter / Esc keep their normal dialog meaning.
        if (modifiers == Keys.None && key is Keys.Tab or Keys.Enter or Keys.Escape)
        {
            return base.ProcessCmdKey(ref msg, keyData);
        }

        var mods = HotkeyModifiers.None;
        if (modifiers.HasFlag(Keys.Control))
        {
            mods |= HotkeyModifiers.Control;
        }

        if (modifiers.HasFlag(Keys.Alt))
        {
            mods |= HotkeyModifiers.Alt;
        }

        if (modifiers.HasFlag(Keys.Shift))
        {
            mods |= HotkeyModifiers.Shift;
        }

        // Keys.A–Z, D0–D9 and F1–F24 have the same values as the Win32 virtual-key codes.
        var candidate = new Hotkey(mods, (int)key);
        if (candidate.IsValid)
        {
            Value = candidate;
        }
        else
        {
            SystemSounds.Beep.Play();
        }

        return true;
    }
}
