using System.Windows;
using System.Windows.Controls;

namespace HuaweiMusic.Wpf;

public class PageControl : UserControl
{
    private AppContext? _ctx;
    private readonly List<TrackListControl> _lists = new();

    public AppContext? Ctx => _ctx;

    public void Attach(AppContext ctx)
    {
        if (_ctx != null)
        {
            return;
        }

        _ctx = ctx;
        foreach (var list in FindTrackLists())
        {
            list.FavoriteOf = id => _ctx.FavoriteOf(id);
            list.FavoriteLookup = id => _ctx.EnsureFavoriteStateAsync(id);
            list.PlayRequested += (tracks, index) => _ = _ctx!.Playback.PlayAsync(tracks, index);
            list.PlayNextRequested += track => _ = _ctx!.Playback.PlayNextAsync(track);
            list.QueueAddRequested += track => _ = _ctx!.Playback.AddToQueueAsync(track);
            list.DownloadManyRequested += tracks => _ctx!.RequestDownloadMany(tracks);
            list.FavoriteToggleRequested += track =>
                _ = _ctx!.ToggleFavoriteAsync(track, _ctx.FavoriteOf(track.Id) != true);
            list.ArtistRequested += id => _ctx.Navigate(new AppView(AppViewKind.Artist, ArtistId: id));
            list.AlbumRequested += id => _ctx.Navigate(new AppView(AppViewKind.Album, AlbumId: id));
            _lists.Add(list);
        }

        AppServices.Playback.SnapshotChanged += OnPlaybackSnapshot;
        _ctx.FavoriteChanged += OnFavoriteChanged;
        OnAttached();
    }

    private void OnFavoriteChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshFavoriteState);
            return;
        }

        RefreshFavoriteState();
    }

    private void RefreshFavoriteState()
    {
        foreach (var list in _lists)
        {
            list.RefreshState();
        }
    }

    protected virtual void OnAttached()
    {
    }

    private void OnPlaybackSnapshot(PlaybackSnapshot snapshot)
    {
        foreach (var list in _lists)
        {
            list.CurrentTrackId = snapshot.Track?.Id ?? string.Empty;
            list.Playing = snapshot.Playing;
        }
    }

    protected virtual IEnumerable<TrackListControl> FindTrackLists()
    {
        return Array.Empty<TrackListControl>();
    }
}
