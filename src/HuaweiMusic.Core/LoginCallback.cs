namespace HuaweiMusic.Core;

public sealed class LoginCallback
{
    private readonly TaskCompletionSource<string> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly LoginAttempt _attempt;

    private bool _settled;

    public LoginCallback(LoginAttempt attempt) => _attempt = attempt;

    public bool Settled => _settled;

    public Task<string> Promise => _completion.Task;

    public bool Accept(string url, long? now = null)
    {
        if (_settled || !AuthProtocol.IsCallback(url, _attempt))
        {
            return false;
        }

        _settled = true;
        try
        {
            _completion.SetResult(AuthProtocol.ConsumeCallback(url, _attempt, now));
        }
        catch (Exception error)
        {
            _completion.SetException(error);
        }

        return true;
    }

    public bool Reject(Exception error)
    {
        if (_settled)
        {
            return false;
        }

        _settled = true;
        _completion.SetException(error);
        return true;
    }
}
