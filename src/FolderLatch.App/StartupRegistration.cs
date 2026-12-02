using Microsoft.Win32;

namespace FolderLatch.App;

/// <summary>"Start with Windows" via HKCU\Software\Microsoft\Windows\CurrentVersion\Run\FolderLatch.</summary>
internal static class StartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "FolderLatch";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
    }

    /// <summary>Adds or removes the Run value. Writes only when it differs from what is there.</summary>
    public static void Set(bool enabled, string exePath)
    {
        var command = $"\"{exePath}\" --tray";
        using (var read = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false))
        {
            var current = read?.GetValue(ValueName) as string;
            if (enabled ? string.Equals(current, command, StringComparison.Ordinal) : current is null)
            {
                return;
            }
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (enabled)
        {
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }
        else if (key.GetValue(ValueName) is not null)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
