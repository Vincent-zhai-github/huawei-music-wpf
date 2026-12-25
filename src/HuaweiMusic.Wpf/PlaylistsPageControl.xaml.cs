using System.Globalization;
using System.Windows;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class PlaylistsPageControl : PageControl
{
    private static readonly CultureInfo ZhCn = CultureInfo.GetCultureInfo("zh-CN");

    private IReadOnlyList<Playlist> _playlists = Array.Empty<Playlist>();
    private bool _truncated;
    private bool _loaded;
    private bool _creating;
    private bool _refreshing;
    private DateTimeOffset? _cachedAt;

    public PlaylistsPageControl()
    {
        InitializeComponent();
    }

    protected override IEnumerable<TrackListControl> FindTrackLists()
    {
        return Array.Empty<TrackListControl>();
    }

    protected override void OnAttached()
    {
        Ctx!.BusyChanged += UpdateUi;
        Grid.PlaylistRequested += playlist =>
            Ctx.Navigate(new AppView(AppViewKind.Playlist, playlist));
        Grid.EmptyText = "还没有歌单。";
    }

    public void Activate()
    {
        _ = LoadAsync(false);
    }

    public void ResetAccount(bool authenticated)
    {
        _playlists = Array.Empty<Playlist>();
        _truncated = false;
        _loaded = false;
        _creating = false;
        _cachedAt = null;
        NameBox.Clear();
        Grid.Reset(_playlists);
        UpdateUi();
        if (authenticated)
        {
            Activate();
        }
    }

    private async Task LoadAsync(bool refresh)
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        Ctx!.SetBusy(true);
        var result = await Ctx.Music.GetPlaylistsAsync(refresh).ConfigureAwait(true);
        if (result.Ok && result.Value != null)
        {
            _playlists = result.Value.Playlists;
            _truncated = result.Value.Truncated;
            _cachedAt = result.Value.Cached && result.Value.CachedAt != null
                ? result.Value.CachedAt
                : null;
            _loaded = true;
            Grid.Reset(_playlists);
        }
        else
        {
            Ctx.Notice(result.Error!.Message);
        }

        _refreshing = false;
        Ctx.SetBusy(false);
        UpdateUi();
    }

    private async Task CreateAsync()
    {
        var queue = Ctx!.Playback.Snapshot().Queue;
        var trackIds = queue.Select(track => track.Id).Distinct().ToList();
        if (trackIds.Count == 0)
        {
            Ctx.Notice("请先建立播放队列，首版创建歌单至少需要一首歌曲。");
            return;
        }

        if (Ctx.Busy)
        {
            return;
        }

        var name = NameBox.Text;
        Ctx.SetBusy(true);
        var result = await Ctx.Music.CreatePlaylistAsync(name, trackIds).ConfigureAwait(true);
        Ctx.SetBusy(false);
        if (!result.Ok || result.Value == null)
        {
            Ctx.Notice(result.Error!.Message);
            return;
        }

        Ctx.Notice($"已创建歌单「{name}」，包含 {trackIds.Count} 首歌曲。");
        NameBox.Clear();
        _creating = false;
        UpdateUi();
        await LoadAsync(true).ConfigureAwait(true);
    }

    private void UpdateUi()
    {
        var busy = Ctx?.Busy ?? false;
        HeadText.Text = _loaded
            ? $"{_playlists.Count} 个歌单{(_truncated ? " · 仅显示部分" : string.Empty)}{(_cachedAt != null ? " · 缓存" : string.Empty)}"
            : "歌单尚未读取";
        CachedHint.Text = _cachedAt != null
            ? $"显示本地缓存（{_cachedAt.Value.LocalDateTime.ToString("T", ZhCn)}）"
            : string.Empty;
        CachedHint.Visibility = _cachedAt != null ? Visibility.Visible : Visibility.Collapsed;
        CreateButton.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy;
        CreatePanel.Visibility = _creating ? Visibility.Visible : Visibility.Collapsed;
        var queueCount = Ctx?.Playback.Snapshot().Queue.Count ?? 0;
        QueueHint.Text = $"首版使用当前播放队列（{queueCount} 首）作为初始歌曲。";
        ConfirmButton.IsEnabled = !busy && NameBox.Text.Trim().Length > 0;
    }

    private void OnCreateToggleClick(object sender, RoutedEventArgs e)
    {
        _creating = !_creating;
        UpdateUi();
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _ = LoadAsync(true);
    }

    private void OnConfirmCreateClick(object sender, RoutedEventArgs e)
    {
        _ = CreateAsync();
    }

    private void OnCancelCreateClick(object sender, RoutedEventArgs e)
    {
        _creating = false;
        UpdateUi();
    }

    private void OnNameChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateUi();
    }
}
