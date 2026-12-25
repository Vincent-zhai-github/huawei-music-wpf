using System.Windows;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class AlbumPageControl : PageControl
{
    private const int PageSize = 50;

    private string _albumId = string.Empty;
    private AlbumSummary? _album;
    private IReadOnlyList<Track> _tracks = Array.Empty<Track>();
    private bool _hasMore;
    private bool _loaded;
    private int _nextStart;
    private int _requestId;

    public AlbumPageControl()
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
        List.LoadMoreRequested += () => _ = LoadAsync(_nextStart, true);
    }

    public void ResetAccount()
    {
        _requestId += 1;
        _albumId = string.Empty;
        _album = null;
        _tracks = Array.Empty<Track>();
        _hasMore = false;
        _loaded = false;
        _nextStart = 0;
        List!.Reset(_tracks);
        UpdateUi();
    }

    public void Show(string albumId)
    {
        _requestId += 1;
        _albumId = albumId;
        _album = null;
        _tracks = Array.Empty<Track>();
        _hasMore = false;
        _loaded = false;
        _nextStart = 0;
        List!.Reset(_tracks);
        UpdateUi();
        _ = LoadAsync(0, false);
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        Ctx?.NavigateBack();
    }

    private async Task LoadAsync(int start, bool append)
    {
        var epoch = _requestId;
        var albumId = _albumId;
        Ctx!.SetBusy(true);
        try
        {
            var result = await Ctx.Music.GetAlbumAsync(albumId, start, PageSize).ConfigureAwait(true);
            if (epoch != _requestId)
            {
                return;
            }

            if (!result.Ok || result.Value == null)
            {
                Ctx.Notice(result.Error!.Message);
                UpdateUi();
                return;
            }

            var detail = result.Value;
            _album = detail.Album;
            if (append)
            {
                var page = new FavoritesPage<Track>(detail.Tracks, detail.NextStart, detail.HasMore, null);
                _tracks = FavoritesPagination.MergeFavoritesPage(_tracks, page, track => track.Id).Tracks;
                _hasMore = detail.HasMore;
            }
            else
            {
                _tracks = detail.Tracks;
                _hasMore = detail.HasMore;
            }

            _nextStart = detail.NextStart;
            _loaded = true;
            List!.Reset(_tracks);
            UpdateUi();
        }
        finally
        {
            Ctx.SetBusy(false);
        }
    }

    private void UpdateUi()
    {
        var busy = Ctx?.Busy ?? false;
        Cover.SourceUrl = _album?.CoverUrl;
        TitleText.Text = _album?.Title ?? "专辑详情";
        if (_loaded && _album != null)
        {
            var artists = string.Join(" / ", _album.Artists.Select(artist => artist.Name));
            if (artists.Length == 0)
            {
                artists = "未知艺人";
            }

            MetaText.Text = $"{artists} · {_tracks.Count} 首{(_hasMore ? "以上" : string.Empty)}";
        }
        else
        {
            MetaText.Text = "读取中…";
        }

        PlayButton.Visibility = _loaded && _tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.Content = _hasMore ? $"播放已加载 {_tracks.Count} 首" : "播放全部";
        PlayButton.IsEnabled = !busy;
        List!.EmptyText = busy
            ? "正在读取专辑…"
            : _loaded ? "专辑暂无曲目。" : "专辑未能读取，请重试。";
        List.HasMore = _hasMore;
        List.Busy = busy;
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        _ = Ctx!.Playback.PlayAsync(_tracks, -1);
    }
}
