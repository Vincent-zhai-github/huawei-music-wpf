namespace HuaweiMusic.Core;

public static class LoginFlow
{
    public const string LoadFailureMessage = "无法打开华为官方登录页面，请检查网络或代理后重试。";

    public static Task<string> LoginLoadFailure(LoginCallback callback)
    {
        return callback.Settled
            ? callback.Promise
            : Task.FromException<string>(new InvalidOperationException(LoadFailureMessage));
    }

    public static async Task<string?> WaitForLoginPage(Func<Task> loadPage, LoginCallback callback)
    {
        var loadCompleted = LoadOutcome(loadPage);
        var settled = await Task.WhenAny(loadCompleted, callback.Promise).ConfigureAwait(false);
        if (settled != loadCompleted)
        {
            return await callback.Promise.ConfigureAwait(false);
        }

        return loadCompleted.Result
            ? await LoginLoadFailure(callback).ConfigureAwait(false)
            : null;
    }

    public static async Task PrepareLoginPage(
        Func<Task> configure, Action show, Func<Task> load, LoginCallback callback)
    {
        await configure().ConfigureAwait(false);
        if (callback.Settled)
        {
            await callback.Promise.ConfigureAwait(false);
            return;
        }

        show();
        await load().ConfigureAwait(false);
    }

    private static async Task<bool> LoadOutcome(Func<Task> loadPage)
    {
        try
        {
            await loadPage().ConfigureAwait(false);
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
