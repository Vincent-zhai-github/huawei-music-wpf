using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HuaweiMusic.Core;
using Microsoft.Win32;

namespace HuaweiMusic.Wpf;

public partial class TaskbarPlayerWindow : Window
{
    private const double CardHeight = 44;
    private const double CardCompactWidth = 136;
    private const double CardChromeWidth = 153;
    private const double CardTitleWidth = 84;
    private const double CardLyricGap = 10;
    private const double CardTextMinWidth = 24;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int WsVisible = 0x10000000;
    private const int WsChild = 0x40000000;
    private const int WsClipSiblings = 0x04000000;
    private const int WsBorder = 0x00800000;
    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExWindowEdge = 0x00000100;
    private const int WsExClientEdge = 0x00000200;
    private const int WsExAppWindow = 0x00040000;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint MonitorDefaultToNearest = 2;
    private const uint GwHwndPrev = 3;
    private const string PrimaryTaskbarClass = "Shell_TrayWnd";

    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _enabled;
    private bool _closed;
    private bool _resizing;
    private bool _resizingLeft;
    private double _resizeStartWidth;
    private int _resizeStartRelX;
    private int _resizeStartRelY;
    private double _resizeStartLeftDip;
    private double _resizeStartCursorX;
    private TaskbarPlayerSettings? _appearance;
    private double _cornerRadius = double.NaN;
    private IntPtr _attachedTaskbar;
    private int _lastRegionWidth;
    private int _lastRegionHeight;
    private int _lastRegionRadius;

    public TaskbarPlayerWindow()
    {
        InitializeComponent();
        Width = TaskbarPlayerSettings.DefaultCardWidth;
        Height = CardHeight;
        Closed += (_, _) =>
        {
            _closed = true;
            _syncTimer.Stop();
            DetachParentSafe();
        };
        SizeChanged += (_, _) => UpdateRoundedRegion();
        DpiChanged += (_, _) =>
        {
            SyncWithTaskbar();
            UpdateRoundedRegion(force: true);
        };
        _syncTimer.Tick += (_, _) => SyncWithTaskbar();
    }

    public bool IsClosed => _closed;

    public event Action? ToggleRequested;

    public event Action? PreviousRequested;

    public event Action? NextRequested;

    public event Action? OpenRequested;

    public event Action<double>? CardWidthResized;

    public void ApplyAppearance(TaskbarPlayerSettings appearance, double cornerRadius)
    {
        if (_closed || (appearance == _appearance && cornerRadius == _cornerRadius))
        {
            return;
        }

        _appearance = appearance;
        _cornerRadius = cornerRadius;
        ApplyLayout(appearance.CardWidth, appearance.ShowLyrics);
        SyncWithTaskbar();
        var radius = Math.Clamp(cornerRadius, 0, CardHeight / 2);
        CardRoot.CornerRadius = new CornerRadius(radius);
        var bgBrush = new SolidColorBrush(BlendWithTaskbar(appearance.BackgroundColor, appearance.BackgroundOpacity));
        Background = bgBrush;
        CardRoot.Background = bgBrush;
        TitleText.Foreground = new SolidColorBrush(ColorOf(appearance.FontColor, 1));
        ArtistText.Foreground = new SolidColorBrush(ColorOf(appearance.FontColor, 0.7));
        LyricText.Foreground = new SolidColorBrush(ColorOf(appearance.FontColor, 0.85));
        var icon = new SolidColorBrush(ColorOf(appearance.IconColor, 1));
        PreviousButton.Foreground = icon;
        PlayButton.Foreground = icon;
        NextButton.Foreground = icon;
        UpdateRoundedRegion(force: true);
    }

    private void ApplyLayout(double requestedWidth, bool showLyricsSetting)
    {
        var width = Math.Clamp(
            Math.Round(requestedWidth), TaskbarPlayerSettings.MinCardWidth, TaskbarPlayerSettings.MaxCardWidth);
        var contentWidth = width - CardChromeWidth;
        var showText = contentWidth >= CardTextMinWidth;
        var showLyrics = showLyricsSetting
            && contentWidth >= CardTitleWidth + CardLyricGap + CardTextMinWidth;
        if (!showText)
        {
            width = CardCompactWidth;
        }

        if (Math.Abs(Width - width) > 0.5)
        {
            Width = width;
        }

        MiddleContent.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;
        TitleColumn.Width = new GridLength(
            showLyrics ? CardTitleWidth : Math.Min(CardTitleWidth, Math.Max(0, contentWidth)));
        LyricText.Visibility = showLyrics ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Update(PlaybackSnapshot snapshot)
    {
        if (_closed)
        {
            return;
        }

        var track = snapshot.Track;
        Cover.SourceUrl = track?.CoverUrl;
        TitleText.Text = track?.Title ?? "未在播放";
        ArtistText.Text = track == null
            ? string.Empty
            : string.Join(" / ", track.Artists.Select(artist => artist.Name));
        PlayGlyph.Visibility = snapshot.Playing ? Visibility.Collapsed : Visibility.Visible;
        PauseGlyph.Visibility = snapshot.Playing ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.ToolTip = snapshot.Playing ? "暂停" : "播放";
        var hasTrack = track != null;
        PreviousButton.IsEnabled = hasTrack;
        PlayButton.IsEnabled = hasTrack;
        NextButton.IsEnabled = hasTrack;
        CardRoot.ToolTip = snapshot.Buffering ? "正在缓冲…" : null;
    }

    public void UpdateLyrics(string? text)
    {
        if (_closed || LyricText.Visibility != Visibility.Visible)
        {
            return;
        }

        var next = (text ?? string.Empty).Trim();
        if (next.Length > 200)
        {
            next = next[..200];
        }

        if (LyricText.Text != next)
        {
            LyricText.Text = next;
        }
    }

    public void SetShown(bool show)
    {
        if (_closed)
        {
            return;
        }

        _enabled = show;
        if (show)
        {
            if (!_syncTimer.IsEnabled)
            {
                _syncTimer.Start();
            }
        }
        else
        {
            _syncTimer.Stop();
        }

        SyncWithTaskbar();
    }

    public void Reattach()
    {
        if (_closed)
        {
            return;
        }

        _attachedTaskbar = IntPtr.Zero;
        SyncWithTaskbar();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var exStyle = GetWindowLong(handle, GwlExStyle);
        SetWindowLong(handle, GwlExStyle, exStyle | WsExNoActivate | WsExToolWindow);
    }

    private void SyncWithTaskbar()
    {
        if (_closed || _resizing)
        {
            return;
        }

        if (!_enabled)
        {
            HideSelf();
            return;
        }

        if (!TryFindTaskbar(out var taskbar, out var raw, out var monitorRaw))
        {
            HideSelf();
            return;
        }

        var scale = GetScaleForWindow(taskbar);
        var cardW = (int)Math.Round(Width * scale);
        var cardH = (int)Math.Round(Height * scale);
        var margin = (int)Math.Round(8 * scale);
        var rawWidth = raw.Right - raw.Left;
        var rawHeight = raw.Bottom - raw.Top;

        if (rawWidth >= rawHeight)
        {
            EnsureWindowCreated();
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var reattached = EnsureEmbeddedInTaskbar(handle, taskbar);
            int relX;
            if (_appearance?.Side == TaskbarPlayerSide.Left)
            {
                relX = margin;
            }
            else
            {
                var tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
                var trayRelLeft = tray != IntPtr.Zero && GetWindowRect(tray, out var trayRaw)
                    ? trayRaw.Left - raw.Left
                    : rawWidth - (int)Math.Round(220 * scale);
                relX = Math.Max(margin, trayRelLeft - cardW - margin);
                if (relX + cardW > trayRelLeft - margin)
                {
                    relX = margin;
                }
            }

            var relY = Math.Max(0, (rawHeight - cardH) / 2);
            var needsMove = reattached
                || !GetWindowRect(handle, out var current)
                || Math.Abs((current.Left - raw.Left) - relX) > 1
                || Math.Abs((current.Top - raw.Top) - relY) > 1;
            var needsShow = (GetWindowLong(handle, GwlStyle) & WsVisible) == 0;
            var needsTopInParent = GetWindow(handle, GwHwndPrev) != IntPtr.Zero;

            if (reattached || needsMove || needsShow || needsTopInParent)
            {
                var flags = SwpNoActivate;
                if (!reattached)
                {
                    flags |= SwpNoSize;
                }

                if (!needsMove)
                {
                    flags |= SwpNoMove;
                }

                if (reattached)
                {
                    flags |= SwpFrameChanged;
                }

                if (needsShow)
                {
                    flags |= SwpShowWindow;
                }

                SetWindowPos(handle, HwndTop, relX, relY, cardW, cardH, flags);
                if (reattached || needsShow)
                {
                    UpdateRoundedRegion(force: true);
                    InvalidateVisual();
                    InvalidateRect(handle, IntPtr.Zero, true);
                    UpdateWindow(handle);
                }
            }

            return;
        }

        PlaceBesideVerticalTaskbar(raw, monitorRaw, scale, cardW, cardH, margin);
    }

    private void EnsureWindowCreated()
    {
        if (IsVisible)
        {
            return;
        }

        Left = -32000;
        Top = -32000;
        Show();
    }

    private bool EnsureEmbeddedInTaskbar(IntPtr handle, IntPtr taskbar)
    {
        if (_attachedTaskbar == taskbar && GetParent(handle) == taskbar)
        {
            return false;
        }

        var style = GetWindowLong(handle, GwlStyle);
        style = (style & ~(WsPopup | WsCaption | WsThickFrame | WsBorder)) | WsChild | WsClipSiblings;
        SetWindowLong(handle, GwlStyle, style);

        var exStyle = GetWindowLong(handle, GwlExStyle);
        exStyle = (exStyle & ~(WsExTopmost | WsExLayered | WsExAppWindow | WsExClientEdge | WsExWindowEdge))
            | WsExNoActivate | WsExToolWindow;
        SetWindowLong(handle, GwlExStyle, exStyle);

        SetParent(handle, taskbar);
        _attachedTaskbar = taskbar;
        return true;
    }

    private void UpdateRoundedRegion(bool force = false)
    {
        if (_closed)
        {
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetClientRect(handle, out var client))
        {
            return;
        }

        var width = client.Right - client.Left;
        var height = client.Bottom - client.Top;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var scale = _attachedTaskbar != IntPtr.Zero
            ? GetScaleForWindow(_attachedTaskbar)
            : VisualTreeHelper.GetDpi(this).DpiScaleX;
        var cornerDip = double.IsNaN(_cornerRadius) ? 11.0 : Math.Clamp(_cornerRadius, 0, CardHeight / 2);
        var radius = (int)Math.Round(cornerDip * scale);

        if (!force && width == _lastRegionWidth && height == _lastRegionHeight && radius == _lastRegionRadius)
        {
            return;
        }

        var region = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
        if (region == IntPtr.Zero)
        {
            return;
        }

        if (SetWindowRgn(handle, region, true) == 0)
        {
            DeleteObject(region);
            return;
        }

        _lastRegionWidth = width;
        _lastRegionHeight = height;
        _lastRegionRadius = radius;
    }

    private void PlaceBesideVerticalTaskbar(
        NativeRect raw, NativeRect monitorRaw, double scale, int cardW, int cardH, int margin)
    {
        var rawWidth = raw.Right - raw.Left;
        var dockedLeft = raw.Left + rawWidth / 2
            <= monitorRaw.Left + (monitorRaw.Right - monitorRaw.Left) / 2;
        var targetX = dockedLeft ? raw.Right + margin : raw.Left - cardW - margin;
        var targetY = _appearance?.Side == TaskbarPlayerSide.Left
            ? Math.Max(monitorRaw.Top + margin, raw.Top + margin)
            : Math.Max(raw.Top + margin, raw.Bottom - cardH - margin);

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && _attachedTaskbar != IntPtr.Zero)
        {
            SetParent(handle, IntPtr.Zero);
            _attachedTaskbar = IntPtr.Zero;
            var style = GetWindowLong(handle, GwlStyle);
            style = (style & ~WsChild) | WsPopup;
            SetWindowLong(handle, GwlStyle, style);
            var exStyle = GetWindowLong(handle, GwlExStyle);
            SetWindowLong(handle, GwlExStyle, exStyle | WsExNoActivate | WsExToolWindow);
        }

        if (!IsVisible)
        {
            Left = targetX / scale;
            Top = targetY / scale;
            Show();
            handle = new WindowInteropHelper(this).Handle;
        }

        if (handle != IntPtr.Zero)
        {
            SetWindowPos(
                handle, HwndTopmost, targetX, targetY, 0, 0,
                SwpNoSize | SwpNoActivate | SwpShowWindow | SwpFrameChanged);
            UpdateRoundedRegion(force: true);
        }
    }

    private void HideSelf()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && _attachedTaskbar != IntPtr.Zero)
        {
            if ((GetWindowLong(handle, GwlStyle) & WsVisible) != 0)
            {
                ShowWindow(handle, SwHide);
            }

            return;
        }

        if (IsVisible)
        {
            Hide();
        }
    }

    private void DetachParentSafe()
    {
        if (_attachedTaskbar == IntPtr.Zero)
        {
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero && IsWindow(handle) && IsWindow(_attachedTaskbar))
        {
            SetParent(handle, IntPtr.Zero);
        }

        _attachedTaskbar = IntPtr.Zero;
    }

    private static bool TryFindTaskbar(
        out IntPtr taskbar, out NativeRect rect, out NativeRect monitorRect)
    {
        var candidate = FindWindow(PrimaryTaskbarClass, null);
        if (candidate != IntPtr.Zero && TryGetTaskbarRect(candidate, out rect, out monitorRect))
        {
            taskbar = candidate;
            return true;
        }

        var found = IntPtr.Zero;
        var foundRect = default(NativeRect);
        var foundMonitor = default(NativeRect);
        EnumWindows((hwnd, _) =>
        {
            if (GetWindowClassName(hwnd) != PrimaryTaskbarClass
                || !TryGetTaskbarRect(hwnd, out var raw, out var mon))
            {
                return true;
            }

            found = hwnd;
            foundRect = raw;
            foundMonitor = mon;
            return false;
        }, IntPtr.Zero);

        taskbar = found;
        rect = foundRect;
        monitorRect = foundMonitor;
        return found != IntPtr.Zero;
    }

    private static bool TryGetTaskbarRect(
        IntPtr hwnd, out NativeRect raw, out NativeRect monitorRect)
    {
        raw = default;
        monitorRect = default;
        if (!GetWindowRect(hwnd, out raw))
        {
            return false;
        }

        if (raw.Right - raw.Left < 8 || raw.Bottom - raw.Top < 8)
        {
            return false;
        }

        monitorRect = MonitorRectOf(hwnd);
        return true;
    }

    private double GetScaleForWindow(IntPtr hwnd)
    {
        var dpi = GetDpiForWindow(hwnd);
        if (dpi >= 96)
        {
            return dpi / 96.0;
        }

        var fallback = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return fallback > 0 ? fallback : 1.0;
    }

    private static NativeRect MonitorRectOf(IntPtr hwnd)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            return info.Monitor;
        }

        return default;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new StringBuilder(64);
        return GetClassName(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : string.Empty;
    }

    private static Color BlendWithTaskbar(string hex, double opacity)
    {
        var fg = ColorOf(hex, 1);
        var alpha = Math.Clamp(opacity, 0, 1);
        var bg = IsSystemLightTaskbar()
            ? Color.FromRgb(0xF3, 0xF3, 0xF3)
            : Color.FromRgb(0x20, 0x20, 0x20);
        var r = (byte)Math.Round(fg.R * alpha + bg.R * (1 - alpha));
        var g = (byte)Math.Round(fg.G * alpha + bg.G * (1 - alpha));
        var b = (byte)Math.Round(fg.B * alpha + bg.B * (1 - alpha));
        return Color.FromRgb(r, g, b);
    }

    private static bool IsSystemLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    private static Color ColorOf(string hex, double opacity)
    {
        var alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            color.A = alpha;
            return color;
        }
        catch
        {
            return Color.FromArgb(alpha, 0, 0, 0);
        }
    }

    private void OnToggleClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ToggleRequested?.Invoke();
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        PreviousRequested?.Invoke();
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        NextRequested?.Invoke();
    }

    private void OnOpenClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenRequested?.Invoke();
    }

    private void OnResizeLeftDown(object sender, MouseButtonEventArgs e) => StartResize(sender, e, left: true);

    private void OnResizeRightDown(object sender, MouseButtonEventArgs e) => StartResize(sender, e, left: false);

    private void StartResize(object sender, MouseButtonEventArgs e, bool left)
    {
        e.Handled = true;
        _resizing = true;
        _resizingLeft = left;
        _resizeStartWidth = Width;
        _resizeStartLeftDip = Left;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero
            && _attachedTaskbar != IntPtr.Zero
            && GetWindowRect(handle, out var selfRaw)
            && GetWindowRect(_attachedTaskbar, out var parentRaw))
        {
            _resizeStartRelX = selfRaw.Left - parentRaw.Left;
            _resizeStartRelY = selfRaw.Top - parentRaw.Top;
        }

        GetCursorPos(out var point);
        _resizeStartCursorX = point.X;
        ((UIElement)sender).CaptureMouse();
    }

    private void OnResizeMove(object sender, MouseEventArgs e)
    {
        if (!_resizing)
        {
            return;
        }

        GetCursorPos(out var point);
        var scale = _attachedTaskbar != IntPtr.Zero
            ? GetScaleForWindow(_attachedTaskbar)
            : VisualTreeHelper.GetDpi(this).DpiScaleX;
        var delta = (point.X - _resizeStartCursorX) / scale;
        var next = _resizingLeft ? _resizeStartWidth - delta : _resizeStartWidth + delta;
        ApplyLayout(next, _appearance?.ShowLyrics ?? true);
        if (_resizingLeft)
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero && _attachedTaskbar != IntPtr.Zero)
            {
                var nextRelX = _resizeStartRelX + (int)Math.Round((_resizeStartWidth - Width) * scale);
                SetWindowPos(
                    handle, IntPtr.Zero, nextRelX, _resizeStartRelY, 0, 0,
                    SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
            else
            {
                Left = _resizeStartLeftDip + (_resizeStartWidth - Width);
            }
        }
    }

    private void OnResizeUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_resizing)
        {
            return;
        }

        var element = (UIElement)sender;
        if (element.IsMouseCaptured)
        {
            element.ReleaseMouseCapture();
        }

        FinishResize();
    }

    private void OnResizeLostCapture(object sender, MouseEventArgs e) => FinishResize();

    private void FinishResize()
    {
        if (!_resizing)
        {
            return;
        }

        _resizing = false;
        CardWidthResized?.Invoke(Math.Round(Width));
        SyncWithTaskbar();
    }

    private delegate bool EnumWindowsDelegate(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsDelegate callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(IntPtr hwnd, IntPtr rect, [MarshalAs(UnmanagedType.Bool)] bool erase);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr hrgn, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(
        int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    private static int GetWindowLong(IntPtr hwnd, int index) =>
        (int)GetWindowLongPtr(hwnd, index);

    private static void SetWindowLong(IntPtr hwnd, int index, int value) =>
        SetWindowLongPtr(hwnd, index, new IntPtr(value));

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
