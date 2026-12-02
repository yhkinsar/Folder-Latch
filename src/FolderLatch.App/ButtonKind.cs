namespace FolderLatch.App;

/// <summary>Look of a <see cref="ModernButton"/>.</summary>
internal enum ButtonKind
{
    /// <summary>Accent fill. At most one per window.</summary>
    Primary,

    /// <summary>Neutral fill with a hairline border (default).</summary>
    Secondary,

    /// <summary>No fill until hovered; for icon buttons and low-emphasis actions.</summary>
    Subtle,
}
