using System.Runtime.InteropServices;
using System.Windows.Interop;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class GlobalShortcutHost : IDisposable
{
    private const int WmHotKey = 0x0312;
    private const uint ModAlt = 1;
    private const uint ModControl = 2;
    private const uint ModShift = 4;
    private const uint ModWin = 8;
    private const uint ModNoRepeat = 0x4000;
    private const int IdBase = 1;

    private HwndSource? _source;
    private readonly List<int> _registered = new();

    public event Action<string>? ActionTriggered;

    public void Attach(HwndSource source)
    {
        Detach();
        _source = source;
        source.AddHook(Hook);
    }

    public void Apply(ShortcutsSettings shortcuts)
    {
        if (_source == null)
        {
            return;
        }

        var handle = _source.Handle;
        foreach (var id in _registered)
        {
            try
            {
                UnregisterHotKey(handle, id);
            }
            catch
            {
            }
        }

        _registered.Clear();
        foreach (var (accelerator, action) in Shortcuts.ShortcutCommands(shortcuts))
        {
            var index = IndexOfAction(action);
            if (index < 0 || !Shortcuts.TryParseAccelerator(accelerator, out var modifiers, out var key))
            {
                continue;
            }

            var id = IdBase + index;
            try
            {
                if (RegisterHotKey(handle, id, modifiers | ModNoRepeat, key))
                {
                    _registered.Add(id);
                }
            }
            catch
            {
            }
        }
    }

    public void Detach()
    {
        if (_source == null)
        {
            return;
        }

        foreach (var id in _registered)
        {
            try
            {
                UnregisterHotKey(_source.Handle, id);
            }
            catch
            {
            }
        }

        _registered.Clear();
        _source.RemoveHook(Hook);
        _source = null;
    }

    public void Dispose()
    {
        Detach();
    }

    private int IndexOfAction(string action)
    {
        for (var index = 0; index < Shortcuts.Actions.Length; index++)
        {
            if (Shortcuts.Actions[index] == action)
            {
                return index;
            }
        }

        return -1;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotKey)
        {
            return IntPtr.Zero;
        }

        var index = wParam.ToInt32() - IdBase;
        if (index >= 0 && index < Shortcuts.Actions.Length)
        {
            ActionTriggered?.Invoke(Shortcuts.Actions[index]);
        }

        handled = true;
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
