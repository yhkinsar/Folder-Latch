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

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
