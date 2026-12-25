using System.Windows;
using System.Windows.Input;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class PlaylistDetailPageControl : PageControl
{
    private const int PageSize = 50;

    private Playlist _playlist = new("", "", null, null, PlaylistKind.Owned, null);
    private IReadOnlyList<Track> _tracks = Array.Empty<Track>();
    private bool _hasMore;
    private bool _loaded;
    private int _nextStart;
    private DateTimeOffset? _cachedAt;
    private bool _filling;
    private int _requestId;

    public PlaylistDetailPageControl()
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
        List.LoadMoreRequested += () => _ = LoadAsync(_nextStart, true, false);
    }

    public void ResetAccount()
    {
        _requestId += 1;
        _playlist = new("", "", null, null, PlaylistKind.Owned, null);
        _tracks = Array.Empty<Track>();
        _hasMore = false;
        _loaded = false;
        _cachedAt = null;
        _filling = false;
        _nextStart = 0;
        List!.Reset(_tracks);
        UpdateUi();
    }

    public void Show(Playlist playlist)
    {
        _requestId += 1;
        _playlist = playlist;
        _tracks = Array.Empty<Track>();
        _hasMore = false;
        _loaded = false;
        _cachedAt = null;
        _filling = false;
        _nextStart = 0;
        List!.Reset(_tracks);
        UpdateUi();
        _ = LoadAsync(0, false, false);
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        Ctx?.NavigateBack();
    }

    private async Task<bool> LoadAsync(int start, bool append, bool refresh)
    {
        var epoch = _requestId;
        var playlistId = _playlist.Id;
        var kind = _playlist.Kind;
        Ctx!.SetBusy(true);
        try
        {
            var result = await Ctx.Music
                .GetPlaylistDetailAsync(playlistId, kind, start, PageSize, refresh)
                .ConfigureAwait(true);
            if (epoch != _requestId)
            {
                return false;
            }

            if (!result.Ok || result.Value == null)
            {
                Ctx.Notice(result.Error!.Message);
                UpdateUi();
                return false;
            }

            var detail = result.Value.Detail;
            IReadOnlyList<Track> mergedTracks;
            if (append)
            {
                var page = new FavoritesPage<Track>(detail.Tracks, detail.NextStart, detail.HasMore, null);
                mergedTracks = FavoritesPagination.MergeFavoritesPage(_tracks, page, track => track.Id).Tracks;
                _hasMore = detail.HasMore && mergedTracks.Count > _tracks.Count;
            }
            else
            {
                mergedTracks = detail.Tracks;
                _hasMore = detail.HasMore;
            }

            _tracks = mergedTracks;
            _cachedAt = result.Value.Cached && result.Value.CachedAt != null ? result.Value.CachedAt : null;
            _nextStart = detail.NextStart;
            _loaded = true;
            List!.Reset(_tracks);
            UpdateUi();
            return true;
        }
        finally
        {
            Ctx.SetBusy(false);
        }
    }

    private async Task RemoveAsync()
    {
        if (Ctx!.Busy)
        {
            return;
        }

        var playlistId = _playlist.Id;
        var title = _playlist.Title;
        Ctx.SetBusy(true);
        var result = await Ctx.Music.DeletePlaylistAsync(playlistId).ConfigureAwait(true);
        Ctx.SetBusy(false);
        if (!result.Ok || result.Value == null)
        {
            Ctx.Notice(result.Error!.Message);
            return;
        }

        Ctx.Notice($"已删除歌单「{title}」。");
        Ctx.Navigate(new AppView(AppViewKind.Playlists));
    }

    private void UpdateUi()
    {
        var busy = Ctx?.Busy ?? false;
        Cover.SourceUrl = _playlist.CoverUrl;
        KindText.Text = _playlist.Kind switch
        {
            PlaylistKind.Owned => "自建歌单",
            PlaylistKind.Collected => "收藏歌单",
            _ => "榜单",
        };
        TitleText.Text = _playlist.Title;
        MetaText.Text = _loaded
            ? $"{_tracks.Count} 首{(_hasMore ? "以上" : string.Empty)}{(_cachedAt != null ? " · 缓存" : string.Empty)}"
            : "读取中…";
        var isOwned = _playlist.Kind == PlaylistKind.Owned;
        PlayButton.Visibility = _loaded && _tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.Content = _filling ? $"正在准备 {_tracks.Count} 首…" : "播放全部";
        PlayButton.IsEnabled = !busy && !_filling;
        RefreshButton.IsEnabled = !busy;
        DeleteButton.Visibility = isOwned ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.IsEnabled = !busy;
        List!.Visibility = Visibility.Visible;
        var noun = _playlist.Kind == PlaylistKind.Chart ? "榜单" : "歌单";
        List.EmptyText = busy
            ? $"正在读取{noun}…"
            : _loaded ? $"该{noun}暂无歌曲。" : $"{noun}未能读取，请刷新重试。";
        List.HasMore = _hasMore;
        List.Busy = busy;
    }

    private async Task PlayAllAsync()
    {
        if (Ctx == null || _filling || _tracks.Count == 0)
        {
            return;
        }

        var epoch = _requestId;
        _filling = true;
        UpdateUi();
        try
        {
            var rounds = 0;
            while (_hasMore && rounds < 10)
            {
                rounds += 1;
                var before = _tracks.Count;
                var loaded = await LoadAsync(_nextStart, true, false).ConfigureAwait(true);
                if (!loaded || epoch != _requestId)
                {
                    return;
                }

                if (_tracks.Count == before)
                {
                    break;
                }
            }

            if (epoch != _requestId)
            {
                return;
            }

            if (_tracks.Count > 0)
            {
                await Ctx.Playback.PlayAsync(_tracks, -1).ConfigureAwait(true);
            }
        }
        finally
        {
            if (epoch == _requestId)
            {
                _filling = false;
                UpdateUi();
            }
        }
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        _ = PlayAllAsync();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _ = LoadAsync(0, false, true);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        ConfirmTitle.Text = "删除歌单";
        ConfirmText.Text = $"确认删除自建歌单「{_playlist.Title}」？此操作会同时移除歌单内的曲目集合，但不会删除歌曲本身。";
        ConfirmOverlay.Visibility = Visibility.Visible;
    }

    private void OnConfirmDeleteClick(object sender, RoutedEventArgs e)
    {
        ConfirmOverlay.Visibility = Visibility.Collapsed;
        _ = RemoveAsync();
    }

    private void OnCancelDeleteClick(object sender, RoutedEventArgs e)
    {
        ConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnBackdropClick(object sender, MouseButtonEventArgs e)
    {
        ConfirmOverlay.Visibility = Visibility.Collapsed;
    }
}
