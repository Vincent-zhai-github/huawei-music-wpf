using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

public sealed class FavoritesPaginationTests
{
    [Fact]
    public void FullFirstPageKeepsContinuationMarker()
    {
        var page = new FavoritesPage<TestTrack>(
            new[] { new TestTrack("a", "a"), new TestTrack("b", "b") },
            2,
            true,
            null,
            true);

        var merged = FavoritesPagination.MergeFavoritesPage(Array.Empty<TestTrack>(), page, track => track.Id);

        Assert.Equal(new[] { "a", "b" }, merged.Tracks.Select(track => track.Id));
        Assert.Equal(2, merged.NextStart);
        Assert.True(merged.HasMore);
        Assert.True(merged.Truncated);
    }

    [Fact]
    public void LaterPageAppendsNewTracksAndRemovesDuplicateIds()
    {
        var existing = new[] { new TestTrack("a", "a"), new TestTrack("b", "b") };
        var page = new FavoritesPage<TestTrack>(
            new[] { new TestTrack("b", "b"), new TestTrack("c", "c") },
            4,
            true,
            null);

        var merged = FavoritesPagination.MergeFavoritesPage(existing, page, track => track.Id);

        Assert.Equal(new[] { "a", "b", "c" }, merged.Tracks.Select(track => track.Id));
        Assert.Equal(4, merged.NextStart);
        Assert.True(merged.HasMore);
    }

    [Fact]
    public void PageWithNoNewIdsStopsPaginationEvenIfProviderSaysMoreExists()
    {
        var existing = new[] { new TestTrack("a", "a") };
        var page = new FavoritesPage<TestTrack>(new[] { new TestTrack("a", "a") }, 2, true, null);

        var merged = FavoritesPagination.MergeFavoritesPage(existing, page, track => track.Id);

        Assert.Equal(new[] { "a" }, merged.Tracks.Select(track => track.Id));
        Assert.False(merged.HasMore);
    }
}
