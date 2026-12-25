namespace HuaweiMusic.Core;

public sealed class SessionEpoch
{
    private long _value;

    private bool _transitioning;

    public long Capture() => _value;

    public long Advance() => ++_value;

    public long BeginTransition()
    {
        _transitioning = true;
        return ++_value;
    }

    public long EndTransition()
    {
        var next = ++_value;
        _transitioning = false;
        return next;
    }

    public bool IsTransitioning() => _transitioning;

    public bool IsCurrent(long captured) => !_transitioning && captured == _value;
}
