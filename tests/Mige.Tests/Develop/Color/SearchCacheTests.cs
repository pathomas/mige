using Mige.Codecs.Dng.Develop.Color;

namespace Mige.Tests.Develop.Color;

public sealed class SearchCacheTests
{
    // The first search waits (up to a second) for a second one to start, which with a search per caller it would.
    [Fact]
    public async Task Concurrent_callers_share_a_search_whose_result_is_not_kept()
    {
        var cache = new SearchCache<string?>();
        int searches = 0;
        using var second = new ManualResetEventSlim();
        string? Search()
        {
            if (Interlocked.Increment(ref searches) > 1) second.Set();
            else second.Wait(TimeSpan.FromSeconds(1));
            return null;
        }

        using var start = new Barrier(4);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() =>
        {
            start.SignalAndWait();
            Assert.Null(cache.Get("key", Search, keep: found => found is not null));
        }, TaskCreationOptions.LongRunning)));
        Assert.Equal(1, searches);

        Assert.Equal("found", cache.Get("key", () => "found", keep: found => found is not null));
        Assert.Equal("found", cache.Get("key", () => "again", keep: found => found is not null));
    }

    [Fact]
    public void Every_result_is_kept_without_a_condition()
    {
        var cache = new SearchCache<string?>();
        Assert.Null(cache.Get("key", () => null));
        Assert.Null(cache.Get("key", () => "found"));
    }
}
