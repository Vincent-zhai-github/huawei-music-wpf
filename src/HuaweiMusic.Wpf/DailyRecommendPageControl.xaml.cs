using System.Globalization;
using System.Windows;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class DailyRecommendPageControl : PageControl
{
    private DailyRecommendPage? _page;
    private IReadOnlyList<Track> _tracks = Array.Empty<Track>();
    private DateTimeOffset? _cachedAt;
    private DateTime _loadedDate;
    private string _clientVersion = MusicClient.DailyRecommendVersion12;
    private string? _loadedVersion;
    private bool _loaded;
    private int _requestId;

    public DailyRecommendPageControl()
    {
        InitializeComponent();
        UpdateDateBadge();
    }

    protected override IEnumerable<TrackListControl> FindTrackLists()
    {
        return new[] { List };
    }

    protected override void OnAttached()
    {
        Ctx!.BusyChanged += UpdateUi;
        _clientVersion = MusicClient.NormalizeDailyRecommendVersion(Ctx.Settings.Current.DailyRecommendClientVersion);
        UpdateUi();
    }

    public void Activate()
    {
        UpdateDateBadge();
        if (Ctx != null)
        {
            _clientVersion = MusicClient.NormalizeDailyRecommendVersion(Ctx.Settings.Current.DailyRecommendClientVersion);
        }

        if (_loaded && _loadedDate == DateTime.Today && _loadedVersion == _clientVersion && _tracks.Count > 0)
        {
            UpdateUi();
            return;
        }

        _ = LoadAsync(false);
    }

    public void ResetAccount()
    {
        _requestId += 1;
        _page = null;
        _tracks = Array.Empty<Track>();
        _cachedAt = null;
        _loadedDate = default;
        _loadedVersion = null;
        _loaded = false;
        List!.Reset(_tracks);
        UpdateDateBadge();
        UpdateUi();
    }

    private async Task LoadAsync(bool refresh)
    {
        if (Ctx == null)
        {
            return;
        }

        var epoch = ++_requestId;
        Ctx.SetBusy(true);
        UpdateUi();
        try
        {
            if (Ctx.Auth.CurrentSession is { } current && string.IsNullOrWhiteSpace(current.DeviceId))
            {
                var upgraded = await Ctx.Auth.RefreshAsync(forceExpired: true).ConfigureAwait(true);
                if (epoch != _requestId)
                {
                    return;
                }

                if (!upgraded.Ok || string.IsNullOrWhiteSpace(Ctx.Auth.CurrentSession?.DeviceId))
                {
                    Ctx.Notice("当前登录会话未绑定设备标识，请重新扫码登录以同步个人每日 30 首。");
                    UpdateUi();
                    return;
                }
            }

            var targetVersion = _clientVersion;
            var result = await Ctx.Music.GetDailyRecommendAsync(refresh, targetVersion).ConfigureAwait(true);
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

            _page = result.Value.Page;
            _tracks = _page.Tracks;
            _cachedAt = result.Value.Cached ? result.Value.CachedAt : null;
            _loadedDate = DateTime.Today;
            _loadedVersion = targetVersion;
            _loaded = true;
            List!.Reset(_tracks);
            UpdateUi();
        }
        finally
        {
            Ctx.SetBusy(false);
        }
    }

    private void UpdateDateBadge()
    {
        var today = DateTime.Today;
        DateMonthText.Text = string.Create(CultureInfo.InvariantCulture, $"{today.Month}月");
        DateDayText.Text = today.Day.ToString("00", CultureInfo.InvariantCulture);
    }

    private void UpdateUi()
    {
        var busy = Ctx?.Busy ?? false;
        Cover.SourceUrl = _page?.CoverUrl;
        TitleText.Text = string.IsNullOrWhiteSpace(_page?.Title) ? "每日30首" : _page!.Title;
        DescriptionText.Text = string.IsNullOrWhiteSpace(_page?.Description)
            ? "每日好歌精选 · 每日更新"
            : _page!.Description;
        MetaText.Text = _loaded
            ? $"{_tracks.Count} 首{(_cachedAt != null ? " · 缓存" : string.Empty)}"
            : busy ? "读取中…" : "尚未读取";
        PlayAllButton.Visibility = _loaded && _tracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlayAllButton.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy;
        var nextVersion = _clientVersion == MusicClient.DailyRecommendVersion12
            ? MusicClient.DailyRecommendVersion15
            : MusicClient.DailyRecommendVersion12;
        VersionToggleButton.Content = $"版本：{_clientVersion}";
        VersionToggleButton.ToolTip = $"当前推荐版本 {_clientVersion}，点击切换至 {nextVersion}";
        VersionToggleButton.IsEnabled = !busy;
        List!.EmptyText = busy
            ? "正在读取每日推荐…"
            : _loaded ? "今日暂无推荐歌曲。" : "每日推荐未能读取，请点击刷新重试。";
        List.HasMore = false;
        List.Busy = busy;
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e)
    {
        if (Ctx == null || _tracks.Count == 0)
        {
            return;
        }

        _ = Ctx.Playback.PlayAsync(_tracks, -1);
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _ = LoadAsync(true);
    }

    private void OnVersionToggleClick(object sender, RoutedEventArgs e)
    {
        if (Ctx == null)
        {
            return;
        }

        _clientVersion = _clientVersion == MusicClient.DailyRecommendVersion12
            ? MusicClient.DailyRecommendVersion15
            : MusicClient.DailyRecommendVersion12;
        _ = Ctx.Settings.UpdateAsync(settings => settings with { DailyRecommendClientVersion = _clientVersion });
        UpdateUi();
        _ = LoadAsync(false);
    }
}
