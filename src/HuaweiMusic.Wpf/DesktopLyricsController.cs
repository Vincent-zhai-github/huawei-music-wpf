using System.Windows;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed record DesktopLyricLine(
    string Text,
    string? Translation,
    IReadOnlyList<LyricSegment>? Segments = null,
    double? EndMs = null);

public sealed record DesktopLyricsPayload(
    string? Title,
    string? Artist,
    bool Synced,
    DesktopLyricLine? Current,
    DesktopLyricLine? Next,
    double OffsetSeconds = 0,
    bool Playing = true,
    IReadOnlyList<LyricLine>? Lines = null);

public sealed class DesktopLyricsController
{
    private const int MaxTextLength = 500;
    private const int MaxMetaLength = 200;
    private const int MaxSegments = 400;
    private const double WindowHeight = 128;
    private const double BottomGap = 72;

    private readonly AppSettingsController _settings;
    private DesktopLyricsWindow? _window;
    private DesktopLyricsPayload? _pendingPayload;

    public DesktopLyricsController(AppSettingsController settings)
    {
        _settings = settings;
    }

    public Func<double>? LivePosition { get; set; }

    public void Apply(DesktopLyricsSettings state)
    {
        if (!state.Enabled)
        {
            Destroy();
            return;
        }

        if (_window == null)
        {
            _window = new DesktopLyricsWindow();
            _window.LockToggleRequested += OnLockToggle;
            _window.CloseRequested += OnCloseRequested;
            _window.PositionChanged += OnPositionChanged;
            if (state.Position is { } position)
            {
                _window.Left = position.X;
                _window.Top = position.Y;
            }
            else
            {
                _window.Left = SystemParameters.WorkArea.Left
                    + (SystemParameters.WorkArea.Width - _window.Width) / 2;
                _window.Top = SystemParameters.PrimaryScreenHeight - WindowHeight - BottomGap;
            }
        }

        if (!_window.IsVisible)
        {
            _window.Show();
        }

        _window.LivePosition = LivePosition;

        var fontColor = string.IsNullOrWhiteSpace(state.FontColor) ? "#ffffff" : state.FontColor;
        _window.ApplyState(state.Locked, fontColor, state.BackgroundOpacity);

        if (_pendingPayload == null)
        {
            return;
        }

        var pending = _pendingPayload;
        _pendingPayload = null;
        _window.Update(pending);
    }

    public void ForwardUpdate(DesktopLyricsPayload? raw)
    {
        var payload = Sanitize(raw);
        if (payload == null)
        {
            return;
        }

        if (_window is { IsVisible: true })
        {
            _window.Update(payload);
        }
        else
        {
            _pendingPayload = payload;
        }
    }

    public void Destroy()
    {
        if (_window == null)
        {
            _pendingPayload = null;
            return;
        }

        _window.Close();
        _window.LockToggleRequested -= OnLockToggle;
        _window.CloseRequested -= OnCloseRequested;
        _window.PositionChanged -= OnPositionChanged;
        _window = null;
        _pendingPayload = null;
    }

    private async void OnLockToggle(object? sender, EventArgs e)
    {
        await _settings.UpdateAsync(s => s with
        {
            DesktopLyrics = s.DesktopLyrics with { Locked = !s.DesktopLyrics.Locked }
        });
    }

    private async void OnCloseRequested(object? sender, EventArgs e)
    {
        await _settings.UpdateAsync(s => s with
        {
            DesktopLyrics = s.DesktopLyrics with { Enabled = false }
        });
    }

    private async void OnPositionChanged(object? sender, LyricPosition position)
    {
        await _settings.UpdateAsync(s => s with
        {
            DesktopLyrics = s.DesktopLyrics with { Position = position }
        });
    }

    internal static DesktopLyricsPayload? Sanitize(DesktopLyricsPayload? raw)
    {
        if (raw == null)
        {
            return null;
        }

        var title = TrimMeta(raw.Title);
        var artist = TrimMeta(raw.Artist);
        var current = TrimLine(raw.Current);
        var next = TrimLine(raw.Next);
        if (current == null && next == null && title == null && artist == null)
        {
            return null;
        }

        return new DesktopLyricsPayload(title, artist, raw.Synced, current, next, raw.OffsetSeconds, raw.Playing, raw.Lines);
    }

    private static string? TrimMeta(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var text = value.Length > MaxMetaLength ? value[..MaxMetaLength] : value;
        return text.Length == 0 ? null : text;
    }

    private static DesktopLyricLine? TrimLine(DesktopLyricLine? line)
    {
        if (line == null)
        {
            return null;
        }

        var text = TrimText(line.Text);
        var translation = TrimText(line.Translation);
        var segments = TrimSegments(line.Segments);
        if (string.IsNullOrWhiteSpace(text) && string.IsNullOrEmpty(translation) && segments == null)
        {
            return null;
        }

        return new DesktopLyricLine(text ?? string.Empty, translation, segments, line.EndMs);
    }

    private static IReadOnlyList<LyricSegment>? TrimSegments(IReadOnlyList<LyricSegment>? raw)
    {
        if (raw == null || raw.Count == 0)
        {
            return null;
        }

        var budget = MaxTextLength;
        var limit = Math.Min(raw.Count, MaxSegments);
        var result = new List<LyricSegment>(limit);
        for (var index = 0; index < limit && budget > 0; index++)
        {
            var segment = raw[index];
            var text = TrimText(segment.Text);
            if (text == null)
            {
                continue;
            }

            if (text.Length > budget)
            {
                text = text[..budget];
            }

            budget -= text.Length;
            result.Add(text.Length == segment.Text.Length ? segment : segment with { Text = text });
        }

        return result.Count > 0 ? result : null;
    }

    private static string? TrimText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return value.Length > MaxTextLength ? value[..MaxTextLength] : value;
    }
}
