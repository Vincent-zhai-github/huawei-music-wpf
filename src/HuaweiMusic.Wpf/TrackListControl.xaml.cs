using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class ArtistItem
{
    public ArtistItem(ArtistRef artist, bool isLast)
    {
        Artist = artist;
        IsLast = isLast;
    }

    public ArtistRef Artist { get; }

    public string Name => Artist.Name;

    public bool HasId => !string.IsNullOrEmpty(Artist.Id);

    public bool IsLast { get; }
}

public sealed class TrackRow : INotifyPropertyChanged
{
    private bool _isCurrent;
    private bool _playing;
    private bool? _favorite;

    public TrackRow(Track track, int index)
    {
        Track = track;
        Index = index;
        ArtistItems = BuildArtistItems(track);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Track Track { get; }

    public int Index { get; }

    public string Number => (Index + 1).ToString("00");

    public bool IsUnavailable => !Track.Available;

    public bool IsPlayable => Track.Available;

    public bool HasAlbum => Track.Album != null;

    public string AlbumTitle => Track.Album?.Title ?? "—";

    public string DurationText => Track.DurationSeconds is { } seconds && double.IsFinite(seconds)
        ? $"{(int)Math.Floor(seconds / 60)}:{Math.Floor(seconds % 60):00}"
        : "—";

    public IReadOnlyList<ArtistItem> ArtistItems { get; }

    public string PlayTooltip => IsUnavailable ? $"无版权：{Track.Title}" : $"播放 {Track.Title}";

    public string RowTooltip
    {
        get
        {
            var artists = string.Join("、", Track.Artists.Select(artist => artist.Name));
            if (artists.Length == 0)
            {
                artists = "未知艺人";
            }

            return IsUnavailable ? $"{Track.Title}，{artists}，无版权" : $"{Track.Title}，{artists}";
        }
    }

    public string PlayGlyph => IsUnavailable ? "\uE711" : _isCurrent && _playing ? "\uE769" : "\uE768";

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value)
            {
                return;
            }

            _isCurrent = value;
            Raise(nameof(IsCurrent));
            Raise(nameof(PlayGlyph));
        }
    }

    public bool Playing
    {
        get => _playing;
        set
        {
            if (_playing == value)
            {
                return;
            }

            _playing = value;
            Raise(nameof(Playing));
            Raise(nameof(PlayGlyph));
        }
    }

    public bool? Favorite
    {
        get => _favorite;
        set
        {
            if (_favorite == value)
            {
                return;
            }

            _favorite = value;
            Raise(nameof(Favorite));
        }
    }

    private void Raise(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private static IReadOnlyList<ArtistItem> BuildArtistItems(Track track)
    {
        var items = new List<ArtistItem>();
        var artists = track.Artists;
        for (var index = 0; index < artists.Count; index++)
        {
            items.Add(new ArtistItem(artists[index], index == artists.Count - 1));
        }

        return items;
    }
}

public partial class TrackListControl : UserControl
{
    private readonly ObservableCollection<TrackRow> _rows = new();
    private IReadOnlyList<Track> _tracks = Array.Empty<Track>();
    private string? _currentTrackId;
    private bool _playing;
    private Func<string, bool?>? _favoriteOf;
    private Func<string, Task<bool?>>? _favoriteLookup;
    private readonly HashSet<string> _favoriteProbed = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _favoriteGate = new(3);
    private bool _hasMore;
    private bool _busy;

    public TrackListControl()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        List.AddHandler(
            ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler(OnListScrollChanged));
    }

    private void OnListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeight <= 0 || ScrollNearBottom == null)
        {
            return;
        }

        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 320)
        {
            ScrollNearBottom.Invoke();
        }
    }

    public event Action? ScrollNearBottom;

    public event Action<IReadOnlyList<Track>, int>? PlayRequested;

    public event Action<Track>? PlayNextRequested;

    public event Action<Track>? QueueAddRequested;

    public event Action<IReadOnlyList<Track>>? DownloadManyRequested;

    public event Action<Track>? FavoriteToggleRequested;

    public event Action<string>? ArtistRequested;

    public event Action<string>? AlbumRequested;

    public event Action? LoadMoreRequested;

    public IReadOnlyList<Track> Tracks => _tracks;

    public int SelectedIndex => List.SelectedIndex;

    public Func<string, bool?>? FavoriteOf
    {
        get => _favoriteOf;
        set
        {
            _favoriteOf = value;
            RefreshState();
        }
    }

    public Func<string, Task<bool?>>? FavoriteLookup
    {
        get => _favoriteLookup;
        set
        {
            _favoriteLookup = value;
            RefreshState();
        }
    }

    public string CurrentTrackId
    {
        get => _currentTrackId ?? string.Empty;
        set
        {
            _currentTrackId = string.IsNullOrEmpty(value) ? null : value;
            RefreshState();
        }
    }

    public bool Playing
    {
        get => _playing;
        set
        {
            _playing = value;
            RefreshState();
        }
    }

    public bool HasMore
    {
        get => _hasMore;
        set
        {
            _hasMore = value;
            UpdateLoadMore();
        }
    }

    public bool Busy
    {
        get => _busy;
        set
        {
            _busy = value;
            UpdateLoadMore();
        }
    }

    public string LoadMoreLabel { get; set; } = "加载更多";

    public string EmptyText
    {
        get => EmptyTextBlock.Text;
        set
        {
            EmptyTextBlock.Text = value;
            UpdateEmpty();
        }
    }

    public void Reset(IReadOnlyList<Track> tracks)
    {
        _tracks = tracks;
        _favoriteProbed.Clear();
        _rows.Clear();
        foreach (var track in tracks)
        {
            _rows.Add(NewRow(track, _rows.Count));
        }

        List.SelectedItem = null;
        UpdateEmpty();
        RefreshState();
    }

    public void Append(IReadOnlyList<Track> tracks)
    {
        var prefix = Math.Min(_rows.Count, tracks.Count);
        var same = true;
        for (var index = 0; index < prefix; index++)
        {
            if (_rows[index].Track.Id != tracks[index].Id)
            {
                same = false;
                break;
            }
        }

        if (!same)
        {
            Reset(tracks);
            return;
        }

        _tracks = tracks;
        for (var index = _rows.Count; index < tracks.Count; index++)
        {
            _rows.Add(NewRow(tracks[index], index));
        }

        UpdateEmpty();
        RefreshState();
    }

    public void RefreshState()
    {
        foreach (var row in _rows)
        {
            row.IsCurrent = row.Track.Id == _currentTrackId;
            row.Playing = row.IsCurrent && _playing;
            row.Favorite = _favoriteOf?.Invoke(row.Track.Id);
        }

        ProbeFavorites();
    }

    private void ProbeFavorites()
    {
        var lookup = _favoriteLookup;
        if (lookup == null)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(ProbeFavorites);
            return;
        }

        List<string>? pending = null;
        foreach (var row in _rows)
        {
            if (row.Favorite == null && _favoriteProbed.Add(row.Track.Id))
            {
                (pending ??= new List<string>()).Add(row.Track.Id);
            }
        }

        if (pending == null)
        {
            return;
        }

        foreach (var trackId in pending)
        {
            _ = ProbeFavoriteAsync(trackId, lookup);
        }
    }

    private async Task ProbeFavoriteAsync(string trackId, Func<string, Task<bool?>> lookup)
    {
        await _favoriteGate.WaitAsync().ConfigureAwait(true);
        try
        {
            var state = await lookup(trackId).ConfigureAwait(true);
            if (state != null)
            {
                ApplyFavorite(trackId, state.Value);
            }
            else
            {
                _favoriteProbed.Remove(trackId);
            }
        }
        catch (Exception)
        {
            // 收藏状态探测失败时移除已探测标记以便后续重试，不阻断列表展示。
            _favoriteProbed.Remove(trackId);
        }
        finally
        {
            _favoriteGate.Release();
        }
    }

    private void ApplyFavorite(string trackId, bool favorite)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplyFavorite(trackId, favorite));
            return;
        }

        foreach (var row in _rows)
        {
            if (string.Equals(row.Track.Id, trackId, StringComparison.Ordinal))
            {
                row.Favorite = favorite;
            }
        }
    }

    private TrackRow NewRow(Track track, int index)
    {
        return new TrackRow(track, index);
    }

    private void UpdateEmpty()
    {
        EmptyTextBlock.Visibility = _rows.Count == 0 && EmptyText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateLoadMore()
    {
        LoadMorePanel.Visibility = _hasMore && _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LoadMoreButton.IsEnabled = !_busy;
        LoadMoreButton.Content = _busy ? "正在读取…" : LoadMoreLabel;
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (List.SelectedItem is TrackRow row)
        {
            PlayRequested?.Invoke(_tracks, row.Index);
        }
    }

    private void OnPlayClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TrackRow row)
        {
            PlayRequested?.Invoke(_tracks, row.Index);
        }
    }

    private void OnPlayNextClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TrackRow row)
        {
            PlayNextRequested?.Invoke(row.Track);
        }
    }

    private void OnMenuPlayClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            PlayRequested?.Invoke(_tracks, row.Index);
        }
    }

    private void OnMenuPlayNextClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            PlayNextRequested?.Invoke(row.Track);
        }
    }

    private void OnMenuAddToQueueClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            QueueAddRequested?.Invoke(row.Track);
        }
    }

    private void OnMenuDownloadClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row)
        {
            var tracks = DownloadCandidates(row);
            if (tracks.Count > 0)
            {
                DownloadManyRequested?.Invoke(tracks);
            }
        }
    }

    private void OnTrackMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || DownloadItemOf(menu) is not { } download)
        {
            return;
        }

        if (menu.PlacementTarget is not FrameworkElement target
            || target.DataContext is not TrackRow row)
        {
            download.Header = "下载";
            download.IsEnabled = false;
            return;
        }

        var tracks = DownloadCandidates(row);
        download.Header = tracks.Count > 1 ? $"下载所选 {tracks.Count} 首" : "下载";
        download.IsEnabled = tracks.Count > 0;
    }

    private static MenuItem? DownloadItemOf(ContextMenu menu)
    {
        foreach (var item in menu.Items)
        {
            if (item is MenuItem entry
                && entry.Header is string header
                && header.StartsWith("下载", StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    private List<Track> DownloadCandidates(TrackRow row)
    {
        var selected = List.SelectedItems;
        IEnumerable<TrackRow> rows = selected.Count > 0 && selected.Contains(row)
            ? selected.Cast<TrackRow>()
            : [row];
        return rows
            .Where(item => item.Track.Available)
            .Select(item => item.Track)
            .ToList();
    }

    private static TrackRow? RowOf(object sender)
    {
        if (sender is not MenuItem item)
        {
            return null;
        }

        if (item.DataContext is TrackRow direct)
        {
            return direct;
        }

        return item.Parent is ContextMenu { PlacementTarget: FrameworkElement target }
            ? target.DataContext as TrackRow
            : null;
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TrackRow row)
        {
            FavoriteToggleRequested?.Invoke(row.Track);
        }
    }

    private void OnArtistClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ArtistItem item && item.Artist.Id is { } id)
        {
            ArtistRequested?.Invoke(id);
        }
    }

    private void OnAlbumClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TrackRow row && row.Track.Album is { } album)
        {
            AlbumRequested?.Invoke(album.Id);
        }
    }

    private void OnLoadMoreClick(object sender, RoutedEventArgs e)
    {
        LoadMoreRequested?.Invoke();
    }
}
