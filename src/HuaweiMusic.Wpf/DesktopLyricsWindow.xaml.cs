using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class DesktopLyricsWindow : Window
{
    private const int GwlExstyle = -20;
    private const int WsExTransparent = 0x20;
    private const int WsExNoactivate = 0x8000000;
    private const int WmNchittest = 0x0084;
    private const int HtTransparent = -1;
    private const int HtClient = 1;
    private const int HoverHideTicks = 3;

    private readonly DispatcherTimer _moveTimer;
    private readonly DispatcherTimer _hoverTimer;
    private bool _karaokeRunning;
    private int _hoverLeaveTicks;
    private IReadOnlyList<LyricSegment>? _segments;
    private IReadOnlyList<LyricLine>? _lines;
    private string? _title;
    private bool _synced;
    private bool _playing;
    private int _activeIndex = -2;
    private double _offsetSeconds;
    private bool _locked;

    public event EventHandler? LockToggleRequested;
    public event EventHandler? CloseRequested;
    public event EventHandler<LyricPosition>? PositionChanged;

    public DesktopLyricsWindow()
    {
        InitializeComponent();
        _moveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _moveTimer.Tick += OnMoveTimerTick;
        _hoverTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _hoverTimer.Tick += OnHoverTimerTick;
    }

    public Func<double>? LivePosition { get; set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (HwndSource.FromHwnd(new WindowInteropHelper(this).Handle) is { } source)
        {
            source.AddHook(WndProc);
        }
        ApplyWindowLock();
    }

    public void ApplyState(bool locked, string fontColor, double backgroundOpacity)
    {
        _locked = locked;
        LockButton.Content = locked ? "🔒" : "🔓";
        LockButton.ToolTip = locked ? "已锁定：仅显示歌词，鼠标移入浮现解锁按钮" : "锁定：歌词区鼠标穿透";
        var rgb = ThemePalette.HexToRgb(fontColor);
        var color = rgb is { Length: 3 }
            ? Color.FromRgb((byte)rgb[0], (byte)rgb[1], (byte)rgb[2])
            : Colors.White;
        var brush = new SolidColorBrush(color);
        var unsung = new SolidColorBrush(Color.FromArgb((byte)(color.A * 0.45), color.R, color.G, color.B));
        CurrentPlain.Foreground = brush;
        CurrentKaraoke.Foreground = brush;
        CurrentKaraoke.IdleBrush = brush;
        CurrentKaraoke.SungBrush = brush;
        CurrentKaraoke.UnsungBrush = unsung;
        NextLine.Foreground = brush;
        var alpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(backgroundOpacity, 0, 1) * 255), 0, 255);
        Capsule.Background = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
        ApplyWindowLock();
    }

    public void Update(DesktopLyricsPayload? payload)
    {
        _title = payload?.Title;
        _synced = payload?.Synced ?? false;
        _offsetSeconds = payload?.OffsetSeconds ?? 0;
        _playing = payload?.Playing ?? true;

        var lines = payload?.Lines;
        if (_synced && lines is { Count: > 0 } && LivePosition != null)
        {
            if (!ReferenceEquals(_lines, lines))
            {
                _lines = lines;
                _activeIndex = -2;
            }

            SyncDesktopLine(CurrentProgressMs());
            if (_playing)
            {
                StartKaraoke();
            }
            else
            {
                StopKaraoke();
            }

            return;
        }

        _lines = null;
        _activeIndex = -2;
        RenderLinePair(payload?.Current, payload?.Next, CurrentProgressMs(), _playing);
    }

    private void SyncDesktopLine(double progressMs)
    {
        if (_lines is not { Count: > 0 } lines)
        {
            return;
        }

        var nextIndex = LyricsParser.ActiveIndex(lines, progressMs);
        if (nextIndex != _activeIndex)
        {
            var animate = _activeIndex >= -1 && nextIndex >= 0;
            _activeIndex = nextIndex;
            DesktopLyricLine? LineAt(int index)
            {
                if (index < 0 || index >= lines.Count)
                {
                    return null;
                }

                var line = lines[index];
                return new DesktopLyricLine(line.Text, line.Translation, line.Segments, LyricsParser.LineEndMs(lines, index));
            }

            RenderLinePair(LineAt(nextIndex), LineAt(nextIndex >= 0 ? nextIndex + 1 : 0), progressMs, _playing);
            if (animate)
            {
                AnimateLineTransition();
            }
        }
        else if (_segments != null)
        {
            CurrentKaraoke.ProgressMs = progressMs;
        }
    }

    private void AnimateLineTransition()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var currentDuration = TimeSpan.FromMilliseconds(260);
        CurrentShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, currentDuration) { EasingFunction = ease });
        CurrentLineHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1.0, currentDuration) { EasingFunction = ease });

        var nextDuration = TimeSpan.FromMilliseconds(280);
        NextShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, nextDuration) { EasingFunction = ease });
        NextLine.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 0.75, nextDuration) { EasingFunction = ease });
    }

    private void RenderLinePair(DesktopLyricLine? current, DesktopLyricLine? next, double progressMs, bool playing)
    {
        string currentText;
        string nextText;
        if (current == null && next == null)
        {
            currentText = _synced ? "♪" : !string.IsNullOrEmpty(_title) ? $"{_title}（纯文本歌词）" : "暂无歌词";
            nextText = string.Empty;
        }
        else if (current != null)
        {
            currentText = string.IsNullOrEmpty(current.Text) ? "♪" : current.Text;
            nextText = !string.IsNullOrEmpty(current.Translation)
                ? $"{current.Translation}{(string.IsNullOrEmpty(next?.Text) ? string.Empty : $" · {next!.Text}")}"
                : (next?.Text ?? string.Empty);
        }
        else
        {
            currentText = string.IsNullOrEmpty(next!.Text) ? "♪" : next!.Text;
            nextText = next.Translation ?? string.Empty;
        }

        NextLine.Text = nextText;
        if (LivePosition != null && current?.Segments is { Count: > 0 } segments)
        {
            _segments = segments;
            CurrentKaraoke.Segments = segments;
            CurrentKaraoke.LineEndMs = current.EndMs;
            CurrentKaraoke.Active = true;
            CurrentKaraoke.Visibility = Visibility.Visible;
            CurrentPlain.Visibility = Visibility.Collapsed;
            CurrentKaraoke.ProgressMs = progressMs;
            if (playing)
            {
                StartKaraoke();
            }
            else if (_lines == null)
            {
                StopKaraoke();
            }
        }
        else
        {
            _segments = null;
            if (_lines == null)
            {
                StopKaraoke();
            }

            CurrentKaraoke.Active = false;
            CurrentKaraoke.Segments = null;
            CurrentKaraoke.LineEndMs = null;
            CurrentKaraoke.Visibility = Visibility.Collapsed;
            CurrentPlain.Visibility = Visibility.Visible;
            CurrentPlain.Text = currentText;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _moveTimer.Stop();
        StopKaraoke();
        _hoverTimer.Stop();
        base.OnClosed(e);
    }

    private void StartKaraoke()
    {
        if (_karaokeRunning)
        {
            return;
        }

        _karaokeRunning = true;
        CompositionTarget.Rendering += OnKaraokeRendering;
    }

    private void StopKaraoke()
    {
        if (!_karaokeRunning)
        {
            return;
        }

        _karaokeRunning = false;
        CompositionTarget.Rendering -= OnKaraokeRendering;
    }

    private double CurrentProgressMs()
    {
        var seconds = LivePosition?.Invoke() ?? 0;
        return (seconds + _offsetSeconds) * 1000;
    }

    private void OnKaraokeRendering(object? sender, EventArgs e)
    {
        if (LivePosition == null || !IsVisible)
        {
            StopKaraoke();
            return;
        }

        if (_lines is { Count: > 0 })
        {
            SyncDesktopLine(CurrentProgressMs());
            return;
        }

        if (_segments == null)
        {
            StopKaraoke();
            return;
        }

        CurrentKaraoke.ProgressMs = CurrentProgressMs();
    }

    private void ApplyWindowLock()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLong(hwnd, GwlExstyle);
        if (_locked)
        {
            SetWindowLong(hwnd, GwlExstyle, style | WsExNoactivate | WsExTransparent);
            ControlBar.Visibility = Visibility.Collapsed;
            _hoverLeaveTicks = 0;
            _hoverTimer.Start();
        }
        else
        {
            SetWindowLong(hwnd, GwlExstyle, style & ~(WsExTransparent | WsExNoactivate));
            ControlBar.Visibility = Visibility.Visible;
            _hoverTimer.Stop();
        }
    }

    private void OnHoverTimerTick(object? sender, EventArgs e)
    {
        if (!_locked || !IsVisible)
        {
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (!GetCursorPos(out var cursor) || !GetWindowRect(hwnd, out var rect)) return;
        var inside = cursor.X >= rect.Left && cursor.X < rect.Right
            && cursor.Y >= rect.Top && cursor.Y < rect.Bottom;
        if (inside)
        {
            _hoverLeaveTicks = 0;
            if (ControlBar.Visibility != Visibility.Visible)
            {
                ControlBar.Visibility = Visibility.Visible;
                ControlBar.UpdateLayout();
            }

            var overControl = IsOverInteractiveControl(PointFromScreen(new Point(cursor.X, cursor.Y)));
            SetClickThrough(hwnd, !overControl);
            return;
        }

        _hoverLeaveTicks++;
        if (_hoverLeaveTicks >= HoverHideTicks && ControlBar.Visibility != Visibility.Collapsed)
        {
            ControlBar.Visibility = Visibility.Collapsed;
            SetClickThrough(hwnd, true);
        }
    }

    private static void SetClickThrough(IntPtr hwnd, bool transparent)
    {
        var style = GetWindowLong(hwnd, GwlExstyle);
        var next = transparent ? (style | WsExTransparent) : (style & ~WsExTransparent);
        if (next != style)
        {
            SetWindowLong(hwnd, GwlExstyle, next);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmNchittest && _locked)
        {
            var packed = (int)lParam;
            var screen = new Point((short)(packed & 0xFFFF), (short)((packed >> 16) & 0xFFFF));
            handled = true;
            return new IntPtr(IsOverInteractiveControl(PointFromScreen(screen)) ? HtClient : HtTransparent);
        }

        return IntPtr.Zero;
    }

    private bool IsOverInteractiveControl(Point point)
    {
        var result = VisualTreeHelper.HitTest(this, point);
        if (result?.VisualHit == null)
        {
            return false;
        }

        for (DependencyObject? node = result.VisualHit; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, LockButton) || ReferenceEquals(node, CloseButton))
            {
                return true;
            }
        }

        return false;
    }

    private void OnCapsuleDrag(object sender, MouseButtonEventArgs e)
    {
        if (_locked || e.ButtonState != MouseButtonState.Pressed) return;
        DragMove();
        _moveTimer.Stop();
        _moveTimer.Start();
    }

    private void OnMoveTimerTick(object? sender, EventArgs e)
    {
        _moveTimer.Stop();
        PositionChanged?.Invoke(this, new LyricPosition((int)Math.Round(Left), (int)Math.Round(Top)));
    }

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        LockToggleRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointStruct lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RectStruct lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
