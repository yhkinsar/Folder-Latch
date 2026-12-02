namespace FolderLatch.Core;

/// <summary>
/// A global keyboard shortcut such as "Ctrl+Alt+L". Supported keys: A–Z, 0–9 and F1–F24, with at least one of
/// Ctrl, Alt or Win (Shift alone would block normal typing). Stored in settings as text.
/// </summary>
public sealed record Hotkey(HotkeyModifiers Modifiers, int VirtualKey)
{
    /// <summary>The default lock shortcut, Ctrl+Alt+L.</summary>
    public static readonly Hotkey DefaultLock = new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 'L');

    private const int VkF1 = 0x70;
    private const int VkF24 = 0x87;

    /// <summary>True if the key is supported and at least one of Ctrl, Alt or Win is held.</summary>
    public bool IsValid =>
        IsSupportedKey(VirtualKey)
        && (Modifiers & (HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Win)) != 0
        && (Modifiers & ~(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win)) == 0;

    public static bool IsSupportedKey(int virtualKey) =>
        virtualKey is >= 'A' and <= 'Z' or >= '0' and <= '9' or >= VkF1 and <= VkF24;

    /// <summary>Parses text like "Ctrl+Alt+L" (case-insensitive). Returns null if it isn't a valid shortcut.</summary>
    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        var modifiers = HotkeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            var flag = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => HotkeyModifiers.Control,
                "ALT" => HotkeyModifiers.Alt,
                "SHIFT" => HotkeyModifiers.Shift,
                "WIN" or "WINDOWS" => HotkeyModifiers.Win,
                _ => HotkeyModifiers.None,
            };

            if (flag == HotkeyModifiers.None || modifiers.HasFlag(flag))
            {
                return null;
            }

            modifiers |= flag;
        }

        var key = ParseKey(parts[^1]);
        if (key is null)
        {
            return null;
        }

        var hotkey = new Hotkey(modifiers, key.Value);
        return hotkey.IsValid ? hotkey : null;
    }

    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            parts.Add("Win");
        }

        parts.Add(KeyName(VirtualKey));
        return string.Join('+', parts);
    }

    private static int? ParseKey(string name)
    {
        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            return c is >= 'A' and <= 'Z' or >= '0' and <= '9' ? c : null;
        }

        if (name.Length is 2 or 3 && (name[0] is 'F' or 'f') && int.TryParse(name.AsSpan(1), out var n) && n is >= 1 and <= 24)
        {
            return VkF1 + n - 1;
        }

        return null;
    }

    private static string KeyName(int vk) =>
        vk is >= VkF1 and <= VkF24 ? $"F{vk - VkF1 + 1}" : ((char)vk).ToString();
}
