using System.Threading;

namespace HuaweiMusic.Wpf;

public static class SingleInstance
{
    private const string MutexName = @"Local\HuaweiMusicDesktop.SingleInstance";
    private const string EventName = @"Local\HuaweiMusicDesktop.SingleInstance.Show";

    private static Mutex? _mutex;
    private static EventWaitHandle? _showEvent;

    public static event Action? ShowRequested;

    public static bool Acquire()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
        return first;
    }

    public static void SignalExisting()
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(EventName);
            handle.Set();
        }
        catch
        {
        }
    }

    public static void StartListening()
    {
        if (_showEvent == null)
        {
            return;
        }

        var handle = _showEvent;
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    if (!handle.WaitOne())
                    {
                        return;
                    }
                }
                catch
                {
                    return;
                }

                ShowRequested?.Invoke();
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceListener",
        };
        thread.Start();
    }

    public static void Release()
    {
        try
        {
            _showEvent?.Dispose();
            _showEvent = null;
        }
        catch
        {
        }

        try
        {
            if (_mutex != null)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch
                {
                }

                _mutex.Dispose();
                _mutex = null;
            }
        }
        catch
        {
        }
    }
}
