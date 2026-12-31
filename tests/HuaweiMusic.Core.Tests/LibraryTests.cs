using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class LibraryTests
{
    [Fact]
    public void TrackNormalizationKeepsArraysFallsBackToSingleNameAndDropsUnusableRows()
    {
        var track = Library.TrackFrom(TestJson.Parse(
            """{"contentID":"1","contentName":"歌","artistNamePairs":[{"artistID":"a1","artistName":"甲"},{"artistID":"a2","artistName":"乙"}],"albumID":"al","albumName":"专辑","duration":"203","picture":{"middleImgURL":"https://x.dbankcdn.cn/c.jpg"}}"""));
        Assert.NotNull(track);
        Assert.Equal("1", track.Id);
        Assert.Equal("歌", track.Title);
        Assert.Equal(2, track.Artists.Count);
        Assert.Equal("a1", track.Artists[0].Id);
        Assert.Equal("甲", track.Artists[0].Name);
        Assert.Equal("a2", track.Artists[1].Id);
        Assert.Equal("乙", track.Artists[1].Name);
        Assert.Equal("al", track.Album!.Id);
        Assert.Equal("专辑", track.Album!.Title);
        Assert.Equal("https://x.dbankcdn.cn/c.jpg", track.CoverUrl);
        Assert.Equal(203, track.DurationSeconds);
        Assert.True(track.Available);
        Assert.Null(track.Qualities);

        var single = Library.TrackFrom(TestJson.Parse("""{"contentID":"2","contentName":"单艺人","artistName":"丙"}"""));
        Assert.NotNull(single);
        Assert.Single(single.Artists);
        Assert.Null(single.Artists[0].Id);
        Assert.Equal("丙", single.Artists[0].Name);

        Assert.Null(Library.TrackFrom(TestJson.Parse("""{"contentName":"缺少 ID"}""")));
        Assert.Null(Library.TrackFrom(TestJson.Parse("""{"contentID":"3"}""")));

        var unknownDuration = Library.TrackFrom(TestJson.Parse("""{"contentID":"4","contentName":"未知时长","duration":"n/a"}"""));
        Assert.NotNull(unknownDuration);
        Assert.Null(unknownDuration.DurationSeconds);

        Assert.False(Library.TrackFrom(TestJson.Parse("""{"contentID":"5","contentName":"下架","status":"0"}"""))!.Available);
        Assert.False(Library.TrackFrom(TestJson.Parse("""{"contentID":"6","contentName":"无状态字段","status":2}"""))!.Available);
        Assert.True(Library.TrackFrom(TestJson.Parse("""{"contentID":"7","contentName":"无状态字段"}"""))!.Available);
        Assert.True(Library.TrackFrom(TestJson.Parse("""{"contentID":"8","contentName":"可用","status":"1"}"""))!.Available);
    }

    [Fact]
    public void TrackFromParsesCompleteFileInfosTiersFromTheJsonContentExInfoString()
    {
        const string ex = """
        {"completeFileInfos":{"1":{"format":"MP3","mediaFileType":"MP3","fileSize":"4332025","quality":"1"},"2":{"format":"MP3","mediaFileType":"MP3","fileSize":"10807676","quality":"2"},"3":{"format":"FLAC","mediaFileType":"FLAC","fileSize":"31529813","quality":"3"},"7":{"format":"FLAC","mediaFileType":"FLAC","quality":"7"},"15":{"format":"MKV","mediaFileType":"MKV","fileSize":"37253510","quality":"15"},"17":{"format":"MKV","mediaFileType":"MKV","fileSize":"37253510","quality":"17"}}}
        """;
        var track = Library.TrackFrom(TestJson.Parse(
            $$"""{"contentID":"1092974","contentName":"晴天","contentExInfo":{{JsonSerializer.Serialize(ex)}}}"""));
        Assert.NotNull(track);
        Assert.NotNull(track.Qualities);
        Assert.Equal(3, track.Qualities!.Count);
        Assert.Equal((Quality.Standard, "MP3", 4332025), (track.Qualities[0].Quality, track.Qualities[0].Format, track.Qualities[0].FileSize));
        Assert.Equal((Quality.Hq, "MP3", 10807676), (track.Qualities[1].Quality, track.Qualities[1].Format, track.Qualities[1].FileSize));
        Assert.Equal((Quality.Lossless, "FLAC", 31529813), (track.Qualities[2].Quality, track.Qualities[2].Format, track.Qualities[2].FileSize));
    }

    [Fact]
    public void TrackFromParsesHiResAndDeduplicatesCodesFiveAndSix()
    {
        const string ex = """
        {"completeFileInfos":{"1":{"format":"MP3","fileSize":"4019202","quality":"1"},"3":{"format":"FLAC","fileSize":"28792983","quality":"3"},"5":{"format":"FLAC","fileSize":"54463099","quality":"5"},"6":{"format":"FLAC","fileSize":"54463099","quality":"6"},"7":{"format":"FLAC","quality":"7"},"15":{"format":"MKV","quality":"15"}}}
        """;
        var track = Library.TrackFrom(TestJson.Parse(
            $$"""{"contentID":"31627954","contentName":"晴天(Live)","contentExInfo":{{JsonSerializer.Serialize(ex)}}}"""));
        Assert.NotNull(track);
        Assert.NotNull(track.Qualities);
        Assert.Equal(3, track.Qualities!.Count);
        Assert.Equal(Quality.Standard, track.Qualities[0].Quality);
        Assert.Equal(Quality.Lossless, track.Qualities[1].Quality);
        Assert.Equal((Quality.HiRes, "FLAC", 54463099), (track.Qualities[2].Quality, track.Qualities[2].Format, track.Qualities[2].FileSize));
    }

    [Fact]
    public void TrackFromAcceptsArrayShapedCompleteFileInfosAndToleratesBrokenPayloads()
    {
        const string ex = """
        {"completeFileInfos":[{"quality":"3","format":"FLAC"},{"quality":"1","format":"MP3"}]}
        """;
        var arrayShaped = Library.TrackFrom(TestJson.Parse(
            $$"""{"contentID":"a","contentName":"数组形态","contentExInfo":{{JsonSerializer.Serialize(ex)}}}"""));
        Assert.NotNull(arrayShaped);
        Assert.NotNull(arrayShaped.Qualities);
        Assert.Equal(2, arrayShaped.Qualities!.Count);
        Assert.Equal((Quality.Standard, "MP3", null), (arrayShaped.Qualities[0].Quality, arrayShaped.Qualities[0].Format, arrayShaped.Qualities[0].FileSize));
        Assert.Equal((Quality.Lossless, "FLAC", null), (arrayShaped.Qualities[1].Quality, arrayShaped.Qualities[1].Format, arrayShaped.Qualities[1].FileSize));

        var broken = Library.TrackFrom(TestJson.Parse(
            """{"contentID":"b","contentName":"坏 JSON","contentExInfo":"{oops"}"""));
        Assert.NotNull(broken);
        Assert.Null(broken.Qualities);

        var missing = Library.TrackFrom(TestJson.Parse("""{"contentID":"c","contentName":"缺失"}"""));
        Assert.NotNull(missing);
        Assert.Null(missing.Qualities);

        var onlyMkv = Library.TrackFrom(TestJson.Parse(
            """{"contentID":"d","contentName":"仅 MKV","contentExInfo":"{\"completeFileInfos\":{\"15\":{\"format\":\"MKV\",\"quality\":\"15\"}}}"}"""));
        Assert.NotNull(onlyMkv);
        Assert.Null(onlyMkv.Qualities);
    }

    [Fact]
    public void ContentTypeSplitsSongsFromPlaylistTypesWithoutLosingUnknownKinds()
    {
        var entries = TestJson.Parse("""
        [{"contentID":"song","contentName":"歌曲","contentType":"1"},{"contentID":"owned","contentName":"自建","contentType":"5","totalCount":"5"},{"contentID":"collected","contentName":"收藏","contentType":"4"},{"contentID":"chart","contentName":"榜单","contentType":7}]
        """).EnumerateArray().ToArray();
        var playlists = Library.PlaylistsFromLibraryEntries(entries);
        Assert.Equal(3, playlists.Count);
        Assert.Equal(("owned", PlaylistKind.Owned, 5), (playlists[0].Id, playlists[0].Kind, playlists[0].Count));
        Assert.Equal(("collected", PlaylistKind.Collected, null), (playlists[1].Id, playlists[1].Kind, playlists[1].Count));
        Assert.Equal(("chart", PlaylistKind.Chart, null), (playlists[2].Id, playlists[2].Kind, playlists[2].Count));

        Assert.Equal(PlaylistKind.Unknown, Library.PlaylistFrom(TestJson.Parse("""{"contentID":"x","contentName":"y","contentType":"99"}"""))!.Kind);
        Assert.Null(Library.PlaylistFrom(TestJson.Parse("""{"contentName":"无 ID","contentType":"5"}""")));
    }

    [Fact]
    public void OwnedPlaylistDetailReadsPlayListInfoExAndReportsRawItemCount()
    {
        var result = Library.TracksFromPlaylistDetail(TestJson.Parse("""
        {"playListInfoEx":{"playListInfo":{"contentID":"p1","contentName":"我的歌单","totalCount":"5","listDesc":"简介"},"playListSongInfoList":[{"contentID":"s1","contentName":"歌"}]}}
        """));
        Assert.Equal(PlaylistKind.Owned, result.Playlist!.Kind);
        Assert.Equal("简介", result.Playlist!.Description);
        Assert.Equal(1, result.ItemCount);
        Assert.Equal(new[] { "s1" }, result.Tracks.Select(track => track.Id));
    }

    [Fact]
    public void PublicPlaylistDetailReadsMusicListInfoExAndToleratesMissingBody()
    {
        var result = Library.TracksFromPublicPlaylist(TestJson.Parse("""
        {"musicListInfoEx":{"musicListDetail":{"contentID":"m1","contentName":"公开歌单"},"songSimpleInfos":[{"contentID":"s2","contentName":"歌二"}]}}
        """));
        Assert.Equal(PlaylistKind.Collected, result.Playlist!.Kind);
        Assert.Equal(new[] { "s2" }, result.Tracks.Select(track => track.Id));

        var empty = Library.TracksFromPublicPlaylist(TestJson.Parse("{}"));
        Assert.Empty(empty.Tracks);
        Assert.Null(empty.Playlist);
    }

    [Fact]
    public void SearchPageExposesTotalAndNextPageEvidence()
    {
        var page = Library.SearchPageFrom(TestJson.Parse(
            """{"totalNum":"57","hasNextPage":"1","songSimpleInfos":[{"contentID":"a","contentName":"a"}]}"""));
        Assert.Equal(57, page.Total);
        Assert.True(page.HasNext);
        Assert.Equal(1, page.ItemCount);

        var last = Library.SearchPageFrom(TestJson.Parse(
            """{"totalNum":1,"hasNextPage":"0","songSimpleInfos":[{"contentID":"a","contentName":"a"}]}"""));
        Assert.False(last.HasNext);
        Assert.Empty(Library.SearchPageFrom(TestJson.Parse("{}")).Tracks);
    }

    [Fact]
    public void HistoryAlbumAndArtistResponsesNormalizeWithoutInventingValues()
    {
        var history = Library.HistoryFrom(TestJson.Parse("""{"contentSimpleInfos":[{"contentID":"h","contentName":"历史"}]}"""));
        Assert.Equal(new[] { "h" }, history.Select(track => track.Id));

        var album = Library.AlbumFrom(TestJson.Parse("""
        {"albumInfoEx":{"albumInfo":{"albumCode":"al","albumName":"专辑","artistName":"歌手"},"songSimpleInfos":[{"contentID":"s","contentName":"s"}]}}
        """));
        Assert.Equal("al", album.Album.Id);
        Assert.Single(album.Album.Artists);
        Assert.Null(album.Album.Artists[0].Id);
        Assert.Equal("歌手", album.Album.Artists[0].Name);
        Assert.Equal(1, album.ItemCount);

        var artist = Library.ArtistFrom(TestJson.Parse("""
        {"artistInfoEx":{"artistInfo":{"artistCode":"ar","artistName":"歌手"},"songSimpleInfos":[{"contentID":"s","contentName":"s"}],"albumSimpleInfos":[{"albumCode":"al","albumName":"专辑"}]}}
        """));
        Assert.Equal("ar", artist.Artist.Id);
        Assert.Equal(new[] { "al" }, artist.Albums.Select(albumEntry => albumEntry.Id));
        var entry = Assert.Single(artist.Albums);
        Assert.Equal("al", entry.Id);
        Assert.Equal("专辑", entry.Title);
        Assert.Null(entry.CoverUrl);
        Assert.Null(entry.Count);
    }

    [Fact]
    public void ChartDetailNormalizesChartInfoAndSongs()
    {
        var chart = Library.TracksFromChartDetail(TestJson.Parse("""
        {"chartInfoEx":{"chartInfo":{"contentID":"c1","contentName":"热歌榜","contentType":"7","totalCount":"2",
          "picture":{"bigImgURL":"https://music-pics-drcn.dbankcdn.cn/image/a.jpg"}},
         "songSimpleInfos":[
           {"contentID":"s1","contentName":"甲歌","contentType":"1","artistName":"甲","status":"1"},
           {"contentID":"s2","contentName":"乙歌","contentType":"1","artistName":"乙","status":"0"}]}}
        """));
        Assert.NotNull(chart.Playlist);
        Assert.Equal("c1", chart.Playlist!.Id);
        Assert.Equal("热歌榜", chart.Playlist.Title);
        Assert.Equal(PlaylistKind.Chart, chart.Playlist.Kind);
        Assert.Equal(2, chart.Playlist.Count);
        Assert.Equal("https://music-pics-drcn.dbankcdn.cn/image/a.jpg", chart.Playlist.CoverUrl);
        Assert.Equal(new[] { "s1", "s2" }, chart.Tracks.Select(track => track.Id));
        Assert.True(chart.Tracks[0].Available);
        Assert.False(chart.Tracks[1].Available);
        Assert.Equal(2, chart.ItemCount);

        var empty = Library.TracksFromChartDetail(TestJson.Parse("""{"result":{"resultCode":"000000"},"chartInfoEx":{}}"""));
        Assert.Null(empty.Playlist);
        Assert.Empty(empty.Tracks);
        Assert.Equal(0, empty.ItemCount);
    }

    [Fact]
    public void UnknownNumericFieldsStayUnknownAndResourceUrlsAreAllowlisted()
    {
        foreach (var duration in new[] { "\"\"", "null", "true", "\"NaN\"" })
        {
            var track = Library.TrackFrom(TestJson.Parse($$"""{"contentID":"s","contentName":"s","duration":{{duration}}}"""));
            Assert.NotNull(track);
            Assert.Null(track.DurationSeconds);
        }
        Assert.Null(Library.TrackFrom(TestJson.Parse("""{"contentID":"s","contentName":"s","coverUrl":"http://127.0.0.1/private"}"""))!.CoverUrl);
        var singleId = Library.TrackFrom(TestJson.Parse("""{"contentID":"s","contentName":"s","artistName":"One","artistID":["ar"]}"""));
        Assert.NotNull(singleId);
        Assert.Equal("ar", singleId.Artists[0].Id);
        var duplicated = Library.PlaylistsFromLibraryEntries(TestJson.Parse("""
        [{"contentID":"p","contentName":"p","contentType":"5"},{"contentID":"p","contentName":"p","contentType":"5"}]
        """).EnumerateArray().ToArray());
        Assert.Single(duplicated);
    }

    [Fact]
    public void TracksFromIgnoresNonArrayPayloadsInsteadOfThrowing()
    {
        Assert.Empty(Library.TracksFrom(default(JsonElement)));
        Assert.Empty(Library.TracksFrom(TestJson.Parse("{}")));
    }
}
