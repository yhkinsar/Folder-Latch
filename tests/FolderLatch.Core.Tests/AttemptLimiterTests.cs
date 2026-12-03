namespace FolderLatch.Core.Tests;

public sealed class AttemptLimiterTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 30)]
    [InlineData(4, 60)]
    [InlineData(5, 120)]
    [InlineData(6, 240)]
    [InlineData(7, 300)]
    [InlineData(50, 300)]
    public void DelayAfter_FollowsSchedule(int failures, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), AttemptLimiter.DelayAfter(failures));
    }

    [Fact]
    public void ThreeFreeAttempts_ThenBlocked_UntilDelayPasses()
    {
        var time = new ManualTimeProvider();
        var limiter = new AttemptLimiter(time);

        limiter.RegisterFailure();
        limiter.RegisterFailure();
        Assert.True(limiter.CanAttempt);

        Assert.Equal(TimeSpan.FromSeconds(30), limiter.RegisterFailure());
        Assert.False(limiter.CanAttempt);
        Assert.Equal(TimeSpan.FromSeconds(30), limiter.RemainingDelay);

        time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(limiter.CanAttempt);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(limiter.CanAttempt);

        Assert.Equal(TimeSpan.FromSeconds(60), limiter.RegisterFailure());
        Assert.Equal(4, limiter.Failures);
    }

    [Fact]
    public void Reset_ClearsFailuresAndDelay()
    {
        var limiter = new AttemptLimiter(new ManualTimeProvider());
        for (var i = 0; i < 5; i++)
        {
            limiter.RegisterFailure();
        }

        Assert.False(limiter.CanAttempt);
        limiter.Reset();
        Assert.True(limiter.CanAttempt);
        Assert.Equal(0, limiter.Failures);
    }

    [Fact]
    public void MovingTheWindowsClock_DoesNotEndTheDelay()
    {
        // Independent review L10: the delay was measured on the wall clock, so setting the clock forward ended it.
        var time = new ManualTimeProvider();
        var limiter = new AttemptLimiter(time);
        for (var i = 0; i < 3; i++)
        {
            limiter.RegisterFailure();
        }

        time.SetWallClock(TimeSpan.FromDays(1));
        Assert.False(limiter.CanAttempt);
        Assert.Equal(TimeSpan.FromSeconds(30), limiter.RemainingDelay);
        time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(limiter.CanAttempt);
    }

    /// <summary>Wall clock and monotonic timestamp (ticks) that tests move separately.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        private long _timestamp = 1_000_000;

        public override DateTimeOffset GetUtcNow() => _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _timestamp;

        /// <summary>Time passes: both clocks move.</summary>
        public void Advance(TimeSpan by)
        {
            _now += by;
            _timestamp += by.Ticks;
        }

        /// <summary>Someone changes the Windows clock: only the wall clock moves.</summary>
        public void SetWallClock(TimeSpan by) => _now += by;
    }
}
