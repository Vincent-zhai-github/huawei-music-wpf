using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

public class AuthTests
{
    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        return new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }

    private static HttpResponseMessage JsonOf(object payload, HttpStatusCode status = HttpStatusCode.OK)
    {
        return Json(JsonSerializer.Serialize(payload), status);
    }

    private static Dictionary<string, string> QueryOf(string url)
    {
        var query = new Uri(url).Query.TrimStart('?');
        return query
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => segment.Split('=', 2))
            .ToDictionary(
                parts => Uri.UnescapeDataString(parts[0]),
                parts => parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
    }

    private static async Task<Dictionary<string, string>> FormOf(HttpRequestMessage request)
    {
        var body = await request.Content!.ReadAsStringAsync();
        return body
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => segment.Split('=', 2))
            .ToDictionary(
                parts => Uri.UnescapeDataString(parts[0].Replace("+", " ")),
                parts => Uri.UnescapeDataString(parts[1].Replace("+", " ")));
    }

    private static string CallbackUrl(LoginAttempt attempt, string extra = "")
    {
        return $"{attempt.RedirectUri}?code=test-code&state={attempt.State}{extra}";
    }

    [Fact]
    public void Challenge_Matches_Rfc7636_Vector()
    {
        Assert.Equal(
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            AuthProtocol.ChallengeFor("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void Attempts_Are_Random_With_Minimal_Scope_And_S256()
    {
        var a = AuthProtocol.CreateAttempt();
        var b = AuthProtocol.CreateAttempt();
        Assert.NotEqual(a.State, b.State);
        Assert.NotEqual(a.Verifier, b.Verifier);
        var query = QueryOf(a.AuthorizeUrl);
        Assert.Equal("openid+profile", query["scope"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal(AuthProtocol.ChallengeFor(a.Verifier), query["code_challenge"]);
        Assert.Equal("offline", query["access_type"]);
        Assert.Equal(AuthProtocol.ResearchClient.ClientId, query["client_id"]);
        Assert.Equal(AuthProtocol.ResearchClient.RedirectUri, query["redirect_uri"]);
        Assert.Equal(AuthProtocol.AuthorizeEndpoint, new Uri(a.AuthorizeUrl).GetLeftPart(UriPartial.Path));
    }

    [Fact]
    public void Callback_Requires_Exact_Destination()
    {
        var attempt = AuthProtocol.CreateAttempt();
        Assert.True(AuthProtocol.IsCallback(CallbackUrl(attempt), attempt));
        foreach (var url in new[]
        {
            "hms://redirect_uri.evil/?code=x",
            "https://redirect_uri?code=x",
            "hms://redirect_uri/other?code=x",
            "hms://user@redirect_uri?code=x",
            "hms://redirect_uri?code=x#fragment",
        })
        {
            Assert.False(AuthProtocol.IsCallback(url, attempt), url);
        }
    }

    [Fact]
    public void Login_Allowlist_Rejects_Credentials_Ports_And_Lookalike_Hosts()
    {
        foreach (var host in new[]
        {
            "oauth-login.platform.hicloud.com",
            "id1.cloud.huawei.com",
            "oauth-login.cloud.huawei.com",
            "account.huawei.com",
            "consumer.huawei.com",
        })
        {
            Assert.True(AuthProtocol.IsAllowedLoginUrl($"https://{host}/path"), host);
        }

        foreach (var url in new[]
        {
            "http://account.huawei.com/",
            "https://attacker@account.huawei.com/",
            "https://account.huawei.com:444/",
            "https://account.huawei.com.attacker.invalid/",
            "https://sub.account.huawei.com/",
            "https://account-huawei.com/",
            "javascript:alert(1)",
        })
        {
            Assert.False(AuthProtocol.IsAllowedLoginUrl(url), url);
        }
    }

    [Fact]
    public void Cas_Regional_Callback_Is_Intermediate_Page_Not_Oauth_Completion()
    {
        var attempt = AuthProtocol.CreateAttempt();
        var query = QueryOf(attempt.AuthorizeUrl);
        var service = "https://oauth-login1.cloud.huawei.com:443/oauth2/v3/loginCallback"
            + $"?client_id={query["client_id"]}"
            + $"&redirect_uri={Uri.EscapeDataString(query["redirect_uri"])}"
            + $"&state={query["state"]}"
            + $"&code_challenge={query["code_challenge"]}"
            + "&code_challenge_method=S256&ticket=synthetic-cas-ticket";
        Assert.True(AuthProtocol.IsAllowedLoginUrl(service));
        Assert.False(AuthProtocol.IsCallback(service, attempt));
        Assert.False(attempt.Consumed);
        foreach (var url in new[]
        {
            "http://oauth-login1.cloud.huawei.com/oauth2/v3/loginCallback",
            "https://oauth-login1.cloud.huawei.com:444/oauth2/v3/loginCallback",
            "https://user@oauth-login1.cloud.huawei.com/oauth2/v3/loginCallback",
            "https://oauth-login1.cloud.huawei.com.attacker.invalid/oauth2/v3/loginCallback",
            "https://sub.oauth-login1.cloud.huawei.com/oauth2/v3/loginCallback",
            "https://oauth-login2.cloud.huawei.com/oauth2/v3/loginCallback",
            "https://oauth-login1.cloud.huawei.com/not-an-oauth-callback",
            "https://oauth-login1.cloud.huawei.com/oauth2/v3/loginCallback/extra",
        })
        {
            Assert.False(AuthProtocol.IsAllowedLoginUrl(url), url);
        }
    }

    [Fact]
    public void Valid_Callback_Is_Single_Use()
    {
        var attempt = AuthProtocol.CreateAttempt();
        Assert.Equal("test-code", AuthProtocol.ConsumeCallback(CallbackUrl(attempt), attempt));
        var error = Assert.Throws<InvalidOperationException>(
            () => AuthProtocol.ConsumeCallback(CallbackUrl(attempt), attempt));
        Assert.Contains("已使用", error.Message);
    }

    [Fact]
    public void State_Mismatch_And_Duplicates_Are_Rejected()
    {
        var attempt = AuthProtocol.CreateAttempt();
        var mismatch = Assert.Throws<InvalidOperationException>(
            () => AuthProtocol.ConsumeCallback($"{attempt.RedirectUri}?code=x&state=wrong", attempt));
        Assert.Contains("state", mismatch.Message);
        var duplicateCode = Assert.Throws<InvalidOperationException>(
            () => AuthProtocol.ConsumeCallback(CallbackUrl(attempt, "&code=duplicate"), attempt));
        Assert.Contains("重复", duplicateCode.Message);
        var duplicateState = Assert.Throws<InvalidOperationException>(
            () => AuthProtocol.ConsumeCallback(CallbackUrl(attempt, $"&state={attempt.State}"), attempt));
        Assert.Contains("重复", duplicateState.Message);
    }

    [Fact]
    public void Expired_Attempts_And_User_Denial_Are_Rejected()
    {
        var expired = AuthProtocol.CreateAttempt(now: 0);
        var expiredError = Assert.Throws<InvalidOperationException>(
            () => AuthProtocol.ConsumeCallback(CallbackUrl(expired), expired, 600001));
        Assert.Contains("过期", expiredError.Message);
        var denied = AuthProtocol.CreateAttempt();
        var deniedError = Assert.Throws<InvalidOperationException>(
            () => AuthProtocol.ConsumeCallback(
                $"{denied.RedirectUri}?error=access_denied&state={denied.State}", denied));
        Assert.Contains("取消", deniedError.Message);
    }

    [Fact]
    public async Task Code_Exchange_Sends_Pkce_Never_An_Embedded_Client_Secret()
    {
        var attempt = AuthProtocol.CreateAttempt();
        HttpRequestMessage? sent = null;
        HttpFetch fetch = (request, _) =>
        {
            sent = request;
            return Task.FromResult(JsonOf(new { access_token = "private-token" }));
        };
        var tokens = await AuthProtocol.ExchangeCodeAsync("code", attempt, fetch);
        Assert.Equal("private-token", tokens.GetProperty("access_token").GetString());
        var form = await FormOf(sent!);
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal(attempt.ClientId, form["client_id"]);
        Assert.Equal(attempt.RedirectUri, form["redirect_uri"]);
        Assert.Equal("code", form["code"]);
        Assert.Equal(attempt.Verifier, form["code_verifier"]);
        Assert.False(form.ContainsKey("client_secret"));
        Assert.Equal(
            "application/x-www-form-urlencoded",
            sent!.Content!.Headers!.ContentType!.ToString());
    }

    [Fact]
    public async Task Provider_Errors_Omit_Echoed_Secrets()
    {
        HttpFetch fetch = (_, _) => Task.FromResult(JsonOf(
            new
            {
                error = 1101,
                error_description = "private-code private-token",
                sub_error = 20152,
            },
            HttpStatusCode.BadRequest));
        var error = await Assert.ThrowsAsync<ProviderException>(
            () => AuthProtocol.ExchangeCodeAsync("private-code", AuthProtocol.CreateAttempt(), fetch));
        Assert.Equal("1101", error.Code);
        Assert.Equal(20152, error.SubCode!.Value);
        Assert.Equal("授权码兑换失败（HTTP 400）", error.Message);
        Assert.DoesNotContain("private-", error.ToString());
        Assert.DoesNotContain("private-", error.Message);
    }

    [Fact]
    public async Task Music_Session_Exchange_Uses_Account_Token_In_Json_Body()
    {
        HttpRequestMessage? sent = null;
        HttpFetch fetch = (request, _) =>
        {
            sent = request;
            return Task.FromResult(JsonOf(new { result = new { resultCode = "000000" }, token = "music-token" }));
        };
        var session = await AuthProtocol.ExchangeMusicSessionAsync("private-token", fetch);
        var body = await sent!.Content!.ReadAsStringAsync();
        Assert.Equal("private-token", JsonDocument.Parse(body).RootElement.GetProperty("accessToken").GetString());
        Assert.Equal("music-token", session.GetProperty("token").GetString());
        var authorization = sent.Headers.TryGetValues("Authorization", out var values)
            ? string.Join(",", values)
            : "";
        Assert.Matches("^Digest username=app-music-baseline", authorization);
        Assert.DoesNotContain("private-token", authorization);
    }

    [Fact]
    public async Task Music_Errors_Fail_Closed_Even_When_Http_Is_200()
    {
        HttpFetch fetch = (_, _) => Task.FromResult(
            JsonOf(new { result = new { resultCode = "990006" }, token = "ignore" }));
        await Assert.ThrowsAsync<ProviderException>(
            () => AuthProtocol.ExchangeMusicSessionAsync("x", fetch));
    }

    [Fact]
    public async Task Research_Client_Refuses_Embedded_Secret_Without_Network_Request()
    {
        var called = false;
        HttpFetch fetch = (_, _) =>
        {
            called = true;
            throw new HttpRequestException("no network");
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AuthProtocol.RefreshAccessTokenAsync("token", AuthProtocol.ResearchClient, "do-not-use", fetch));
        Assert.Contains("私密应用凭据", error.Message);
        Assert.False(called);
    }

    [Fact]
    public async Task Public_Refresh_Sends_Grant_Without_Secret_And_Preserves_Omitted_Token()
    {
        HttpRequestMessage? sent = null;
        HttpFetch fetch = (request, _) =>
        {
            sent = request;
            return Task.FromResult(JsonOf(new { access_token = "NEW", expires_in = 3600 }));
        };
        var result = await AuthProtocol.RefreshAccessTokenAsync("OLD", AuthProtocol.ResearchClient, null, fetch);
        var form = await FormOf(sent!);
        Assert.Equal("refresh_token", form["grant_type"]);
        Assert.Equal("OLD", form["refresh_token"]);
        Assert.False(form.ContainsKey("client_secret"));
        Assert.Equal("OLD", result.GetProperty("refresh_token").GetString());
    }

    [Fact]
    public async Task Refresh_Token_Rotation_Is_Preserved()
    {
        HttpFetch fetch = (_, _) => Task.FromResult(
            JsonOf(new { access_token = "NEW", refresh_token = "ROTATED" }));
        var result = await AuthProtocol.RefreshAccessTokenAsync("OLD", AuthProtocol.ResearchClient, null, fetch);
        Assert.Equal("ROTATED", result.GetProperty("refresh_token").GetString());
    }

    [Fact]
    public async Task Refresh_Rejection_Reports_Provider_Error_Instead_Of_Success()
    {
        HttpFetch fetch = (_, _) => Task.FromResult(
            JsonOf(new { error = 1101, sub_error = 20171 }, HttpStatusCode.BadRequest));
        await Assert.ThrowsAsync<ProviderException>(
            () => AuthProtocol.RefreshAccessTokenAsync("OLD", AuthProtocol.ResearchClient, null, fetch));
    }

    [Fact]
    public async Task Fetch_User_Profile_Parses_Nickname_And_Avatar_Url()
    {
        HttpRequestMessage? sent = null;
        HttpFetch fetch = (request, _) =>
        {
            sent = request;
            return Task.FromResult(JsonOf(new
            {
                displayName = "音乐旅人",
                headPictureURL = "https://upfile-drcn.platform.hicloud.com/FileServer/image/avatar.jpg",
            }));
        };
        var profile = await AuthProtocol.FetchUserProfileAsync("test-at", fetch);
        Assert.NotNull(profile);
        Assert.Equal("音乐旅人", profile!.Nickname);
        Assert.Equal("https://upfile-drcn.platform.hicloud.com/FileServer/image/avatar.jpg", profile.AvatarUrl);
        Assert.Equal(AuthProtocol.UserInfoEndpoint, sent!.RequestUri!.ToString());
        var form = await FormOf(sent);
        Assert.Equal("test-at", form["access_token"]);
        Assert.Equal("1", form["getNickName"]);
    }

    [Fact]
    public void Id_Token_Profile_Fallback_Decodes_Display_Name_And_Picture()
    {
        var header = AuthProtocol.Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\"}"));
        var payload = AuthProtocol.Base64UrlEncode(Encoding.UTF8.GetBytes(
            "{\"display_name\":\"测试昵称\",\"picture\":\"https://example.com/a.png\"}"));
        using var doc = JsonDocument.Parse(
            JsonSerializer.Serialize(new { id_token = $"{header}.{payload}.sig" }));
        var parsed = AuthProtocol.TryParseProfileFromIdToken(doc.RootElement);
        Assert.NotNull(parsed);
        Assert.Equal("测试昵称", parsed!.Nickname);
        Assert.Equal("https://example.com/a.png", parsed.AvatarUrl);

        var merged = AuthProtocol.MergeProfiles(new UserProfile("优先昵称", null), parsed);
        Assert.Equal(new UserProfile("优先昵称", "https://example.com/a.png"), merged);
    }
}
