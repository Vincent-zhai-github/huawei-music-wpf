using System.Windows;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class ArtistPageControl : PageControl
{
    private string _artistId = string.Empty;
    private ArtistSummary? _artist;
    private IReadOnlyList<Track> _tracks = Array.Empty<Track>();
    private IReadOnlyList<AlbumEntry> _albums = Array.Empty<AlbumEntry>();
    private bool _loaded;
    private int _requestId;

    public ArtistPageControl()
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
        AlbumGrid.PlaylistRequested += playlist =>
            Ctx.Navigate(new AppView(AppViewKind.Album, AlbumId: playlist.Id));
        List.EmptyText = "歌手信息读取中或没有曲目。";
    }

    public void ResetAccount()
    {
        _requestId += 1;
        _artistId = string.Empty;
        _artist = null;
        _tracks = Array.Empty<Track>();
        _albums = Array.Empty<AlbumEntry>();
        _loaded = false;
        List!.Reset(_tracks);
        AlbumGrid.Reset(Array.Empty<Playlist>());
        UpdateUi();
    }

    public void Show(string artistId)
    {
        _requestId += 1;
        _artistId = artistId;
        _artist = null;
        _tracks = Array.Empty<Track>();
        _albums = Array.Empty<AlbumEntry>();
        _loaded = false;
        List!.Reset(_tracks);
        AlbumGrid.Reset(Array.Empty<Playlist>());
        UpdateUi();
        _ = LoadAsync();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        Ctx?.NavigateBack();
    }

    private async Task LoadAsync()
    {
        var epoch = _requestId;
        var artistId = _artistId;
        Ctx!.SetBusy(true);
        try
        {
            var result = await Ctx.Music.GetArtistAsync(artistId).ConfigureAwait(true);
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
            _artist = detail.Artist;
            _tracks = detail.Tracks;
            _albums = detail.Albums;
            _loaded = true;
            List!.Reset(_tracks);
            AlbumGrid.Reset(_albums.Select(album => new Playlist(
                album.Id, album.Title, album.CoverUrl, album.Count, PlaylistKind.Unknown, null)).ToList());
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
        Cover.SourceUrl = _artist?.CoverUrl;
        TitleText.Text = _artist?.Name ?? "歌手详情";
        MetaText.Text = _loaded
            ? $"{_tracks.Count} 首歌曲样本{(_albums.Count > 0 ? $" · {_albums.Count} 张专辑" : string.Empty)}"
            : "读取中…";
        PlayButton.Visibility = _loaded && _tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayButton.IsEnabled = !busy;
        AlbumsPanel.Visibility = _loaded && _albums.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        List!.EmptyText = "歌手信息读取中或没有曲目。";
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        _ = Ctx!.Playback.PlayAsync(_tracks, -1);
    }
}
