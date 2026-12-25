using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class SearchPageControl : PageControl
{
    private const int PageSize = 30;

    private IReadOnlyList<Track> _tracks = Array.Empty<Track>();
    private bool _hasMore;
    private bool _searched;
    private bool _running;
    private int _nextStart;
    private int _requestId;
    private string? _lastQuery;
    private string? _pendingQuery;

    public SearchPageControl()
    {
        InitializeComponent();
    }

    protected override IEnumerable<TrackListControl> FindTrackLists()
    {
        return new[] { List };
    }

    protected override void OnAttached()
    {
        Ctx!.BusyChanged += UpdateUi;
        List.LoadMoreRequested += () => _ = RunAsync(_nextStart, true);
        List.LoadMoreLabel = "加载更多结果";
        List.EmptyText = "输入关键词后开始搜索。";
    }

    public void ResetAccount()
    {
        _tracks = Array.Empty<Track>();
        _hasMore = false;
        _searched = false;
        _nextStart = 0;
        _requestId += 1;
        _lastQuery = null;
        _pendingQuery = null;
        if (_running)
        {
            _running = false;
            Ctx?.SetBusy(false);
        }

        SearchBox.Clear();
        List!.Reset(_tracks);
        UpdateUi();
    }

    public void Show(string? query)
    {
        var clean = (query ?? string.Empty).Trim();
        if (clean.Length == 0)
        {
            return;
        }

        if (clean == _lastQuery && _searched && SearchBox.Text.Trim() == clean)
        {
            return;
        }

        SearchBox.Text = clean;
        _ = RunAsync(0, false);
    }

    private async Task RunAsync(int start, bool append)
    {
        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }

        if (_running)
        {
            if (!append)
            {
                _pendingQuery = query;
            }

            return;
        }

        _pendingQuery = null;
        var epoch = ++_requestId;
        _running = true;
        Ctx!.SetBusy(true);
        try
        {
            var result = await Ctx.Music.GetSearchAsync(query, start, PageSize).ConfigureAwait(true);
            if (epoch != _requestId)
            {
                return;
            }

            if (!result.Ok || result.Value == null)
            {
                Ctx.Notice(result.Error!.Message);
                return;
            }

            var page = result.Value;
            if (append)
            {
                var known = new HashSet<string>(_tracks.Select(track => track.Id), StringComparer.Ordinal);
                var appended = page.Tracks.Where(track => known.Add(track.Id)).ToList();
                _tracks = _tracks.Concat(appended).ToList();
            }
            else
            {
                _tracks = page.Tracks;
            }

            _nextStart = page.NextStart;
            _hasMore = page.HasMore;
            _searched = true;
            _lastQuery = query;
            if (page.Tracks.Count == 0 && !append)
            {
                Ctx.Notice("没有找到匹配的歌曲。");
            }

            List!.Reset(_tracks);
        }
        finally
        {
            if (epoch == _requestId)
            {
                _running = false;
                Ctx.SetBusy(false);
                UpdateUi();
            }
        }

        if (_pendingQuery is { Length: > 0 } next && next != query)
        {
            _pendingQuery = null;
            await RunAsync(0, false).ConfigureAwait(true);
        }
    }

    private void UpdateUi()
    {
        var busy = Ctx?.Busy ?? false;
        SearchButton.IsEnabled = !busy && SearchBox.Text.Trim().Length > 0;
        PlayAllPanel.Visibility = _tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayAllButton.Content = BuildPlayAllContent(_hasMore ? $"播放已加载 {_tracks.Count} 首" : "播放全部");
        PlayAllButton.IsEnabled = !busy;
        List!.EmptyText = _searched ? "没有找到匹配的歌曲。" : "输入关键词后开始搜索。";
        List.HasMore = _hasMore;
        List.Busy = busy;
    }

    private void OnSearchTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateUi();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = RunAsync(0, false);
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e)
    {
        _ = RunAsync(0, false);
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        _ = Ctx!.Playback.PlayAsync(_tracks, -1);
    }

    private static object BuildPlayAllContent(string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = "\uE768",
            FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        });
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }
}
