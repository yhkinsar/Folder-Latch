using System.Runtime.InteropServices;
using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>Padlock icons per state (artwork in <see cref="PadlockArt"/>), cached for the app's lifetime.</summary>
internal static partial class LatchIcons
{
    private static readonly Dictionary<(LatchState, int), Icon> Cache = [];

    public static Icon For(LatchState state, int size = 32)
    {
        if (!Cache.TryGetValue((state, size), out var icon))
        {
            icon = Create(state, size);
            Cache[(state, size)] = icon;
        }

        return icon;
    }

    public static Icon ForTray(LatchState state) => For(state, SystemInformation.SmallIconSize.Width);

    private static Icon Create(LatchState state, int size)
    {
        var color = state switch
        {
            LatchState.Locked => PadlockArt.LockedColor,
            LatchState.Unlocked => PadlockArt.UnlockedColor,
            LatchState.Missing => PadlockArt.MissingColor,
            _ => PadlockArt.AttentionColor, // needs attention: after the code only (the tray never gets it)
        };

        using var bmp = PadlockArt.Render(size, color, open: state == LatchState.Unlocked);
        var handle = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr hIcon);
}
