using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

public class HuaweiApiTests
{
    private sealed class Sequential
    {
        private readonly string[] _bodies;

        public Sequential(params string[] bodies)
        {
            _bodies = bodies;
        }

        public int Calls { get; private set; }

        public string? LastBody { get; private set; }

        public Uri? LastUrl { get; private set; }

        public HttpFetch Fetch
        {
            get
            {
                return (request, _) =>
                {
                    var index = Math.Min(Calls, _bodies.Length - 1);
                    Calls += 1;
                    LastUrl = request.RequestUri;
                    LastBody = request.Content == null
                        ? null
                        : request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(_bodies[index], Encoding.UTF8, "application/json"),
                    });
                };
            }
        }
    }

    private static MusicSession Session(string token = "SESSION", string? snsUserID = null)
    {
        return new MusicSession(token, snsUserID, null, null);
    }

    [Fact]
    public async Task Playlist_Discovery_Deduplicates_Entries_And_Pages_Until_Short_Page()
    {
        var entry = "{\"contentType\":\"5\",\"contentID\":\"pl1\",\"contentName\":\"List\"}";
        var fullPage = "{\"result\":{\"resultCode\":\"000000\"},\"favoriteInfos\":"
            + "[" + string.Join(",", Enumerable.Repeat(entry, 200)) + "]}";
        var shortPage = "{\"result\":{\"resultCode\":\"000000\"},\"favoriteInfos\":[" + entry + "]}";
        var transport = new Sequential(fullPage, shortPage);
        var result = await HuaweiApi.PlaylistsAsync(Session("SESSION", "SELF"), fetch: transport.Fetch);
        Assert.Equal(2, transport.Calls);
        Assert.False(result.Truncated);
        var playlist = Assert.Single(result.Playlists);
        Assert.Equal("pl1", playlist.Id);
        Assert.Equal(PlaylistKind.Owned, playlist.Kind);
    }

    [Fact]
    public async Task Favorites_Page_Keeps_Entry_Ids_Untrimmed_And_Drops_Empty_Ones()
    {
        const string body = """
            {"result":{"resultCode":"000000"},"favoriteInfos":[
              {"contentType":"1","contentID":" s1 ","contentName":"Song A","duration":200},
              {"contentType":"1","contentID":"","contentName":"Song B"},
              {"contentName":"Broken"}]}
            """;
        var transport = new Sequential(body);
        var page = await HuaweiApi.FavoritesPageAsync(
            Session("SESSION", "SELF"), 0, 20, fetch: transport.Fetch);
        var track = Assert.Single(page.Tracks);
        Assert.Equal("s1", track.Id);
        var entryId = Assert.Single(page.EntryIds);
        Assert.Equal(" s1 ", entryId);
        Assert.Equal(20, page.NextStart);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task Playlist_Detail_Rejects_Unsupported_Kinds_Without_Network_Call()
    {
        var transport = new Sequential("{}");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => HuaweiApi.PlaylistDetailAsync(
                Session("SESSION"), "pl", PlaylistKind.Unknown, fetch: transport.Fetch));
        Assert.Contains("暂不支持", error.Message);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task Chart_Detail_Uses_Chart_Endpoint_And_Stops_At_Total_Count()
    {
        const string body = """
            {"result":{"resultCode":"000000","extendInfo":"{\"hasContent\":\"1\"}"},
             "chartInfoEx":{
               "chartInfo":{"contentID":"chart1","contentName":"热歌榜","contentType":"7","totalCount":"2",
                 "picture":{"middleImgURL":"https://x.dbankcdn.cn/c.jpg"}},
               "songSimpleInfos":[
                 {"contentID":"s1","contentName":"A","contentType":"1","artistName":"甲"},
                 {"contentID":"s2","contentName":"B","contentType":"1","artistName":"乙"}]}}
            """;
        var transport = new Sequential(body);
        var detail = await HuaweiApi.PlaylistDetailAsync(
            Session("SESSION"), "chart1", PlaylistKind.Chart, 0, 2, transport.Fetch);
        Assert.Equal(1, transport.Calls);
        Assert.Contains("/music-operation-service/v1/service/chart/detail/bychartid", transport.LastUrl!.AbsolutePath);
        Assert.Contains("chartID=chart1", transport.LastUrl.Query);
        Assert.Equal(PlaylistKind.Chart, detail.Playlist.Kind);
        Assert.Equal("热歌榜", detail.Playlist.Title);
        Assert.Equal("https://x.dbankcdn.cn/c.jpg", detail.Playlist.CoverUrl);
        Assert.Equal(2, detail.Playlist.Count);
        Assert.Equal(2, detail.Tracks.Count);
        Assert.Equal(2, detail.NextStart);
        Assert.False(detail.HasMore);
    }

    [Fact]
    public async Task Chart_Detail_Treats_Missing_Chart_Info_After_First_Page_As_End()
    {
        const string body = """
            {"result":{"resultCode":"000000","extendInfo":"{\"hasContent\":\"0\"}"},"chartInfoEx":{}}
            """;
        var transport = new Sequential(body);
        var detail = await HuaweiApi.PlaylistDetailAsync(
            Session("SESSION"), "chart1", PlaylistKind.Chart, 50, 50, transport.Fetch);
        Assert.Equal(1, transport.Calls);
        Assert.Empty(detail.Tracks);
        Assert.False(detail.HasMore);
        Assert.Equal(100, detail.NextStart);
    }

    [Fact]
    public async Task Resolve_Playback_Validates_Media_Url_And_Confirms_Quality()
    {
        const string ok = """
            {"result":{"resultCode":"000000"},"fileURL":"https://music-oss.dbankcdn.cn/a.mp3",
             "type":"audio/mpeg","playQuality":"3","songInfo":{"duration":180}}
            """;
        var transport = new Sequential(ok);
        var playback = await HuaweiApi.ResolvePlaybackAsync(
            Session("SESSION"), "s1", Quality.Lossless, fetch: transport.Fetch);
        Assert.Equal("https://music-oss.dbankcdn.cn/a.mp3", playback.Url);
        Assert.Equal(Quality.Lossless, playback.ActualQuality);
        Assert.Equal("audio/mpeg", playback.ContentType);
        Assert.Equal(180, playback.DurationSeconds);

        const string unsafeBody = """
            {"result":{"resultCode":"000000"},"fileURL":"http://music-oss.dbankcdn.cn/a.mp3"}
            """;
        var unsafeTransport = new Sequential(unsafeBody);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => HuaweiApi.ResolvePlaybackAsync(
                Session("SESSION"), "s1", Quality.Standard, fetch: unsafeTransport.Fetch));
        Assert.Contains("安全的音频地址", error.Message);
    }

    [Fact]
    public async Task Recent_Play_Input_Floors_Listened_Time_And_Ceils_Song_Duration()
    {
        var withDuration = new Sequential("{\"result\":{\"resultCode\":\"000000\"}}");
        await HuaweiApi.CreateRecentPlayAsync(
            Session("SESSION"), new RecentPlayInput("s1", "Song", 10.7, 59.2), fetch: withDuration.Fetch);
        var entry = JsonDocument.Parse(withDuration.LastBody!).RootElement
            .GetProperty("createRecentPlayInfos")[0];
        Assert.Equal("s1", entry.GetProperty("songCode").GetString());
        Assert.Equal("s1", entry.GetProperty("contentCode").GetString());
        Assert.Equal("1", entry.GetProperty("contentType").GetString());
        Assert.Equal("Song", entry.GetProperty("songName").GetString());
        Assert.Equal("1", entry.GetProperty("listenType").GetString());
        Assert.Equal(10, entry.GetProperty("duration").GetDouble());
        Assert.Equal(1, entry.GetProperty("playCount").GetInt32());
        Assert.Equal(60, entry.GetProperty("songDuration").GetDouble());
        Assert.Matches("^\\d{14}$", entry.GetProperty("createTime").GetString());

        var withoutDuration = new Sequential("{\"result\":{\"resultCode\":\"000000\"}}");
        await HuaweiApi.CreateRecentPlayAsync(
            Session("SESSION"), new RecentPlayInput("s1", "Song", 3.2, null), fetch: withoutDuration.Fetch);
        var minimal = JsonDocument.Parse(withoutDuration.LastBody!).RootElement
            .GetProperty("createRecentPlayInfos")[0];
        Assert.Equal(3, minimal.GetProperty("duration").GetDouble());
        Assert.False(minimal.TryGetProperty("songDuration", out _));
    }

    [Fact]
    public void Utc_Timestamp_Uses_14_Digit_Utc_Format()
    {
        Assert.Equal(
            "20260102030405",
            HuaweiApi.UtcTimestamp14(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
    }

    [Fact]
    public async Task Daily_Recommend_Parses_Header_Metadata_And_Tracks()
    {
        const string body = """
            {"result":{"resultCode":"000000"},
             "contentSimpleInfo":{
               "contentID":"a001",
               "contentName":"每日30首",
               "description":"每日好歌精选",
               "picture":{"bigImgURL":"https://x.dbankcdn.cn/daily.jpg"}},
             "dailyRecInfos":[
               {"contentID":"s1","contentName":"Song One","contentType":"1","artistName":"艺人甲",
                "albumID":"al1","albumName":"专辑一","status":"1",
                "picture":{"middleImgURL":"https://x.dbankcdn.cn/s1.jpg"}},
               {"contentID":"s2","contentName":"Song Two","contentType":"1","artistName":"艺人乙","status":"0"}]}
            """;
        var transport = new Sequential(body);
        var page = await HuaweiApi.DailyRecommendAsync(
            new MusicSession("SESSION", "SELF", null, null, "dev-01"), fetch: transport.Fetch);
        Assert.Equal(1, transport.Calls);
        Assert.Equal("/music-recommend-service/v1/service/recommend/querydaily", transport.LastUrl!.AbsolutePath);
        Assert.Equal("每日30首", page.Title);
        Assert.Equal("每日好歌精选", page.Description);
        Assert.Equal("https://x.dbankcdn.cn/daily.jpg", page.CoverUrl);
        Assert.Equal(2, page.Tracks.Count);
        Assert.Equal("s1", page.Tracks[0].Id);
        Assert.True(page.Tracks[0].Available);
        Assert.Equal("al1", page.Tracks[0].Album?.Id);
        Assert.Equal("s2", page.Tracks[1].Id);
        Assert.False(page.Tracks[1].Available);
    }

    [Fact]
    public async Task Private_Fm_Parses_List_Rcm_Infos()
    {
        const string body = """
            {"result":{"resultCode":"000000","resultMessage":"Success!"},
             "listRcmInfos":[
               {"contentID":"fm1","contentName":"FM Track One","contentType":"1","artistName":"艺人甲",
                "albumID":"al1","albumName":"专辑一","status":"1",
                "picture":{"middleImgURL":"https://x.dbankcdn.cn/fm1.jpg"}},
               {"contentID":"fm2","contentName":"FM Track Two","contentType":"1","artistName":"艺人乙","status":"0"}]}
            """;
        var transport = new Sequential(body);
        var batch = await HuaweiApi.PrivateFmAsync(
            new MusicSession("SESSION", "SELF", null, null, "dev-01"),
            initial: false,
            feedback: new PrivateFmFeedback(Play: ["prev1"], Dislike: ["bad1"]),
            fetch: transport.Fetch);
        Assert.Equal(1, transport.Calls);
        Assert.Equal("/music-recommend-service/v1/service/recommend/privatefm", transport.LastUrl!.AbsolutePath);
        Assert.Equal(2, batch.Tracks.Count);
        Assert.Equal("fm1", batch.Tracks[0].Id);
        Assert.True(batch.Tracks[0].Available);
        Assert.Equal("fm2", batch.Tracks[1].Id);
        Assert.False(batch.Tracks[1].Available);
    }
}
