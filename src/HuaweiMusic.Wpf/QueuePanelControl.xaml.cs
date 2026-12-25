using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class QueueRow
{
    private readonly Track? _track;

    public QueueRow(string header)
    {
        IsHeader = true;
        HeaderText = header;
        QueueIndex = -1;
    }

    public QueueRow(Track track, bool isCurrent, int queueIndex)
    {
        _track = track;
        IsCurrent = isCurrent;
        QueueIndex = queueIndex;
    }

    public bool IsHeader { get; }

    public string HeaderText { get; } = string.Empty;

    public int QueueIndex { get; }

    public bool IsCurrent { get; }

    public string Title => _track?.Title ?? string.Empty;

    public string ArtistText
    {
        get
        {
            var artists = string.Join(" / ", (_track?.Artists ?? []).Select(artist => artist.Name));
            return artists.Length > 0 ? artists : "未知艺人";
        }
    }

    public string Tooltip => $"{Title}，{ArtistText}";
}

public partial class QueuePanelControl : UserControl
{
    private static readonly TimeSpan OpenDuration = TimeSpan.FromMilliseconds(260);
    private static readonly TimeSpan CloseDuration = TimeSpan.FromMilliseconds(200);

    private readonly ObservableCollection<QueueRow> _rows = new();
    private bool _open;

    public QueuePanelControl()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
    }

    public event Action<int>? SelectRequested;

    public event Action<int>? RemoveRequested;

    public event Action? ClearUpcomingRequested;

    public event Action? CloseRequested;

    public void Show(IReadOnlyList<Track> tracks, string? currentId, IReadOnlyList<int>? order = null, int cursor = -1)
    {
        _open = true;
        Root.Visibility = Visibility.Visible;
        Reset(tracks, currentId, order, cursor);
        AnimateIn();
    }

    public void Hide()
    {
        if (!_open)
        {
            return;
        }

        _open = false;
        AnimateOut();
    }

    public void Reset(IReadOnlyList<Track> tracks, string? currentId, IReadOnlyList<int>? order = null, int cursor = -1)
    {
        var playOrder = BuildPlayOrder(tracks, order);
        var currentPos = FindCurrentPosition(tracks, playOrder, currentId, cursor);

        var selectedIndex = (List.SelectedItem as QueueRow)?.QueueIndex ?? -1;
        List.ItemsSource = null;
        _rows.Clear();
        QueueRow? currentRow = null;
        if (currentPos < 0)
        {
            foreach (var queueIndex in playOrder)
            {
                _rows.Add(new QueueRow(tracks[queueIndex], false, queueIndex));
            }
        }
        else
        {
            var currentQueueIndex = playOrder[currentPos];
            _rows.Add(new QueueRow("正在播放"));
            currentRow = new QueueRow(tracks[currentQueueIndex], true, currentQueueIndex);
            _rows.Add(currentRow);

            if (currentPos + 1 < playOrder.Count)
            {
                _rows.Add(new QueueRow("接下来"));
                for (var pos = currentPos + 1; pos < playOrder.Count; pos++)
                {
                    var queueIndex = playOrder[pos];
                    _rows.Add(new QueueRow(tracks[queueIndex], false, queueIndex));
                }
            }

            if (currentPos > 0)
            {
                _rows.Add(new QueueRow("已播放"));
                for (var pos = 0; pos < currentPos; pos++)
                {
                    var queueIndex = playOrder[pos];
                    _rows.Add(new QueueRow(tracks[queueIndex], false, queueIndex));
                }
            }
        }

        EmptyTextBlock.Visibility = playOrder.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = playOrder.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ClearUpcomingButton.IsEnabled = currentPos >= 0 && currentPos + 1 < playOrder.Count;
        List.ItemsSource = _rows;

        if (currentRow != null)
        {
            List.SelectedItem = currentRow;
            if (VisualTreeHelper.GetParent(List) != null)
            {
                List.ScrollIntoView(currentRow);
            }
        }
        else if (selectedIndex >= 0)
        {
            var restored = _rows.FirstOrDefault(row => row.QueueIndex == selectedIndex);
            if (restored != null)
            {
                List.SelectedItem = restored;
            }
        }
    }

    private static List<int> BuildPlayOrder(IReadOnlyList<Track> tracks, IReadOnlyList<int>? order)
    {
        var result = new List<int>(tracks.Count);
        if (order is { Count: > 0 })
        {
            foreach (var queueIndex in order)
            {
                if (queueIndex >= 0 && queueIndex < tracks.Count)
                {
                    result.Add(queueIndex);
                }
            }

            return result;
        }

        for (var index = 0; index < tracks.Count; index++)
        {
            result.Add(index);
        }

        return result;
    }

    private static int FindCurrentPosition(
        IReadOnlyList<Track> tracks,
        IReadOnlyList<int> playOrder,
        string? currentId,
        int cursor)
    {
        if (cursor >= 0 && cursor < playOrder.Count)
        {
            var track = tracks[playOrder[cursor]];
            if (currentId == null || track.Id == currentId)
            {
                return cursor;
            }
        }

        if (currentId == null)
        {
            return -1;
        }

        for (var pos = 0; pos < playOrder.Count; pos++)
        {
            if (tracks[playOrder[pos]].Id == currentId)
            {
                return pos;
            }
        }

        return -1;
    }

    private void AnimateIn()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Panel.BeginAnimation(OpacityProperty, null);
        Slide.BeginAnimation(TranslateTransform.XProperty, null);
        Panel.Opacity = 0;
        Slide.X = 18;
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, OpenDuration) { EasingFunction = ease });
        Slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(18, 0, OpenDuration) { EasingFunction = ease });
    }

    private void AnimateOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(Panel.Opacity, 0, CloseDuration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_open)
            {
                return;
            }

            Root.Visibility = Visibility.Collapsed;
            List.ItemsSource = null;
            _rows.Clear();
            Panel.BeginAnimation(OpacityProperty, null);
            Slide.BeginAnimation(TranslateTransform.XProperty, null);
            Panel.Opacity = 1;
            Slide.X = 0;
        };
        Panel.BeginAnimation(OpacityProperty, fade);
        Slide.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(Slide.X, 18, CloseDuration) { EasingFunction = ease });
    }

    private void OnBackdropClick(object sender, MouseButtonEventArgs e)
    {
        CloseRequested?.Invoke();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke();
    }

    private void OnClearUpcomingClick(object sender, RoutedEventArgs e)
    {
        ClearUpcomingRequested?.Invoke();
    }

    private void OnSelectClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is QueueRow { IsHeader: false } row)
        {
            SelectRequested?.Invoke(row.QueueIndex);
        }
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is QueueRow { IsHeader: false } row)
        {
            RemoveRequested?.Invoke(row.QueueIndex);
        }
    }
}
