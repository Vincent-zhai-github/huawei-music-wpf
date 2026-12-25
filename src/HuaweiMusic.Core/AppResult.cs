namespace HuaweiMusic.Core;

public enum ErrorKind
{
    Auth,
    Permission,
    Network,
    Unsupported,
    Invalid,
    Unknown,
}

public enum WriteErrorKind
{
    Permission,
    Unknown,
}

public sealed class WriteOutcomeException(string message, WriteErrorKind kind = WriteErrorKind.Unknown)
    : Exception(message)
{
    public WriteErrorKind Kind { get; } = kind;
}

public sealed record AppError(ErrorKind Kind, string Message, bool Retryable, string? Code = null);

public sealed record Result<T>(T? Value, AppError? Error)
{
    public bool Ok => Error == null;

    public static Result<T> Success(T value) => new(value, null);

    public static Result<T> Failure(AppError error) => new(default, error);
}

public static class AppResult
{
    public static AppError ErrorFrom(Exception error, string fallback = "操作未完成")
    {
        var message = error.Message;
        if (error is WriteOutcomeException write)
        {
            var kind = write.Kind == WriteErrorKind.Permission ? ErrorKind.Permission : ErrorKind.Unknown;
            return new AppError(kind, message, false);
        }

        var lower = message.ToLowerInvariant();
        if (lower.Contains("网络") || lower.Contains("network") || lower.Contains("fetch"))
        {
            return new AppError(ErrorKind.Network, "网络请求失败，请检查连接后重试。", true);
        }

        if (message.Contains("需要音乐会话") || message.Contains("请先登录华为音乐") || message.Contains("音乐会话缺少"))
        {
            return new AppError(ErrorKind.Auth, message, false);
        }

        return new AppError(ErrorKind.Unknown, message, true);
    }
}
