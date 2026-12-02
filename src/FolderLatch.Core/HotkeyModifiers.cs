namespace FolderLatch.Core;

/// <summary>Modifier keys of a <see cref="Hotkey"/>. Values match the Win32 MOD_* flags of RegisterHotKey.</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Win = 0x8,
}
