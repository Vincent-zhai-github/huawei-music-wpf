namespace HuaweiMusic.Core.Tests;

public sealed class AppResultTests
{
    [Fact]
    public void NetworkErrorsRemainRetryableAndAreNotTreatedAsExpiredSession()
    {
        var error = AppResult.ErrorFrom(new Exception("音乐只读请求网络失败"));
        Assert.Equal(ErrorKind.Network, error.Kind);
        Assert.True(error.Retryable);
        Assert.Equal("网络请求失败，请检查连接后重试。", error.Message);
    }

    [Fact]
    public void UnknownProviderHttpFailuresDoNotImplyAuthenticationFailure()
    {
        var error = AppResult.ErrorFrom(new Exception("音乐只读请求失败（HTTP 400）"));
        Assert.Equal(ErrorKind.Unknown, error.Kind);
        Assert.True(error.Retryable);
    }

    [Fact]
    public void OnlyExplicitMissingSessionErrorIsClassifiedAsAuthentication()
    {
        var error = AppResult.ErrorFrom(new Exception("此操作需要音乐会话"));
        Assert.Equal(ErrorKind.Auth, error.Kind);
        Assert.False(error.Retryable);
        Assert.Equal("此操作需要音乐会话", error.Message);
    }

    [Fact]
    public void LoginCancellationAndTimeoutDoNotImplyExpiredMusicSession()
    {
        string[] messages =
        [
            "登录窗口已关闭",
            "登录等待超时，请重新发起",
            "用户取消授权或授权服务拒绝请求",
        ];
        foreach (var message in messages)
        {
            var error = AppResult.ErrorFrom(new Exception(message));
            Assert.Equal(ErrorKind.Unknown, error.Kind);
            Assert.True(error.Retryable);
        }
    }

    [Fact]
    public void WriteOutcomeErrorsMapTheirKindAndNeverRetry()
    {
        var permission = AppResult.ErrorFrom(new WriteOutcomeException("只能修改当前账号中已确认的自建歌单。", WriteErrorKind.Permission));
        Assert.Equal(ErrorKind.Permission, permission.Kind);
        Assert.False(permission.Retryable);
        var unknown = AppResult.ErrorFrom(new WriteOutcomeException("收藏结果待确认；请刷新核对，不要重复提交。"));
        Assert.Equal(ErrorKind.Unknown, unknown.Kind);
        Assert.False(unknown.Retryable);
    }
}
