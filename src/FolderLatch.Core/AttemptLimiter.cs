namespace FolderLatch.Core;

/// <summary>
/// Wrong-code delay: 3 free attempts, then 30 s, 60 s, 120 s, 240 s, 300 s (cap).
/// In memory only; restarting the app resets it. Measured on the monotonic clock (<see cref="TimeProvider.GetTimestamp"/>),
/// so changing the Windows clock doesn't end it.
/// </summary>
public sealed class AttemptLimiter
{
    public const int FreeAttempts = 3;
    public static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(300);

    private readonly TimeProvider _time;
    private long _blockedAt;
    private TimeSpan _delay = TimeSpan.Zero;

    public AttemptLimiter(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>Wrong codes since the last success.</summary>
    public int Failures { get; private set; }

    /// <summary>How long the user must wait before the next attempt (zero when allowed now).</summary>
    public TimeSpan RemainingDelay
    {
        get
        {
            var remaining = _delay - _time.GetElapsedTime(_blockedAt);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    public bool CanAttempt => RemainingDelay == TimeSpan.Zero;

    /// <summary>Records a wrong code and returns the delay that now applies.</summary>
    public TimeSpan RegisterFailure()
    {
        Failures++;
        var delay = DelayAfter(Failures);
        _blockedAt = _time.GetTimestamp();
        _delay = delay;
        return delay;
    }

    /// <summary>Call after a correct code.</summary>
    public void Reset()
    {
        Failures = 0;
        _delay = TimeSpan.Zero;
    }

    /// <summary>Delay that applies after the given number of consecutive failures.</summary>
    public static TimeSpan DelayAfter(int failures)
    {
        if (failures < FreeAttempts)
        {
            return TimeSpan.Zero;
        }

        var doublings = Math.Min(failures - FreeAttempts, 10);
        var seconds = FirstDelay.TotalSeconds * (1 << doublings);
        return seconds >= MaxDelay.TotalSeconds ? MaxDelay : TimeSpan.FromSeconds(seconds);
    }
}
