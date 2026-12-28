using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HuaweiMusic.Core;

public delegate Task<HttpResponseMessage> HttpFetch(HttpRequestMessage request, CancellationToken cancellationToken);

public sealed record ResearchClientConfig(string ClientId, string RedirectUri, IReadOnlyList<string> Scopes);

public sealed class LoginAttempt(
    string clientId,
    string redirectUri,
    IReadOnlyList<string> scopes,
    string verifier,
    string state,
    long createdAt,
    string authorizeUrl)
{
    public string ClientId { get; } = clientId;

    public string RedirectUri { get; } = redirectUri;

    public IReadOnlyList<string> Scopes { get; } = scopes;

    public string Verifier { get; } = verifier;

    public string State { get; } = state;

    public long CreatedAt { get; } = createdAt;

    public string AuthorizeUrl { get; } = authorizeUrl;

    public bool Consumed { get; set; }
}

public sealed class ProviderException(string stage, int status, in JsonElement data = default)
    : Exception($"{stage}失败（HTTP {status}）")
{
    public string Stage { get; } = stage;

    public int Status { get; } = status;

    public string Code { get; } = AuthProtocol.SanitizeCode(AuthProtocol.CodeOf(data));

    public double? SubCode { get; } = AuthProtocol.SubCodeOf(data);

    public string? Description { get; } = AuthProtocol.DescriptionOf(data);
}

public static class HttpTransport
{
    private static readonly Lazy<HttpFetch> DefaultFetch = new(CreateDefault);

    public static HttpFetch Default => DefaultFetch.Value;

    private static HttpFetch CreateDefault()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        return (request, cancellationToken) => SendAsync(client, request, cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect)
        {
            response.Dispose();
            throw new HttpRequestException("重定向已被拒绝");
        }

        return response;
    }
}

public static class AuthProtocol
{
    public const string AuthorizeEndpoint = "https://oauth-login.platform.hicloud.com/oauth2/v3/authorize";
    public const string TokenEndpoint = "https://oauth-login.cloud.huawei.com/oauth2/v3/token";
    public const string UserInfoEndpoint = "https://account.cloud.huawei.com/rest.php?nsp_svc=GOpen.User.getInfo";
    public const string MusicEndpoint = "https://api-drcn.music.dbankcloud.cn";

    public static readonly ResearchClientConfig ResearchClient = new("101444301", "hms://redirect_uri", ["openid", "profile"]);

    private static readonly IReadOnlyDictionary<string, string> FormHeaders = new Dictionary<string, string>
    {
        ["Content-Type"] = "application/x-www-form-urlencoded",
    };

    private static readonly HashSet<string> LoginHosts = new(StringComparer.Ordinal)
    {
        "oauth-login.platform.hicloud.com",
        "id1.cloud.huawei.com",
        "oauth-login.cloud.huawei.com",
        "account.huawei.com",
        "consumer.huawei.com",
    };

    public static string Base64UrlEncode(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string ChallengeFor(string verifier)
    {
        return Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));
    }

    public static LoginAttempt CreateAttempt(
        ResearchClientConfig? config = null, long? now = null, bool silentPromptNone = false)
    {
        config ??= ResearchClient;
        var at = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var verifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var state = Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var parts = new List<string>(11)
        {
            $"client_id={EncodeForm(config.ClientId)}",
            $"redirect_uri={EncodeForm(config.RedirectUri)}",
            "response_type=code",
            "access_type=offline",
            $"scope={EncodeForm(string.Join(' ', config.Scopes))}",
            $"state={EncodeForm(state)}",
            $"code_challenge={EncodeForm(ChallengeFor(verifier))}",
            "code_challenge_method=S256",
            "countryCode=cn",
            "ui_locales=zh-cn",
        };
        if (silentPromptNone)
        {
            parts.Add("prompt=none");
        }

        var query = string.Join('&', parts);
        return new LoginAttempt(
            config.ClientId, config.RedirectUri, config.Scopes, verifier, state, at, $"{AuthorizeEndpoint}?{query}");
    }

    public static bool IsCallback(string? url, LoginAttempt attempt)
    {
        try
        {
            var actual = new Uri(url!, UriKind.Absolute);
            var expected = new Uri(attempt.RedirectUri, UriKind.Absolute);
            return string.Equals(actual.Scheme, expected.Scheme, StringComparison.OrdinalIgnoreCase)
                && string.Equals(actual.Host, expected.Host, StringComparison.OrdinalIgnoreCase)
                && actual.Port == expected.Port
                && actual.AbsolutePath == expected.AbsolutePath
                && actual.UserInfo.Length == 0
                && actual.Fragment.Length == 0;
        }
        catch (UriFormatException)
        {
            return false;
        }
    }

    public static bool IsAllowedLoginUrl(string? value)
    {
        try
        {
            var url = new Uri(value!, UriKind.Absolute);
            var regionalCallback = string.Equals(url.Host, "oauth-login1.cloud.huawei.com", StringComparison.OrdinalIgnoreCase)
                && url.AbsolutePath == "/oauth2/v3/loginCallback";
            return string.Equals(url.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && (LoginHosts.Contains(url.Host) || regionalCallback)
                && url.UserInfo.Length == 0
                && url.IsDefaultPort;
        }
        catch (UriFormatException)
        {
            return false;
        }
    }

    public static string ConsumeCallback(string url, LoginAttempt attempt, long? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (attempt.Consumed)
        {
            throw new InvalidOperationException("授权回调已使用");
        }

        if (at - attempt.CreatedAt > 10 * 60_000 || at < attempt.CreatedAt)
        {
            throw new InvalidOperationException("授权尝试已过期");
        }

        if (!IsCallback(url, attempt))
        {
            throw new InvalidOperationException("回调地址不匹配");
        }

        var pairs = ParseQueryPairs(new Uri(url).Query);
        if (pairs.Count(pair => pair.Key == "state") > 1
            || pairs.Count(pair => pair.Key == "code") > 1
            || pairs.Count(pair => pair.Key == "error") > 1)
        {
            throw new InvalidOperationException("回调参数重复");
        }

        var state = pairs.FirstOrDefault(pair => pair.Key == "state").Value ?? "";
        var expectedState = Encoding.UTF8.GetBytes(attempt.State);
        var actualState = Encoding.UTF8.GetBytes(state);
        if (actualState.Length != expectedState.Length
            || !CryptographicOperations.FixedTimeEquals(actualState, expectedState))
        {
            throw new InvalidOperationException("OAuth state 不匹配");
        }

        attempt.Consumed = true;
        if (pairs.Any(pair => pair.Key == "error"))
        {
            throw new InvalidOperationException("用户取消授权或授权服务拒绝请求");
        }

        var code = pairs.FirstOrDefault(pair => pair.Key == "code").Value;
        if (string.IsNullOrEmpty(code))
        {
            throw new InvalidOperationException("回调缺少授权码");
        }

        return code;
    }

    public static async Task<JsonElement> ExchangeCodeAsync(
        string code, LoginAttempt attempt, HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var body = FormUrlEncode(
        [
            new KeyValuePair<string, string>("grant_type", "authorization_code"),
            new KeyValuePair<string, string>("client_id", attempt.ClientId),
            new KeyValuePair<string, string>("redirect_uri", attempt.RedirectUri),
            new KeyValuePair<string, string>("code", code),
            new KeyValuePair<string, string>("code_verifier", attempt.Verifier),
        ]);
        var data = await PostAsync(TokenEndpoint, body, FormHeaders, "授权码兑换", fetch, cancellationToken);
        if (!HasNonEmptyString(data, "access_token"))
        {
            throw new InvalidOperationException("响应缺少账号访问令牌");
        }

        return data;
    }

    public static long? ComputeAccessExpiresAt(in JsonElement tokenResponse, long? nowMs = null)
    {
        if (tokenResponse.ValueKind != JsonValueKind.Object
            || !tokenResponse.TryGetProperty("expires_in", out var prop))
        {
            return null;
        }

        double seconds;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var parsed))
        {
            seconds = parsed;
        }
        else if (prop.ValueKind == JsonValueKind.String
            && double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var fromString))
        {
            seconds = fromString;
        }
        else
        {
            return null;
        }

        if (!double.IsFinite(seconds) || seconds <= 0)
        {
            return null;
        }

        var now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var safeSeconds = Math.Max(0, seconds - 60);
        return now + (long)(safeSeconds * 1000);
    }

    public static async Task<JsonElement> RefreshAccessTokenAsync(
        string? refreshToken,
        ResearchClientConfig? config = null,
        string? clientSecret = null,
        HttpFetch? fetch = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            throw new InvalidOperationException("缺少刷新令牌");
        }

        config ??= ResearchClient;
        if (config.ClientId == ResearchClient.ClientId && !string.IsNullOrEmpty(clientSecret))
        {
            throw new InvalidOperationException("研究客户端不接受私密应用凭据");
        }

        var pairs = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "refresh_token"),
            new("client_id", config.ClientId),
            new("refresh_token", refreshToken),
        };
        if (!string.IsNullOrEmpty(clientSecret))
        {
            pairs.Add(new KeyValuePair<string, string>("client_secret", clientSecret));
        }

        var data = await PostAsync(TokenEndpoint, FormUrlEncode(pairs), FormHeaders, "令牌刷新", fetch, cancellationToken);
        if (!HasNonEmptyString(data, "access_token"))
        {
            throw new InvalidOperationException("响应缺少账号访问令牌");
        }

        return WithRefreshTokenFallback(data, refreshToken);
    }

    public static string CreateDeviceId()
    {
        return RandomNumberGenerator.GetHexString(32, lowercase: true);
    }

    public static IReadOnlyDictionary<string, string> MusicHeaders(
        string? token = null, DateTime? now = null, string? deviceId = null)
    {
        var created = (now?.ToUniversalTime() ?? DateTime.UtcNow)
            .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var nonce = Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
        if (!string.IsNullOrEmpty(token) && (token.Contains('\r') || token.Contains('\n') || token.Contains(',')))
        {
            throw new InvalidOperationException("音乐会话令牌格式无效");
        }

        var authorization = $"Digest username=app-music-baseline, nonce={nonce}, created={created}"
            + (string.IsNullOrEmpty(token) ? "" : $", token={token}");
        var headers = new Dictionary<string, string>
        {
            ["Content-Type"] = "application/json",
            ["Authorization"] = authorization,
        };
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            var cleaned = deviceId.Trim();
            if (cleaned.Contains('\r') || cleaned.Contains('\n') || cleaned.Contains(';'))
            {
                throw new InvalidOperationException("设备标识格式无效");
            }

            headers["x-deviceid"] = $"{cleaned};type=3";
        }

        return headers;
    }

    public static async Task<JsonElement> ExchangeMusicSessionAsync(
        string accessToken, HttpFetch? fetch = null, CancellationToken cancellationToken = default, string? deviceId = null)
    {
        var body = JsonSerializer.Serialize(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["accessToken"] = accessToken });
        var data = await PostAsync(
            $"{MusicEndpoint}/music-odpapp-service/v5/service/userinfo/loginex",
            body, MusicHeaders(deviceId: deviceId), "音乐会话兑换", fetch, cancellationToken);
        if (!HasNonEmptyString(data, "token"))
        {
            throw new InvalidOperationException("响应缺少音乐会话令牌");
        }

        return data;
    }

    public static async Task<UserProfile?> FetchUserProfileAsync(
        string accessToken, HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        var body = FormUrlEncode(
        [
            new KeyValuePair<string, string>("access_token", accessToken),
            new KeyValuePair<string, string>("getNickName", "1"),
        ]);
        var data = await PostAsync(UserInfoEndpoint, body, FormHeaders, "获取账号信息", fetch, cancellationToken);
        var nickname = CleanProfileText(FirstNonEmptyProperty(data, "displayName", "nickName", "name"));
        var avatarUrl = CleanAvatarUrl(FirstNonEmptyProperty(data, "headPictureURL", "picture", "avatarUrl"));
        return nickname == null && avatarUrl == null ? null : new UserProfile(nickname, avatarUrl);
    }

    public static UserProfile? TryParseProfileFromIdToken(in JsonElement tokenResponse)
    {
        if (tokenResponse.ValueKind != JsonValueKind.Object
            || !tokenResponse.TryGetProperty("id_token", out var idTokenProp)
            || idTokenProp.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var idToken = idTokenProp.GetString();
        if (string.IsNullOrWhiteSpace(idToken))
        {
            return null;
        }

        var parts = idToken.Split('.');
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1]))
        {
            return null;
        }

        try
        {
            var payloadBytes = Base64UrlDecode(parts[1]);
            using var document = JsonDocument.Parse(payloadBytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var nickname = CleanProfileText(FirstNonEmptyProperty(root, "display_name", "displayName", "name", "nickname"));
            var avatarUrl = CleanAvatarUrl(FirstNonEmptyProperty(root, "picture", "headPictureURL", "avatar"));
            return nickname == null && avatarUrl == null ? null : new UserProfile(nickname, avatarUrl);
        }
        catch
        {
            return null;
        }
    }

    public static UserProfile? MergeProfiles(UserProfile? primary, UserProfile? fallback)
    {
        var nickname = CleanProfileText(primary?.Nickname) ?? CleanProfileText(fallback?.Nickname);
        var avatarUrl = CleanAvatarUrl(primary?.AvatarUrl) ?? CleanAvatarUrl(fallback?.AvatarUrl);
        return nickname == null && avatarUrl == null ? null : new UserProfile(nickname, avatarUrl);
    }

    private static byte[] Base64UrlDecode(string segment)
    {
        var padded = segment.Replace('-', '+').Replace('_', '/');
        var remainder = padded.Length % 4;
        if (remainder == 2)
        {
            padded += "==";
        }
        else if (remainder == 3)
        {
            padded += "=";
        }

        return Convert.FromBase64String(padded);
    }

    private static string? CleanProfileText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = Regex.Replace(raw.Trim(), @"[\r\n\t\p{C}]+", " ");
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static string? CleanAvatarUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? trimmed
            : null;
    }

    internal static string SanitizeCode(string? raw)
    {
        var cleaned = Regex.Replace(raw ?? "unknown", "[^a-zA-Z0-9_-]", "");
        return cleaned.Length <= 40 ? cleaned : cleaned[..40];
    }

    internal static string? CodeOf(in JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return "unknown";
        }

        if (data.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
        {
            return Library.StringOf(error);
        }

        if (data.TryGetProperty("result", out var result)
            && IsTruthy(result)
            && result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("resultCode", out var resultCode)
            && resultCode.ValueKind != JsonValueKind.Null)
        {
            return Library.StringOf(resultCode);
        }

        return "unknown";
    }

    internal static double? SubCodeOf(in JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("sub_error", out var raw)
            || raw.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        double? value = raw.ValueKind switch
        {
            JsonValueKind.Number => ParseJsNumber(raw.GetRawText()),
            JsonValueKind.String => ParseJsNumber(raw.GetString()),
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            _ => null,
        };
        return value != null && double.IsFinite(value.Value) ? value : null;
    }

    internal static string? DescriptionOf(in JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? raw = null;
        if (data.TryGetProperty("result", out var result)
            && result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("resultDesc", out var resultDesc))
        {
            raw = Library.StringOf(resultDesc);
        }

        raw ??= FirstNonEmptyProperty(data, "resultDesc", "error_description", "message", "msg");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = Regex.Replace(raw.Trim(), @"[\r\n\t\p{C}]+", " ");
        return cleaned.Length <= 120 ? cleaned : cleaned[..120];
    }

    private static string? FirstNonEmptyProperty(in JsonElement data, params string[] names)
    {
        foreach (var name in names)
        {
            if (data.TryGetProperty(name, out var prop)
                && prop.ValueKind == JsonValueKind.String
                && prop.GetString() is { Length: > 0 } text)
            {
                return text;
            }
        }

        return null;
    }

    internal static bool IsTruthy(in JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => true,
            JsonValueKind.Array => true,
            JsonValueKind.String => element.GetString() is { Length: > 0 },
            JsonValueKind.Number => element.GetDouble() != 0,
            JsonValueKind.True => true,
            _ => false,
        };
    }

    internal static bool HasNonEmptyString(in JsonElement data, string name)
    {
        return data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 };
    }

    private static async Task<JsonElement> PostAsync(
        string url,
        string body,
        IReadOnlyDictionary<string, string> headers,
        string stage,
        HttpFetch? fetch,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        HttpResponseMessage response;
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            foreach (var (name, value) in headers)
            {
                if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                request.Headers.TryAddWithoutValidation(name, value);
            }

            request.Content = new StringContent(body, Encoding.UTF8);
            if (headers.TryGetValue("Content-Type", out var contentType))
            {
                request.Content.Headers.Remove("Content-Type");
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            response = await (fetch ?? HttpTransport.Default)(request, timeout.Token);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            throw new InvalidOperationException($"{stage}网络请求失败", error);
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
                throw new InvalidOperationException($"{stage}网络请求失败", error);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                throw new ProviderException(stage, (int)response.StatusCode);
            }

            if (!response.IsSuccessStatusCode || HasErrorProperty(data) || ResultCodeFailed(data))
            {
                throw new ProviderException(stage, (int)response.StatusCode, data);
            }

            return data;
        }
    }

    private static bool HasErrorProperty(in JsonElement data)
    {
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("error", out _);
    }

    private static bool ResultCodeFailed(in JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("result", out var result)
            || !IsTruthy(result))
        {
            return false;
        }

        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("resultCode", out var code))
        {
            return true;
        }

        return !string.Equals(Library.StringOf(code), "000000", StringComparison.Ordinal);
    }

    private static JsonElement WithRefreshTokenFallback(JsonElement data, string fallback)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return data;
        }

        JsonObject? node;
        try
        {
            node = JsonSerializer.Deserialize<JsonObject>(data.GetRawText());
        }
        catch (JsonException)
        {
            return data;
        }

        if (node == null)
        {
            return data;
        }

        var kept = node.TryGetPropertyValue("refresh_token", out var current)
            && current is JsonValue value
            && value.TryGetValue<string>(out var text)
            && text.Length > 0;
        if (!kept)
        {
            node["refresh_token"] = fallback;
        }

        return JsonSerializer.SerializeToElement((JsonNode)node);
    }

    private static double? ParseJsNumber(string? raw)
    {
        if (raw == null)
        {
            return null;
        }

        if (raw.Trim().Length == 0)
        {
            return 0;
        }

        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static string FormUrlEncode(IReadOnlyList<KeyValuePair<string, string>> pairs)
    {
        return string.Join('&', pairs.Select(pair => $"{EncodeForm(pair.Key)}={EncodeForm(pair.Value)}"));
    }

    private static string EncodeForm(string value)
    {
        return Uri.EscapeDataString(value).Replace("%20", "+");
    }

    private static List<KeyValuePair<string, string>> ParseQueryPairs(string query)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        var trimmed = query.StartsWith('?') ? query[1..] : query;
        foreach (var segment in trimmed.Split('&'))
        {
            if (segment.Length == 0)
            {
                continue;
            }

            var equals = segment.IndexOf('=');
            string name;
            string value;
            if (equals < 0)
            {
                name = DecodeQuery(segment);
                value = "";
            }
            else
            {
                name = DecodeQuery(segment[..equals]);
                value = DecodeQuery(segment[(equals + 1)..]);
            }

            pairs.Add(new KeyValuePair<string, string>(name, value));
        }

        return pairs;
    }

    private static string DecodeQuery(string raw)
    {
        try
        {
            return Uri.UnescapeDataString(raw.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return raw;
        }
    }
}
