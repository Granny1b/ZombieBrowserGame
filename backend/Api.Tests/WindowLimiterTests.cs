using Game.Api.Http;
using Game.Api.Tests.Persistence;

namespace Game.Api.Tests;

/// <summary>The counter behind every rate limit. No database.</summary>
public sealed class WindowLimiterTests
{
    private readonly TestClock _clock = new();

    [Fact]
    public void TheWait_IsWhatIsLeftOfTheWindow()
    {
        var limiter = new WindowLimiter(2, TimeSpan.FromHours(1), _clock);
        Assert.Null(limiter.Take("a"));
        _clock.Advance(600);
        Assert.Null(limiter.Take("a"));
        _clock.Advance(600);
        Assert.Equal(TimeSpan.FromMinutes(40), limiter.Take("a"));
        Assert.Equal(TimeSpan.FromMinutes(40), limiter.Peek("a"));
        Assert.Null(limiter.Take("b")); // each for itself

        _clock.Advance(2400);
        Assert.Null(limiter.Take("a"));
        Assert.Null(limiter.Take("a"));
        Assert.Equal(TimeSpan.FromHours(1), limiter.Take("a"));
    }

    [Fact]
    public void Looking_CountsNothing()
    {
        var limiter = new WindowLimiter(1, TimeSpan.FromHours(1), _clock);
        for (var i = 0; i < 5; i++)
        {
            Assert.Null(limiter.Peek("a"));
        }

        Assert.Null(limiter.Take("a"));
        Assert.NotNull(limiter.Peek("a"));
    }

    [Fact]
    public void AClockThatWasSetBack_MakesNobodyWaitLonger()
    {
        var limiter = new WindowLimiter(1, TimeSpan.FromMinutes(1), _clock);
        Assert.Null(limiter.Take("a"));
        _clock.Advance(-3600);
        Assert.Null(limiter.Take("a"));
    }

    [Fact]
    public async Task ManyAtOnce_GetNoMoreThanTheLimit()
    {
        var limiter = new WindowLimiter(100, TimeSpan.FromHours(1), _clock);
        var let = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++)
            {
                if (limiter.Take("a") is null)
                {
                    Interlocked.Increment(ref let);
                }
            }
        }, TestContext.Current.CancellationToken)));
        Assert.Equal(100, let);
    }
}
