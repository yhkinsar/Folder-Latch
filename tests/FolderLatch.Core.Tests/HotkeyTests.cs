namespace FolderLatch.Core.Tests;

public sealed class HotkeyTests
{
    [Fact]
    public void Default_IsCtrlAltL()
    {
        Assert.Equal("Ctrl+Alt+L", Hotkey.DefaultLock.ToString());
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, Hotkey.DefaultLock.Modifiers);
        Assert.Equal(0x4C, Hotkey.DefaultLock.VirtualKey);
        Assert.True(Hotkey.DefaultLock.IsValid);
    }

    [Theory]
    [InlineData("Ctrl+Alt+L", "Ctrl+Alt+L")]
    [InlineData("ctrl + alt + l", "Ctrl+Alt+L")]
    [InlineData("Alt+Ctrl+L", "Ctrl+Alt+L")]
    [InlineData("Control+Shift+K", "Ctrl+Shift+K")]
    [InlineData("Win+Shift+9", "Shift+Win+9")]
    [InlineData("Windows+F12", "Win+F12")]
    [InlineData("Ctrl+Alt+f1", "Ctrl+Alt+F1")]
    [InlineData("Alt+F24", "Alt+F24")]
    public void Parse_AcceptsValidShortcuts_AndNormalizes(string text, string expected)
    {
        var hotkey = Hotkey.Parse(text);
        Assert.NotNull(hotkey);
        Assert.Equal(expected, hotkey.ToString());
        Assert.Equal(hotkey, Hotkey.Parse(hotkey.ToString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("L")]
    [InlineData("Shift+L")]          // Shift alone would block typing
    [InlineData("Ctrl+Alt")]         // no key
    [InlineData("Ctrl+Ctrl+L")]      // duplicate modifier
    [InlineData("Ctrl+Alt+LL")]
    [InlineData("Ctrl+Alt+F25")]
    [InlineData("Ctrl+Alt+F0")]
    [InlineData("Ctrl+Alt+Space")]
    [InlineData("Hyper+L")]
    [InlineData("Ctrl+Alt+L+K")]
    public void Parse_RejectsInvalidShortcuts(string? text)
    {
        Assert.Null(Hotkey.Parse(text));
    }

    [Fact]
    public void Constructed_ValidityRules()
    {
        Assert.True(new Hotkey(HotkeyModifiers.Win, 'L').IsValid);
        Assert.False(new Hotkey(HotkeyModifiers.Shift, 'L').IsValid);
        Assert.False(new Hotkey(HotkeyModifiers.None, 'L').IsValid);
        Assert.False(new Hotkey(HotkeyModifiers.Control, 0x20).IsValid); // Space
        Assert.False(new Hotkey((HotkeyModifiers)0x10 | HotkeyModifiers.Control, 'L').IsValid);
    }

    [Fact]
    public void Settings_DefaultAndFallback()
    {
        Assert.Equal(Hotkey.DefaultLock, new LatchSettings().GetLockHotkey());
        Assert.Equal(Hotkey.DefaultLock, new LatchSettings { LockHotkey = "garbage" }.GetLockHotkey());
        Assert.Equal("Ctrl+Shift+F9", new LatchSettings { LockHotkey = "ctrl+shift+f9" }.GetLockHotkey().ToString());
    }

    [Fact]
    public void Settings_FromV010File_WithoutLockHotkey_UsesDefault()
    {
        var dir = Path.Combine(Path.GetTempPath(), "FolderLatchTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, SettingsStore.FileName);
            File.WriteAllText(path, """{ "FolderPath": "D:\\Private", "HotkeyEnabled": true }""");
            var loaded = new SettingsStore(path).Load();
            Assert.NotNull(loaded);
            Assert.Equal(Hotkey.DefaultLock, loaded.GetLockHotkey());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
