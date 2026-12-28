using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HuaweiMusic.Core;

public sealed class MusicClient
{
    private static readonly Dictionary<string, Quality> QualityNames = new(StringComparer.Ordinal)
    {
        ["standard"] = Quality.Standard,
        ["hq"] = Quality.Hq,
        ["lossless"] = Quality.Lossless,
        ["ultra"] = Quality.Ultra,
    };

    private static readonly IReadOnlyList<string> DefaultContentTypes = ["1"];

    private readonly MusicSession? _session;

    private readonly HttpFetch? _fetch;

    public MusicClient(MusicSession? session = null, HttpFetch? fetch = null)
    {
        _session = session;
        _fetch = fetch;
    }

    public Task<JsonElement> Search(
        string? query, int start = 0, int limit = 20, CancellationToken cancellationToken = default)
    {
        if (query == null || query.Trim().Length == 0)
        {
            throw new InvalidOperationException("搜索词不能为空");
        }

        var word = query.Trim();
        if (word.Length > 80)
        {
            word = word[..80];
        }

        return SendAsync(
            "/music-search-service/v10/service/fuzzysearch",
            new
            {
                contentType = "1",
                correct = "1",
                queryWord = word,
                start = start.ToString(CultureInfo.InvariantCulture),
                limit = limit.ToString(CultureInfo.InvariantCulture),
            },
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> PublicPlaylist(
        string? id, int start = 0, int limit = 20, CancellationToken cancellationToken = default)
    {
        return SendAsync(
            "/music-operation-service/v2/service/musiclist/detail/bymusiclistid",
            new
            {
                musicListID = AsId(id, "歌单 ID"),
                copyrightSwitch = "1",
                start,
                limit = limit.ToString(CultureInfo.InvariantCulture),
            },
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> Favorites(
        int start = 0, int limit = 20, IReadOnlyList<string>? contentTypes = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(_session?.SnsUserID))
        {
            throw new InvalidOperationException("音乐会话缺少 SNS 用户标识");
        }

        return SendAsync(
            "/music-userbehavior-service/v3/service/favorite/simple/all",
            new
            {
                targetSnsUserID = _session!.SnsUserID,
                start,
                limit,
                contentTypes = contentTypes ?? DefaultContentTypes,
            },
            authenticated: true,
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> Library(
        int start = 0, int limit = 50, CancellationToken cancellationToken = default)
    {
        return Favorites(start, limit, ["1", "4", "5", "7"], cancellationToken);
    }

    public Task<JsonElement> PlaylistDetail(
        string? playListID, int start = 0, int limit = 20, CancellationToken cancellationToken = default)
    {
        if (playListID == null || playListID.Trim().Length == 0)
        {
            throw new InvalidOperationException("指定歌单详情需要真实 playListID；不是歌单列表接口");
        }

        return SendAsync(
            "/music-userbehavior-service/v1/service/playlist/detail/all",
            new { start, limit, playListID = playListID.Trim() },
            get: true,
            authenticated: true,
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> ChartDetail(
        string? chartId, int start = 0, int limit = 20, CancellationToken cancellationToken = default)
    {
        return SendAsync(
            "/music-operation-service/v1/service/chart/detail/bychartid",
            new { chartID = AsId(chartId, "榜单 ID"), start, limit },
            get: true,
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> Recent(CancellationToken cancellationToken = default)
    {
        return SendAsync(
            "/music-userbehavior-service/v1/service/recentlyplayed/query",
            new { contentType = "1" },
            get: true,
            authenticated: true,
            cancellationToken: cancellationToken);
    }

    public const string DailyRecommendVersion12 = "12.11.30.300";
    public const string DailyRecommendVersion15 = "15.0.0.300";

    public static string NormalizeDailyRecommendVersion(string? clientVersion)
    {
        return string.Equals(clientVersion?.Trim(), DailyRecommendVersion15, StringComparison.Ordinal)
            ? DailyRecommendVersion15
            : DailyRecommendVersion12;
    }

    public Task<JsonElement> DailyRecommend(
        string? clientVersion = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(_session?.Token))
        {
            throw new InvalidOperationException("此操作需要音乐会话");
        }

        if (string.IsNullOrWhiteSpace(_session.DeviceId))
        {
            throw new InvalidOperationException("当前登录会话未绑定设备标识，请重新登录以同步个人每日 30 首。");
        }

        var extraHeaders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["x-client-version"] = NormalizeDailyRecommendVersion(clientVersion),
        };
        return SendAsync(
            "/music-recommend-service/v1/service/recommend/querydaily",
            new { rcmScenario = 1, scenario = 1, termType = 1 },
            authenticated: true,
            stage: "每日推荐",
            extraHeaders: extraHeaders,
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> PrivateFm(
        bool initial = true,
        PrivateFmFeedback? feedback = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(_session?.Token))
        {
            throw new InvalidOperationException("此操作需要音乐会话");
        }

        if (string.IsNullOrWhiteSpace(_session.DeviceId))
        {
            throw new InvalidOperationException("当前登录会话未绑定设备标识，请重新登录以同步现在就听推荐。");
        }

        var refInfo = JsonSerializer.Serialize(new
        {
            download = SanitizeFeedbackIds(feedback?.Download),
            share = SanitizeFeedbackIds(feedback?.Share),
            dislike = SanitizeFeedbackIds(feedback?.Dislike),
            collect = SanitizeFeedbackIds(feedback?.Collect),
            cancel = SanitizeFeedbackIds(feedback?.Cancel),
            play = SanitizeFeedbackIds(feedback?.Play),
        }, CoreJson.Options);
        var extraHeaders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["x-client-version"] = "12.11.30.300",
        };
        return SendAsync(
            "/music-recommend-service/v1/service/recommend/privatefm",
            new
            {
                rcmMode = initial ? null : "3",
                rcmScenario = initial ? "21" : "16",
                refInfo,
            },
            authenticated: true,
            stage: "现在就听",
            extraHeaders: extraHeaders,
            cancellationToken: cancellationToken);
    }

    private static string[] SanitizeFeedbackIds(IReadOnlyList<string>? ids)
    {
        if (ids == null || ids.Count == 0)
        {
            return Array.Empty<string>();
        }

        return ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Where(id => id.Length <= 200)
            .Distinct(StringComparer.Ordinal)
            .TakeLast(30)
            .ToArray();
    }

    public Task<JsonElement> OperationPage(
        int pageType, bool hasRecommend = false, CancellationToken cancellationToken = default)
    {
        if (pageType <= 0)
        {
            throw new InvalidOperationException("运营页类型无效");
        }

        return SendAsync(
            "/music-operation-service/v1/service/page/detail/all",
            new
            {
                pageType = pageType.ToString(CultureInfo.InvariantCulture),
                hasRecommend = hasRecommend ? "1" : "0",
            },
            get: true,
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> Album(
        string? id, int start = 0, int limit = 50, CancellationToken cancellationToken = default)
    {
        return SendAsync(
            "/music-metacontent-service/v1/service/album/detail/byalbumcode",
            new { albumCode = AsId(id, "专辑 ID"), start, limit },
            get: true,
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> Artist(
        string? id, int songNum = 20, int albumNum = 20, CancellationToken cancellationToken = default)
    {
        return SendAsync(
            "/music-metacontent-service/v2/service/artist/detail/byartistcode",
            new { artistCode = AsId(id, "歌手 ID"), songNum, albumNum },
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> FavoriteExist(string? contentID, CancellationToken cancellationToken = default)
    {
        return SendAsync(
            "/music-userbehavior-service/v1/service/favorite/simple/exist",
            new { contentType = "1", contentID = AsId(contentID, "歌曲 ID") },
            get: true,
            authenticated: true,
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> SetFavorite(
        string? contentID, bool favorite, CancellationToken cancellationToken = default)
    {
        var action = favorite ? "create" : "delete";
        return SendAsync(
            $"/music-userbehavior-service/v1/service/favorite/{action}",
            new { contentType = "1", contentID = AsId(contentID, "歌曲 ID") },
            authenticated: true,
            retry: false,
            stage: "收藏操作",
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> CreatePlaylist(
        string? name, IReadOnlyList<string>? songCodes, string? createTime,
        CancellationToken cancellationToken = default)
    {
        if (name == null || name.Trim().Length == 0 || name.Trim().Length > 60)
        {
            throw new InvalidOperationException("歌单名称需为 1-60 个字符");
        }

        var codes = (songCodes ?? []).Select(code => AsId(code, "歌曲 ID")).ToList();
        if (codes.Count == 0)
        {
            throw new InvalidOperationException("首版创建歌单至少需要一首歌曲");
        }

        if (codes.Count > 200)
        {
            throw new InvalidOperationException("一次创建的歌曲过多");
        }

        if (createTime == null || !Regex.IsMatch(createTime, "^\\d{14}$"))
        {
            throw new InvalidOperationException("创建时间需要 UTC yyyyMMddHHmmss");
        }

        return SendAsync(
            "/music-userbehavior-service/v1/service/playlist/create",
            new { createTime, playListName = name.Trim(), songCodes = codes, shareFlag = "0" },
            authenticated: true,
            retry: false,
            stage: "创建歌单",
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> UpdatePlaylistDescription(
        string? id, string? description, CancellationToken cancellationToken = default)
    {
        if (description == null || description.Length > 200)
        {
            throw new InvalidOperationException("简介不能超过 200 个字符");
        }

        return SendAsync(
            "/music-userbehavior-service/v1/service/playlist/update",
            new { actionType = "1", listDesc = description, playListID = AsId(id, "歌单 ID") },
            authenticated: true,
            retry: false,
            stage: "修改歌单简介",
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> DeletePlaylist(string? id, CancellationToken cancellationToken = default)
    {
        return SendAsync(
            "/music-userbehavior-service/v1/service/playlist/delete",
            new { playListID = AsId(id, "歌单 ID") },
            authenticated: true,
            retry: false,
            stage: "删除歌单",
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> CreateRecentPlay(
        IReadOnlyList<RecentPlayEntry>? infos, CancellationToken cancellationToken = default)
    {
        var list = infos ?? [];
        if (list.Count == 0 || list.Count > 20)
        {
            throw new InvalidOperationException("播放历史上报需要 1-20 条记录");
        }

        foreach (var entry in list)
        {
            if (entry.ContentCode == null || entry.ContentCode.Trim().Length == 0)
            {
                throw new InvalidOperationException("播放历史上报缺少歌曲 ID");
            }

            if (entry.ContentType == null || entry.ContentType.Length == 0)
            {
                throw new InvalidOperationException("播放历史上报缺少内容类型");
            }

            if (entry.Duration == null || !double.IsFinite(entry.Duration.Value)
                || entry.Duration.Value < 0 || entry.Duration.Value > 24 * 3600)
            {
                throw new InvalidOperationException("播放时长无效");
            }

            if (entry.CreateTime == null || !Regex.IsMatch(entry.CreateTime, "^\\d{14}$"))
            {
                throw new InvalidOperationException("上报时间需要 UTC yyyyMMddHHmmss");
            }
        }

        return SendAsync(
            "/music-userbehavior-service/v1/service/recentlyplayed/create",
            new { createRecentPlayInfos = list },
            authenticated: true,
            retry: false,
            stage: "播放历史上报",
            cancellationToken: cancellationToken);
    }

    public Task<JsonElement> ResolvePlayback(
        string? trackId, string quality = "standard", CancellationToken cancellationToken = default)
    {
        if (trackId == null || trackId.Trim().Length == 0)
        {
            throw new InvalidOperationException("播放需要真实歌曲 ID");
        }

        var qualityType = QualityNames.TryGetValue(quality, out var parsed)
            ? Qualities.QualityCodeOf(parsed)
            : null;
        if (qualityType == null)
        {
            throw new InvalidOperationException("不支持的音质");
        }

        return SendAsync(
            "/music-play-service/v3/service/file/bycontentcode",
            new { contentCode = trackId, contentType = "1", qualityType },
            authenticated: true,
            cancellationToken: cancellationToken);
    }

    internal static string AsId(string? value, string label)
    {
        if (value == null || value.Trim().Length == 0 || value.Length > 200)
        {
            throw new InvalidOperationException($"{label}无效");
        }

        return value.Trim();
    }

    private async Task<JsonElement> SendAsync(
        string path,
        object? parameters = null,
        bool get = false,
        bool authenticated = false,
        bool retry = true,
        string stage = "音乐只读请求",
        IReadOnlyDictionary<string, string>? extraHeaders = null,
        CancellationToken cancellationToken = default)
    {
        if (authenticated && string.IsNullOrEmpty(_session?.Token))
        {
            throw new InvalidOperationException("此操作需要音乐会话");
        }

        var url = new Uri(new Uri(AuthProtocol.MusicEndpoint), path);
        var element = parameters == null
            ? default
            : JsonSerializer.SerializeToElement(parameters, CoreJson.Options);
        if (get && element.ValueKind == JsonValueKind.Object)
        {
            url = WithQuery(url, element);
        }

        var attempts = retry ? 2 : 1;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        HttpResponseMessage response;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(get ? HttpMethod.Get : HttpMethod.Post, url);
                var headers = AuthProtocol.MusicHeaders(
                    authenticated ? _session!.Token : null,
                    deviceId: authenticated ? _session!.DeviceId : null);
                foreach (var (name, value) in headers)
                {
                    if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        if (get)
                        {
                            request.Headers.TryAddWithoutValidation(name, value);
                        }

                        continue;
                    }

                    request.Headers.TryAddWithoutValidation(name, value);
                }

                if (extraHeaders != null)
                {
                    foreach (var (name, value) in extraHeaders)
                    {
                        request.Headers.TryAddWithoutValidation(name, value);
                    }
                }

                if (!get)
                {
                    var body = JsonSerializer.Serialize(element, CoreJson.Options);
                    request.Content = new StringContent(body, Encoding.UTF8);
                    request.Content.Headers.Remove("Content-Type");
                    request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
                }

                response = await (_fetch ?? HttpTransport.Default)(request, timeout.Token);
                break;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
                if (attempt == attempts - 1 || timeout.IsCancellationRequested)
                {
                    throw new InvalidOperationException(
                        retry ? "音乐只读请求网络失败" : $"{stage}网络失败", error);
                }

                await Task.Delay(250, timeout.Token);
            }
        }

        using (response)
        {
            JsonElement data;
            try
            {
                var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
                using var document = JsonDocument.Parse(bytes);
                data = document.RootElement.Clone();
            }
            catch (OperationCanceledException error)
            {
                throw new InvalidOperationException(
                    retry ? "音乐只读请求网络失败" : $"{stage}网络失败", error);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                throw new ProviderException(stage, (int)response.StatusCode);
            }

            if (!response.IsSuccessStatusCode || FailedResultCode(data))
            {
                throw new ProviderException(stage, (int)response.StatusCode, data);
            }

            return data;
        }
    }

    private static bool FailedResultCode(in JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("result", out var result)
            || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("resultCode", out var code))
        {
            return true;
        }

        return !(code.ValueKind == JsonValueKind.String && code.GetString() == "000000");
    }

    private static Uri WithQuery(Uri url, in JsonElement parameters)
    {
        var query = string.Join('&', parameters.EnumerateObject().Select(property =>
            $"{EncodeQuery(property.Name)}={EncodeQuery(StringifyQueryValue(property.Value))}"));
        return new UriBuilder(url) { Query = query }.Uri;
    }

    private static string StringifyQueryValue(in JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? "",
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    private static string EncodeQuery(string value)
    {
        return Uri.EscapeDataString(value).Replace("%20", "+");
    }
}
