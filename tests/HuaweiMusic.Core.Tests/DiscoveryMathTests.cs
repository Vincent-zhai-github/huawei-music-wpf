namespace HuaweiMusic.Core.Tests;

public sealed class DiscoveryMathTests
{
    private static Track T(
        string id,
        string? title = null,
        string? artist = null,
        string? artistId = null,
        string? album = null,
        string? cover = null)
    {
        return new Track
        {
            Id = id,
            Title = title ?? id,
            Artists = artist == null ? [] : [new ArtistRef(artistId, artist)],
            Album = album == null ? null : new AlbumRef("album-" + album, album),
            CoverUrl = cover,
            Available = true,
        };
    }

    [Fact]
    public void FrequentArtistsRanksByPlayCountAndKeepsFirstSeenOrderOnTies()
    {
        var history = new[]
        {
            T("1", artist: "A", artistId: "a"),
            T("2", artist: "B", artistId: "b"),
            T("3", artist: "A", artistId: "a"),
            T("4", artist: "C", artistId: "c"),
            T("5", artist: "B", artistId: "b"),
            T("6", artist: "A", artistId: "a"),
        };

        var result = DiscoveryMath.FrequentArtists(history);

        Assert.Equal(3, result.Count);
        Assert.Equal("A", result[0].Name);
        Assert.Equal(3, result[0].Plays);
        Assert.Equal("B", result[1].Name);
        Assert.Equal(2, result[1].Plays);
        Assert.Equal("C", result[2].Name);
        Assert.Equal(1, result[2].Plays);
    }

    [Fact]
    public void FrequentArtistsHonorsLimitAndSkipsBlankArtists()
    {
        var history = new[]
        {
            T("1", artist: "A", artistId: "a"),
            T("2", artist: "  ", artistId: "blank"),
            T("3"),
            T("4", artist: "B", artistId: "b"),
            T("5", artist: "C", artistId: "c"),
        };

        var result = DiscoveryMath.FrequentArtists(history, limit: 2);

        Assert.Equal(2, result.Count);
        Assert.Equal("A", result[0].Name);
        Assert.Equal("B", result[1].Name);
    }

    [Fact]
    public void FrequentArtistsMergesTheSameIdButKeepsSameNamesWithDifferentIdsApart()
    {
        var history = new[]
        {
            T("1", artist: "同名", artistId: "x"),
            T("2", artist: "同名", artistId: "x"),
            T("3", artist: "同名", artistId: "y"),
        };

        var result = DiscoveryMath.FrequentArtists(history);

        Assert.Equal(2, result.Count);
        Assert.Equal("x", result[0].Id);
        Assert.Equal(2, result[0].Plays);
        Assert.Equal("y", result[1].Id);
        Assert.Equal(1, result[1].Plays);
    }

    [Fact]
    public void FrequentArtistsFallsBackToTheLaterCoverWhenTheFirstTrackHasNone()
    {
        var history = new[]
        {
            T("1", artist: "A", artistId: "a"),
            T("2", artist: "A", artistId: "a", cover: "https://example.test/a.jpg"),
        };

        var result = DiscoveryMath.FrequentArtists(history);

        Assert.Single(result);
        Assert.Equal("https://example.test/a.jpg", result[0].CoverUrl);
    }

    [Fact]
    public void FrequentArtistsReturnsEmptyForAnEmptyHistory()
    {
        Assert.Empty(DiscoveryMath.FrequentArtists([]));
        Assert.Empty(DiscoveryMath.FrequentArtists(null));
        Assert.Empty(DiscoveryMath.FrequentArtists([T("1", artist: "A")], limit: 0));
    }

    [Fact]
    public void PickPicksReturnsEverythingUntouchedWhenThePoolFits()
    {
        var tracks = new[] { T("1"), T("2"), T("3") };

        var result = DiscoveryMath.PickPicks(tracks, seed: 7, size: 5);

        Assert.Equal(new[] { "1", "2", "3" }, result.Select(track => track.Id).ToArray());
    }

    [Fact]
    public void PickPicksIsStableForTheSameSeedAndDistinctInTheSelection()
    {
        var tracks = Enumerable.Range(0, 40).Select(index => T(index.ToString())).ToArray();

        var first = DiscoveryMath.PickPicks(tracks, seed: 1, size: 18);
        var again = DiscoveryMath.PickPicks(tracks, seed: 1, size: 18);

        Assert.Equal(18, first.Count);
        Assert.Equal(first.Select(track => track.Id), again.Select(track => track.Id));
        Assert.Equal(18, first.Select(track => track.Id).Distinct().Count());
        Assert.All(first, track => Assert.Contains(track, tracks));
    }

    [Fact]
    public void PickPicksChangesTheSelectionWhenTheSeedChanges()
    {
        var tracks = Enumerable.Range(0, 40).Select(index => T(index.ToString())).ToArray();

        var first = DiscoveryMath.PickPicks(tracks, seed: 1, size: 18).Select(track => track.Id).ToArray();
        var second = DiscoveryMath.PickPicks(tracks, seed: 2, size: 18).Select(track => track.Id).ToArray();
        var third = DiscoveryMath.PickPicks(tracks, seed: 3, size: 18).Select(track => track.Id).ToArray();

        Assert.True(!first.SequenceEqual(second) || !second.SequenceEqual(third));
    }

    [Fact]
    public void PickPicksReturnsEmptyForDegenerateInput()
    {
        Assert.Empty(DiscoveryMath.PickPicks<Track>(null, seed: 1, size: 5));
        Assert.Empty(DiscoveryMath.PickPicks(Array.Empty<Track>(), seed: 1, size: 5));
        Assert.Empty(DiscoveryMath.PickPicks(new[] { T("1") }, seed: 1, size: 0));
    }

    [Fact]
    public void FilterTracksMatchesTitleArtistAndAlbumIgnoringCase()
    {
        var tracks = new[]
        {
            T("1", title: "Night Flight", artist: "Aurora", album: "Sky"),
            T("2", title: "Morning Light", artist: "Beacon", album: "Dawn"),
            T("3", title: "Untitled", artist: "Aurora", album: "Sky"),
        };

        Assert.Equal(new[] { "1" }, DiscoveryMath.FilterTracks(tracks, "night").Select(track => track.Id));
        Assert.Equal(new[] { "1", "3" }, DiscoveryMath.FilterTracks(tracks, "aurora").Select(track => track.Id));
        Assert.Equal(new[] { "2" }, DiscoveryMath.FilterTracks(tracks, "dawn").Select(track => track.Id));
    }

    [Fact]
    public void FilterTracksReturnsTheOriginalListWhenTheQueryIsBlank()
    {
        var tracks = new[] { T("1"), T("2") };

        Assert.Same(tracks, DiscoveryMath.FilterTracks(tracks, "  "));
        Assert.Same(tracks, DiscoveryMath.FilterTracks(tracks, null));
        Assert.Empty(DiscoveryMath.FilterTracks(null, "a"));
        Assert.Empty(DiscoveryMath.FilterTracks([], "a"));
    }

    [Fact]
    public void ContinueListeningPrefersACoveredTrackFromHistory()
    {
        var history = new[] { T("1", artist: "A"), T("2", artist: "B", cover: "https://example.test/b.jpg") };
        var favorites = new[] { T("3", artist: "C", cover: "https://example.test/c.jpg") };

        var result = DiscoveryMath.ContinueListening(history, favorites);

        Assert.Equal("2", result?.Id);
    }

    [Fact]
    public void ContinueListeningFallsBackToFavoritesThenToUncoveredHistory()
    {
        var favorites = new[] { T("3", artist: "C", cover: "https://example.test/c.jpg") };

        Assert.Equal("3", DiscoveryMath.ContinueListening([T("1", artist: "A")], favorites)?.Id);
        Assert.Equal("1", DiscoveryMath.ContinueListening([T("1", artist: "A")], [])?.Id);
        Assert.Null(DiscoveryMath.ContinueListening([], []));
        Assert.Null(DiscoveryMath.ContinueListening(null, null));
    }

    [Theory]
    [InlineData(0, "夜深了")]
    [InlineData(4, "夜深了")]
    [InlineData(5, "早上好")]
    [InlineData(10, "早上好")]
    [InlineData(11, "中午好")]
    [InlineData(13, "中午好")]
    [InlineData(14, "下午好")]
    [InlineData(17, "下午好")]
    [InlineData(18, "晚上好")]
    [InlineData(23, "晚上好")]
    [InlineData(24, "夜深了")]
    [InlineData(-1, "晚上好")]
    public void GreetingSplitsTheDayIntoFiveBuckets(int hour, string expected)
    {
        Assert.Equal(expected, DiscoveryMath.Greeting(hour));
    }
}
