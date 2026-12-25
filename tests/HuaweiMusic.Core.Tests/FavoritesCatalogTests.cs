using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

public sealed class FavoritesCatalogTests
{
    private static (FavoritesCatalog<TestTrack> Catalog, List<int> Calls) Fixture(int count)
    {
        var all = Enumerable.Range(0, count).Select(index => new TestTrack(index.ToString(), $"Song {index}")).ToArray();
        var calls = new List<int>();
        var catalog = new FavoritesCatalog<TestTrack>(
            (start, limit) =>
            {
                calls.Add(start);
                var tracks = all.Skip(start).Take(limit).ToArray();
                return Task.FromResult(new FavoritesPageRaw<TestTrack>(
                    tracks,
                    tracks.Select(track => track.Id).ToArray(),
                    start + limit,
                    tracks.Length == limit));
            },
            track => track.Id);
        return (catalog, calls);
    }

    [Fact]
    public async Task TotalIsCountedInTwentySharedRequests()
    {
        var (catalog, calls) = Fixture(965);

        var first = await catalog.PageAsync();
        Assert.Equal(50, first.Tracks.Count);
        Assert.False(first.Total.HasValue);
        Assert.Equal(965, (await catalog.SummaryAsync()).Total);
        Assert.Equal(20, calls.Count);
        Assert.Equal(Enumerable.Range(0, 20).Select(index => index * 50), calls);
        Assert.Equal(965, (await catalog.PageAsync(50)).Total);
        Assert.Equal(15, (await catalog.PageAsync(950)).Tracks.Count);
        Assert.Equal(20, calls.Count);
    }

    [Fact]
    public async Task ConcurrentUiAndTotalRequestsShareInFlightPage()
    {
        var gate = new TaskCompletionSource();
        var calls = 0;
        var catalog = new FavoritesCatalog<TestTrack>(
            async (_, _) =>
            {
                calls++;
                await gate.Task;
                return new FavoritesPageRaw<TestTrack>(new[] { new TestTrack("a", "Song a") }, null, 50, false);
            },
            track => track.Id);

        var counting = catalog.SummaryAsync();
        var first = catalog.PageAsync();
        gate.SetResult();

        Assert.Equal(1, (await counting).Total);
        var firstView = await first;
        Assert.Single(firstView.Tracks);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NetworkFailureNeverPublishesPartialTotalAndRetryResumesCachedPages()
    {
        var fail = true;
        var calls = new List<int>();
        var catalog = new FavoritesCatalog<TestTrack>(
            async (start, _) =>
            {
                calls.Add(start);
                if (start != 0 && fail)
                {
                    throw new InvalidOperationException("offline");
                }

                await Task.Yield();
                return new FavoritesPageRaw<TestTrack>(
                    new[] { new TestTrack(start.ToString(), $"Song {start}") },
                    null,
                    start + 50,
                    start == 0);
            },
            track => track.Id);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.SummaryAsync());
        Assert.Contains("offline", failure.Message);
        Assert.False((await catalog.PageAsync()).Total.HasValue);

        fail = false;
        Assert.Equal(2, (await catalog.SummaryAsync()).Total);
        Assert.Equal(new[] { 0, 50, 50 }, calls);
    }

    [Fact]
    public async Task RefreshInvalidatesOldCountAndPendingResults()
    {
        var gate = new TaskCompletionSource();
        var first = true;
        var catalog = new FavoritesCatalog<TestTrack>(
            async (_, _) =>
            {
                if (first)
                {
                    first = false;
                    await gate.Task;
                    return new FavoritesPageRaw<TestTrack>(new[] { new TestTrack("old", "Song old") }, null, 50, false);
                }

                await Task.Yield();
                return new FavoritesPageRaw<TestTrack>(new[] { new TestTrack("new", "Song new") }, null, 50, false);
            },
            track => track.Id);

        var old = catalog.SummaryAsync();
        catalog.Invalidate();
        Assert.Equal(1, (await catalog.SummaryAsync()).Total);
        gate.SetResult();

        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => old);
        Assert.Contains("刷新", stale.Message);
        Assert.Equal("new", (await catalog.PageAsync()).Tracks.Single().Id);
    }

    [Fact]
    public async Task FullFinalPageRequiresTerminalEmptyPageAndRepeatedPagesFailCounting()
    {
        var (catalog, calls) = Fixture(100);
        Assert.Equal(100, (await catalog.SummaryAsync()).Total);
        Assert.Equal(new[] { 0, 50, 100 }, calls);

        var repeating = new FavoritesCatalog<TestTrack>(
            async (start, _) =>
            {
                await Task.Yield();
                return new FavoritesPageRaw<TestTrack>(new[] { new TestTrack("a", "Song a") }, null, start + 50, true);
            },
            track => track.Id);
        var noProgress = await Assert.ThrowsAsync<InvalidOperationException>(() => repeating.SummaryAsync());
        Assert.Contains("没有进展", noProgress.Message);
        Assert.False((await repeating.PageAsync()).Total.HasValue);
    }

    [Fact]
    public async Task EmptyLibrariesCountAsZeroAndMalformedRowsStillCountByRawIds()
    {
        var (empty, _) = Fixture(0);
        Assert.Equal(0, (await empty.SummaryAsync()).Total);

        var malformed = new FavoritesCatalog<TestTrack>(
            async (_, _) =>
            {
                await Task.Yield();
                return new FavoritesPageRaw<TestTrack>(
                    Array.Empty<TestTrack>(),
                    new[] { "missing-title" },
                    50,
                    false);
            },
            track => track.Id);
        Assert.Equal(1, (await malformed.SummaryAsync()).Total);
    }

    [Fact]
    public async Task ServerLimitIsReportedAsUnconfirmedTotal()
    {
        var (atLimit, _) = Fixture(FavoritesCatalog<TestTrack>.ServerLimit);
        var atLimitSummary = await atLimit.SummaryAsync();
        Assert.Equal(FavoritesCatalog<TestTrack>.ServerLimit, atLimitSummary.Total);
        Assert.True(atLimitSummary.Truncated);

        var (belowLimit, _) = Fixture(FavoritesCatalog<TestTrack>.ServerLimit - 1);
        var belowLimitSummary = await belowLimit.SummaryAsync();
        Assert.Equal(FavoritesCatalog<TestTrack>.ServerLimit - 1, belowLimitSummary.Total);
        Assert.False(belowLimitSummary.Truncated);
    }
}
