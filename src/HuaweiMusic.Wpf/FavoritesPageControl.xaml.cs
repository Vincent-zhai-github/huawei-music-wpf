using System.Globalization;
using System.Windows;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class FavoritesPageControl : PageControl
{
    private const int PageSize = 50;

    private static readonly CultureInfo ZhCn = CultureInfo.GetCultureInfo("zh-CN");

    private IReadOnlyList<Track> _tracks = Array.Empty<Track>();
    private IReadOnlyList<Track> _visible = Array.Empty<Track>();
    private string _filter = string.Empty;
    private bool _hasMore;
    private bool _loaded;
    private bool _loading;
    private long? _total;
    private bool _truncated;
    private bool _counting;
    private bool _countError;
    private string _error = string.Empty;
    private bool _filling;
    private int _nextStart;
    private int _requestId;
    private bool _pending;
    private bool _refreshPending;
    private bool _retryRefresh;
    private bool _retryAppend;
    private long _seenRevision;

    public FavoritesPageControl()
    {
        InitializeComponent();
        List.ScrollNearBottom += () => _ = LoadAsync(false, true);
    }

    protected override IEnumerable<TrackListControl> FindTrackLists()
    {
        return new[] { List };
    }

    protected override void OnAttached()
    {
        Ctx!.FavoriteChanged += OnFavoriteChanged;
        Ctx.BusyChanged += UpdateUi;
        UpdateUi();
    }

    public void Activate()
    {
        if (!_loaded && !_loading && !_pending)
        {
            _ = LoadAsync(false, false);
        }
    }

    public void ResetAccount(bool authenticated)
    {
        _requestId += 1;
        _pending = false;
        _refreshPending = false;
        _filling = false;
        _tracks = Array.Empty<Track>();
        _visible = Array.Empty<Track>();
        _filter = string.Empty;
        _hasMore = false;
        _loaded = false;
        _loading = false;
        _total = null;
        _truncated = false;
        _counting = false;
        _countError = false;
        _error = string.Empty;
        _nextStart = 0;
        _seenRevision = 0;
        FilterBox.Clear();
        _visible = Array.Empty<Track>();
        List!.Reset(_visible);
        UpdateUi();
        if (authenticated)
        {
            Activate();
        }
    }

    private void OnFavoriteChanged()
    {
        if (Ctx == null || Ctx.Auth.CurrentSession == null)
        {
            return;
        }

        var revision = Ctx.FavoriteRevision;
        if (revision == _seenRevision)
        {
            return;
        }

        _seenRevision = revision;
        if (_filling)
        {
            _filling = false;
        }

        if (_pending)
        {
            _refreshPending = true;
        }
        else
        {
            _ = LoadAsync(true, false);
        }

        UpdateUi();
    }

    private async Task CountAsync(int epoch)
    {
        _counting = true;
        _countError = false;
        UpdateUi();
        var result = await Ctx!.Music.GetFavoritesSummaryAsync().ConfigureAwait(true);
        if (epoch != _requestId)
        {
            return;
        }

        if (result.Ok && result.Value != null)
        {
            _total = result.Value.Truncated ? null : result.Value.Total;
            _truncated = result.Value.Truncated;
        }
        else
        {
            _countError = true;
        }

        _counting = false;
        UpdateUi();
    }

    private async Task<bool> LoadAsync(bool refresh, bool append)
    {
        if (_pending || (append && !_hasMore))
        {
            return false;
        }

        var epoch = refresh ? ++_requestId : _requestId;
        _pending = true;
        _loading = true;
        _error = string.Empty;
        _retryRefresh = refresh;
        _retryAppend = append;
        if (refresh)
        {
            _total = null;
            _truncated = false;
            _countError = false;
        }

        UpdateUi();
        try
        {
            var start = append ? _nextStart : 0;
            var result = await Ctx!.Music.GetFavoritesAsync(start, PageSize, refresh).ConfigureAwait(true);
            if (epoch != _requestId)
            {
                return false;
            }

            if (!result.Ok || result.Value == null)
            {
                _error = result.Error!.Message;
                return false;
            }

            var page = result.Value;
            var merged = FavoritesPagination.MergeFavoritesPage(
                append ? _tracks : Array.Empty<Track>(), page, track => track.Id);
            _tracks = merged.Tracks;
            _hasMore = merged.HasMore;
            _nextStart = merged.NextStart;
            _loaded = true;
            foreach (var track in page.Tracks)
            {
                Ctx.SetFavoriteState(track.Id, true);
            }

            if (page.Truncated)
            {
                _truncated = true;
            }
            else if (page.Total is { } total)
            {
                _total = total;
            }

            if (!page.HasMore)
            {
                _total = page.Truncated ? null : page.Total ?? _tracks.Count;
            }
            else if (append && !merged.HasMore)
            {
                _retryRefresh = true;
                _retryAppend = false;
                _error = "服务端没有返回新的收藏，已暂停加载；请刷新核对。";
                return false;
            }

            if (!append && page.HasMore)
            {
                _ = CountAsync(epoch);
            }

            ApplyFilter();

            return true;
        }
        finally
        {
            if (epoch == _requestId)
            {
                _pending = false;
                _loading = false;
                UpdateUi();
                if (_refreshPending)
                {
                    _refreshPending = false;
                    _ = LoadAsync(true, false);
                }
            }
        }
    }

    private async Task PlayAllAsync()
    {
        if (_pending || _filling)
        {
            return;
        }

        _filling = true;
        UpdateUi();
        var epoch = _requestId;
        try
        {
            while (_hasMore && _filling && epoch == _requestId)
            {
                if (!await LoadAsync(false, true).ConfigureAwait(true))
                {
                    return;
                }
            }

            if (_filling && epoch == _requestId && _visible.Count > 0)
            {
                await Ctx!.Playback.PlayAsync(_visible, -1).ConfigureAwait(true);
            }
        }
        finally
        {
            _filling = false;
            UpdateUi();
        }
    }

    private void ApplyFilter()
    {
        _visible = DiscoveryMath.FilterTracks(_tracks, _filter);
        List?.Reset(_visible);
        UpdateUi();
    }

    private void UpdateUi()
    {
        var filtering = _filter.Length > 0;
        TotalText.Text = _truncated
            ? $"我的收藏（服务端最多返回 {FavoritesCatalog<Track>.ServerLimit.ToString("N0", ZhCn)} 首歌曲）"
            : _total == null
                ? "我的收藏"
                : $"共 {_total.Value.ToString("N0", ZhCn)} 首收藏";
        var suffix = _counting
            ? " · 正在统计总数…"
            : _truncated ? " · 已达服务端单类上限，可能未包含更早收藏" : string.Empty;
        LoadedText.Text = _loaded
            ? filtering
                ? $"找到 {_visible.Count.ToString("N0", ZhCn)} 首 / 共 {_tracks.Count.ToString("N0", ZhCn)} 首{suffix}"
                : $"已加载 {_tracks.Count.ToString("N0", ZhCn)} 首{suffix}"
            : _loading ? $"正在读取首批歌曲…{suffix}" : $"尚未读取{suffix}";
        CountRetryButton.Visibility = _countError ? Visibility.Visible : Visibility.Collapsed;
        PlayAllButton.Visibility = _visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayAllButton.Content = _filling
            ? $"正在准备 {_visible.Count.ToString("N0", ZhCn)} 首…"
            : filtering
                ? $"播放筛选结果（{_visible.Count.ToString("N0", ZhCn)} 首）"
                : "播放全部";
        PlayAllButton.IsEnabled = !_loading && !_filling;
        CancelFillButton.Visibility = _filling ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.IsEnabled = !_loading && !_filling;
        ErrorPanel.Visibility = _error.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Text = _error;
        List!.EmptyText = _loaded
            ? filtering ? "没有匹配的收藏歌曲。" : "还没有收藏歌曲，可以搜索后添加收藏。"
            : _loading ? "正在读取收藏…" : "收藏未能读取，请重试。";
    }

    private void OnFilterChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _filter = (FilterBox.Text ?? string.Empty).Trim();
        ApplyFilter();
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        _ = PlayAllAsync();
    }

    private void OnCancelFillClick(object sender, RoutedEventArgs e)
    {
        _filling = false;
        UpdateUi();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _ = LoadAsync(true, false);
    }

    private void OnRetryLoadClick(object sender, RoutedEventArgs e)
    {
        _ = LoadAsync(_retryRefresh, _retryAppend);
    }

    private void OnCountRetryClick(object sender, RoutedEventArgs e)
    {
        _ = CountAsync(_requestId);
    }
}
