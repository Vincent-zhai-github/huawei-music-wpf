using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

public class MusicClientTests
{
    private sealed record Captured(
        Uri Url,
        HttpMethod Method,
        string? Body,
        string? Authorization,
        string? ContentType,
        string? DeviceId = null,
        string? ClientVersion = null);

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }

    private static HttpResponseMessage Success()
    {
        return Json("{\"result\":{\"resultCode\":\"000000\"}}");
    }

    private static MusicSession Session(string token = "SESSION", string? snsUserID = null)
    {
        return new MusicSession(token, snsUserID, null, null);
    }

    private static (MusicClient Client, List<Captured> Captured, Func<int> Calls) CaptureClient(
        MusicSession? session = null,
        Func<int, HttpResponseMessage>? responder = null)
    {
        var captured = new List<Captured>();
        var calls = 0;
        HttpFetch fetch = (request, _) =>
        {
            calls += 1;
            var body = request.Content == null
                ? null
                : request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            var authorization = request.Headers.TryGetValues("Authorization", out var values)
                ? string.Join(",", values)
                : null;
            var deviceId = request.Headers.TryGetValues("x-deviceid", out var devValues)
                ? string.Join(",", devValues)
                : null;
            var clientVersion = request.Headers.TryGetValues("x-client-version", out var verValues)
                ? string.Join(",", verValues)
                : null;
            var contentType = request.Content?.Headers.ContentType?.ToString();
            captured.Add(new Captured(
                request.RequestUri!, request.Method, body, authorization, contentType, deviceId, clientVersion));
            return Task.FromResult(responder?.Invoke(calls) ?? Success());
        };
        return (new MusicClient(session, fetch), captured, () => calls);
    }

    private static string? QueryValue(Uri url, string name)
    {
        var query = url.Query.TrimStart('?');
        foreach (var segment in query.Split('&'))
        {
            var parts = segment.Split('=', 2);
            if (Uri.UnescapeDataString(parts[0]) == name)
            {
                return Uri.UnescapeDataString(parts.Length > 1 ? parts[1] : "");
            }
        }

        return null;
    }

    [Fact]
    public async Task Anonymous_Search_Sends_No_User_Token()
    {
        var (client, captured, _) = CaptureClient();
        await client.Search("贝多芬", 0, 1);
        var request = Assert.Single(captured);
        Assert.Equal("/music-search-service/v10/service/fuzzysearch", request.Url.AbsolutePath);
        var body = JsonDocument.Parse(request.Body!).RootElement;
        Assert.Equal("贝多芬", body.GetProperty("queryWord").GetString());
        Assert.Equal("1", body.GetProperty("contentType").GetString());
        Assert.Equal("1", body.GetProperty("correct").GetString());
        Assert.Equal("0", body.GetProperty("start").GetString());
        Assert.Equal("1", body.GetProperty("limit").GetString());
        Assert.DoesNotContain("token=", request.Authorization);
    }

    [Fact]
    public async Task Private_Endpoints_Require_Session_Before_Issuing_Request()
    {
        var called = false;
        HttpFetch fetch = (_, _) =>
        {
            called = true;
            return Task.FromResult(Success());
        };
        var anonymous = new MusicClient(null, fetch);
        var detailError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => anonymous.PlaylistDetail("test-id"));
        Assert.Contains("需要音乐会话", detailError.Message);
        var favoritesError = await Assert.ThrowsAsync<InvalidOperationException>(() => anonymous.Favorites());
        Assert.Contains("SNS", favoritesError.Message);
        Assert.False(called);
    }

    [Fact]
    public async Task Favorites_Uses_Only_Current_Session_User()
    {
        var (client, captured, _) = CaptureClient(Session("SESSION", "SELF"));
        await client.Favorites(50, 50);
        var request = Assert.Single(captured);
        var body = JsonDocument.Parse(request.Body!).RootElement;
        Assert.Equal("SELF", body.GetProperty("targetSnsUserID").GetString());
        var types = body.GetProperty("contentTypes").EnumerateArray()
            .Select(value => value.GetString()).ToList();
        Assert.Equal(["1"], types);
        Assert.Matches("token=SESSION$", request.Authorization);
        Assert.Equal(50, body.GetProperty("start").GetInt32());
        Assert.Equal(50, body.GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task Playlist_And_History_Queries_Are_Get_Without_Body()
    {
        var (client, captured, _) = CaptureClient(Session("SESSION"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.PlaylistDetail(""));
        await client.PlaylistDetail("test-id");
        await client.Recent();
        Assert.Equal(2, captured.Count);
        Assert.All(captured, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Body);
        });
        Assert.Equal("0", QueryValue(captured[0].Url, "start"));
        Assert.Equal("20", QueryValue(captured[0].Url, "limit"));
        Assert.Equal("test-id", QueryValue(captured[0].Url, "playListID"));
        Assert.Equal("1", QueryValue(captured[1].Url, "contentType"));
    }

    [Fact]
    public async Task Music_Errors_Fail_Closed_And_Do_Not_Expose_Response_Body()
    {
        var (client, _, _) = CaptureClient(responder: _ => Json(
            "{\"result\":{\"resultCode\":\"990006\",\"resultMessage\":\"PRIVATE\"}}"));
        var error = await Assert.ThrowsAsync<ProviderException>(() => client.Search("x"));
        Assert.DoesNotContain("PRIVATE", error.Message);
        Assert.Equal("音乐只读请求失败（HTTP 200）", error.Message);
    }

    [Fact]
    public async Task Read_Only_Network_Failures_Retry_Once_After_First_Attempt()
    {
        var calls = 0;
        HttpFetch fetch = (_, _) =>
        {
            calls += 1;
            if (calls == 1)
            {
                throw new HttpRequestException("offline");
            }

            return Task.FromResult(Success());
        };
        var client = new MusicClient(null, fetch);
        await client.Search("x");
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Business_And_Http_Errors_Are_Not_Retried()
    {
        var calls = 0;
        var (businessClient, _, _) = CaptureClient(responder: _ =>
        {
            calls += 1;
            return Json("{\"result\":{\"resultCode\":\"990006\"}}");
        });
        await Assert.ThrowsAsync<ProviderException>(() => businessClient.Search("x"));
        Assert.Equal(1, calls);
        var (httpClient, _, _) = CaptureClient(responder: _ =>
        {
            calls += 1;
            return Json("unavailable", HttpStatusCode.ServiceUnavailable);
        });
        await Assert.ThrowsAsync<ProviderException>(() => httpClient.Search("x"));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Repeated_Network_Failure_Stops_After_Two_Attempts_And_Stays_Sanitized()
    {
        var calls = 0;
        HttpFetch fetch = (_, _) =>
        {
            calls += 1;
            throw new HttpRequestException("PRIVATE NETWORK DETAIL");
        };
        var client = new MusicClient(null, fetch);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Search("x"));
        Assert.Equal("音乐只读请求网络失败", error.Message);
        Assert.DoesNotContain("PRIVATE", error.Message);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Library_Discovery_Asks_For_Every_Playlist_Type_In_One_Call()
    {
        var (client, captured, _) = CaptureClient(Session("SESSION", "SELF"));
        await client.Library(100, 200);
        var request = Assert.Single(captured);
        var body = JsonDocument.Parse(request.Body!).RootElement;
        var types = body.GetProperty("contentTypes").EnumerateArray()
            .Select(value => value.GetString()).ToList();
        Assert.Equal(["1", "4", "5", "7"], types);
        Assert.Equal(100, body.GetProperty("start").GetInt32());
        Assert.Equal(200, body.GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task Album_And_Artist_Requests_Use_Documented_Shapes_And_Reject_Empty_Ids()
    {
        var (client, captured, _) = CaptureClient();
        var albumError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Album(""));
        Assert.Contains("专辑 ID", albumError.Message);
        var artistError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Artist(""));
        Assert.Contains("歌手 ID", artistError.Message);
        await client.Album("al", 0, 50);
        await client.Artist("ar");
        Assert.Equal(
            "/music-metacontent-service/v1/service/album/detail/byalbumcode",
            captured[0].Url.AbsolutePath);
        Assert.Equal("al", QueryValue(captured[0].Url, "albumCode"));
        Assert.Equal(HttpMethod.Get, captured[0].Method);
        Assert.Equal(
            "/music-metacontent-service/v2/service/artist/detail/byartistcode",
            captured[1].Url.AbsolutePath);
        var body = JsonDocument.Parse(captured[1].Body!).RootElement;
        Assert.Equal("ar", body.GetProperty("artistCode").GetString());
        Assert.Equal(20, body.GetProperty("songNum").GetInt32());
        Assert.Equal(20, body.GetProperty("albumNum").GetInt32());
    }

    [Fact]
    public async Task Write_Operations_Never_Retry_After_Network_Failure()
    {
        var calls = 0;
        HttpFetch fetch = (_, _) =>
        {
            calls += 1;
            throw new HttpRequestException("offline");
        };
        var client = new MusicClient(Session("SESSION"), fetch);
        var favoriteError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.SetFavorite("song", true));
        Assert.Contains("收藏操作网络失败", favoriteError.Message);
        var deleteError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.DeletePlaylist("pl"));
        Assert.Contains("删除歌单网络失败", deleteError.Message);
        var createError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.CreatePlaylist("临时", ["song"], "20260101000000"));
        Assert.Contains("创建歌单网络失败", createError.Message);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Recent_Play_Reporting_Uses_Observed_Shape_And_Never_Retries()
    {
        var (client, captured, _) = CaptureClient(Session("SESSION"));
        await client.CreateRecentPlay(
        [
            new RecentPlayEntry("s1", "s1", "1", "Synthetic", "1", 42, "20260101000000", 1, 60),
        ]);
        var request = Assert.Single(captured);
        Assert.Equal(
            "/music-userbehavior-service/v1/service/recentlyplayed/create",
            request.Url.AbsolutePath);
        Assert.Matches("token=SESSION$", request.Authorization);
        var infos = JsonDocument.Parse(request.Body!).RootElement
            .GetProperty("createRecentPlayInfos");
        Assert.Equal(JsonValueKind.Array, infos.ValueKind);
        var entry = Assert.Single(infos.EnumerateArray());
        Assert.Equal("s1", entry.GetProperty("songCode").GetString());
        Assert.Equal("s1", entry.GetProperty("contentCode").GetString());
        Assert.Equal("1", entry.GetProperty("contentType").GetString());
        Assert.Equal("Synthetic", entry.GetProperty("songName").GetString());
        Assert.Equal("1", entry.GetProperty("listenType").GetString());
        Assert.Equal(42, entry.GetProperty("duration").GetDouble());
        Assert.Equal("20260101000000", entry.GetProperty("createTime").GetString());
        Assert.Equal(1, entry.GetProperty("playCount").GetInt32());
        Assert.Equal(60, entry.GetProperty("songDuration").GetDouble());

        var failed = 0;
        HttpFetch offlineFetch = (_, _) =>
        {
            failed += 1;
            throw new HttpRequestException("offline");
        };
        var offline = new MusicClient(Session("SESSION"), offlineFetch);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => offline.CreateRecentPlay(
        [
            new RecentPlayEntry(null, "s1", "1", null, null, 1, "20260101000000", null, null),
        ]));
        Assert.Contains("播放历史上报网络失败", error.Message);
        Assert.Equal(1, failed);
    }

    [Fact]
    public async Task Recent_Play_Reporting_Validates_Payload_Before_Any_Request()
    {
        var (client, _, calls) = CaptureClient(Session("SESSION"));
        var empty = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CreateRecentPlay([]));
        Assert.Contains("1-20", empty.Message);
        var missingSong = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CreateRecentPlay(
            [new RecentPlayEntry("s1", "", "1", null, null, 1, "20260101000000", null, null)]));
        Assert.Contains("歌曲 ID", missingSong.Message);
        var missingType = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CreateRecentPlay(
            [new RecentPlayEntry("s1", "s", "", null, null, 1, "20260101000000", null, null)]));
        Assert.Contains("内容类型", missingType.Message);
        var invalidDuration = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CreateRecentPlay(
            [new RecentPlayEntry("s1", "s", "1", null, null, -1, "20260101000000", null, null)]));
        Assert.Contains("播放时长", invalidDuration.Message);
        var invalidTime = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CreateRecentPlay(
            [new RecentPlayEntry("s1", "s", "1", null, null, 1, "2026-01-01", null, null)]));
        Assert.Contains("上报时间", invalidTime.Message);
        Assert.Equal(0, calls());
    }

    [Fact]
    public async Task Write_Operations_Validate_Input_Before_Any_Request()
    {
        var (client, _, calls) = CaptureClient(Session("SESSION"));
        var emptyName = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.CreatePlaylist("  ", ["song"], "20260101000000"));
        Assert.Contains("歌单名称", emptyName.Message);
        var noSongs = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.CreatePlaylist("临时", [], "20260101000000"));
        Assert.Contains("至少需要一首歌曲", noSongs.Message);
        var badTime = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.CreatePlaylist("临时", ["song"], "2026-01-01"));
        Assert.Contains("创建时间", badTime.Message);
        var badSong = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SetFavorite("", true));
        Assert.Contains("歌曲 ID", badSong.Message);
        var longDescription = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.UpdatePlaylistDescription("pl", new string('x', 201)));
        Assert.Contains("简介", longDescription.Message);
        var emptySong = await Assert.ThrowsAsync<InvalidOperationException>(() => client.FavoriteExist(""));
        Assert.Contains("歌曲 ID", emptySong.Message);
        Assert.Equal(0, calls());
    }

    [Fact]
    public async Task Resolve_Playback_Requires_Session_And_Known_Quality()
    {
        var called = false;
        HttpFetch fetch = (_, _) =>
        {
            called = true;
            return Task.FromResult(Success());
        };
        var anonymous = new MusicClient(null, fetch);
        var sessionError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => anonymous.ResolvePlayback("song"));
        Assert.Contains("需要音乐会话", sessionError.Message);
        Assert.False(called);

        var (client, captured, _) = CaptureClient(Session("SESSION"));
        var qualityError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.ResolvePlayback("song", "lossless-flac"));
        Assert.Contains("不支持的音质", qualityError.Message);
        var emptyError = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ResolvePlayback(" "));
        Assert.Contains("播放需要真实歌曲 ID", emptyError.Message);
        await client.ResolvePlayback("song", "lossless");
        var body = JsonDocument.Parse(captured[0].Body!).RootElement;
        Assert.Equal("song", body.GetProperty("contentCode").GetString());
        Assert.Equal("1", body.GetProperty("contentType").GetString());
        Assert.Equal("3", body.GetProperty("qualityType").GetString());
        Assert.Matches("token=SESSION$", captured[0].Authorization);
    }

    [Fact]
    public async Task Chart_Detail_Is_Anonymous_Get_With_Chart_Id()
    {
        var (client, captured, _) = CaptureClient();
        await client.ChartDetail("chart1", 0, 50);
        var request = Assert.Single(captured);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/music-operation-service/v1/service/chart/detail/bychartid", request.Url.AbsolutePath);
        Assert.Equal("chart1", QueryValue(request.Url, "chartID"));
        Assert.Equal("0", QueryValue(request.Url, "start"));
        Assert.Equal("50", QueryValue(request.Url, "limit"));
        Assert.DoesNotContain("token=", request.Authorization);
    }

    [Fact]
    public async Task Send_Disposes_HttpResponseMessage_And_Respects_ThirdParty_Flag_For_Cached_Lyrics()
    {
        var disposed = false;
        HttpFetch trackingFetch = (_, _) =>
        {
            var response = Success();
            response.Content = new TrackingContent("{\"result\":{\"resultCode\":\"000000\"}}", () => disposed = true);
            return Task.FromResult(response);
        };
        var client = new MusicClient(null, trackingFetch);
        await client.Search("x");
        Assert.True(disposed);

        var tempDir = TestPaths.CreateTempDirectory("music-service-lyrics");
        try
        {
            var cache = new LyricsCache(tempDir);
            await cache.WriteCachedAsync(
                "track-kugou",
                new LyricsDoc(true, [new LyricLine(1000, "外部歌词")], "kugou"));
            await cache.WriteCachedAsync(
                "track-huawei",
                new LyricsDoc(true, [new LyricLine(1000, "官方歌词")], "huawei"));

            var service = new MusicService(
                () => Session("SESSION"),
                () => false,
                () => false,
                () => 1,
                epoch => epoch == 1,
                _ => null,
                tempDir,
                (_, _) => Task.FromResult(Success()));

            var thirdPartyOff = await service.GetLyricsAsync(new LyricsInput("track-kugou"), thirdParty: false);
            Assert.True(thirdPartyOff.Ok);
            Assert.Empty(thirdPartyOff.Value!.Lines);

            var official = await service.GetLyricsAsync(new LyricsInput("track-huawei"), thirdParty: false);
            Assert.True(official.Ok);
            Assert.Equal("官方歌词", Assert.Single(official.Value!.Lines).Text);

            var thirdPartyOn = await service.GetLyricsAsync(new LyricsInput("track-kugou"), thirdParty: true);
            Assert.True(thirdPartyOn.Ok);
            Assert.Equal("外部歌词", Assert.Single(thirdPartyOn.Value!.Lines).Text);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task Daily_Recommend_Requires_Session_And_Sends_Device_Header_And_Payload()
    {
        var anonymous = new MusicClient(null, (_, _) => Task.FromResult(Success()));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => anonymous.DailyRecommend());
        Assert.Contains("需要音乐会话", error.Message);

        var unbound = new MusicClient(Session("SESSION", "SNS123"), (_, _) => Task.FromResult(Success()));
        var unboundError = await Assert.ThrowsAsync<InvalidOperationException>(() => unbound.DailyRecommend());
        Assert.Contains("设备标识", unboundError.Message);

        var boundSession = new MusicSession("SESSION", "SNS123", null, null, "dev-abc123");
        var (client, captured, _) = CaptureClient(boundSession);
        await client.DailyRecommend();
        var request = Assert.Single(captured);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/music-recommend-service/v1/service/recommend/querydaily", request.Url.AbsolutePath);
        Assert.Matches("token=SESSION$", request.Authorization);
        Assert.Equal("dev-abc123;type=3", request.DeviceId);
        Assert.Equal("12.11.30.300", request.ClientVersion);
        var body = JsonDocument.Parse(request.Body!).RootElement;
        Assert.Equal(1, body.GetProperty("rcmScenario").GetInt32());
        Assert.Equal(1, body.GetProperty("scenario").GetInt32());
        Assert.Equal(1, body.GetProperty("termType").GetInt32());

        await client.DailyRecommend(MusicClient.DailyRecommendVersion15);
        Assert.Equal("15.0.0.300", captured[1].ClientVersion);
    }

    [Fact]
    public async Task Private_Fm_Requires_Bound_Session_And_Sends_Scenario_And_Feedback()
    {
        var anonymous = new MusicClient(null, (_, _) => Task.FromResult(Success()));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => anonymous.PrivateFm());
        Assert.Contains("需要音乐会话", error.Message);

        var unbound = new MusicClient(Session("SESSION", "SNS123"), (_, _) => Task.FromResult(Success()));
        var unboundError = await Assert.ThrowsAsync<InvalidOperationException>(() => unbound.PrivateFm());
        Assert.Contains("设备标识", unboundError.Message);

        var boundSession = new MusicSession("SESSION", "SNS123", null, null, "dev-fm01");
        var (client, captured, _) = CaptureClient(boundSession);
        await client.PrivateFm(initial: true);
        await client.PrivateFm(
            initial: false,
            feedback: new PrivateFmFeedback(
                Play: ["s1", "s1", "  "],
                Collect: ["s2"],
                Dislike: ["s3"]));

        Assert.Equal(2, captured.Count);
        var first = captured[0];
        Assert.Equal(HttpMethod.Post, first.Method);
        Assert.Equal("/music-recommend-service/v1/service/recommend/privatefm", first.Url.AbsolutePath);
        Assert.Equal("dev-fm01;type=3", first.DeviceId);
        Assert.Equal("12.11.30.300", first.ClientVersion);
        var firstBody = JsonDocument.Parse(first.Body!).RootElement;
        Assert.Equal("21", firstBody.GetProperty("rcmScenario").GetString());
        Assert.False(firstBody.TryGetProperty("rcmMode", out _));
        var firstRef = JsonDocument.Parse(firstBody.GetProperty("refInfo").GetString()!).RootElement;
        Assert.Empty(firstRef.GetProperty("play").EnumerateArray());

        var second = captured[1];
        var secondBody = JsonDocument.Parse(second.Body!).RootElement;
        Assert.Equal("16", secondBody.GetProperty("rcmScenario").GetString());
        Assert.Equal("3", secondBody.GetProperty("rcmMode").GetString());
        var secondRef = JsonDocument.Parse(secondBody.GetProperty("refInfo").GetString()!).RootElement;
        Assert.Equal(["s1"], secondRef.GetProperty("play").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(["s2"], secondRef.GetProperty("collect").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(["s3"], secondRef.GetProperty("dislike").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    private sealed class TrackingContent(string body, Action onDisposed)
        : StringContent(body, Encoding.UTF8, "application/json")
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                onDisposed();
            }

            base.Dispose(disposing);
        }
    }
}
