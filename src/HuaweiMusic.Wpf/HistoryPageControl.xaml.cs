using System.Windows;
using System.Windows.Threading;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class HistoryPageControl : PageControl
{
    private bool _remoteTab;
    private IReadOnlyList<Track> _remote = Array.Empty<Track>();
    private bool _loadedRemote;
    private bool _loadingRemote;
    private int _requestId;

    public HistoryPageControl()
    {
        InitializeComponent();
    }

    protected override IEnumerable<TrackListControl> FindTrackLists()
    {
        return new[] { LocalList, RemoteList };
    }

    protected override void OnAttached()
    {
        Ctx!.LocalHistoryChanged += entries =>
            Dispatcher.BeginInvoke(() =>
            {
                LocalList.Reset(entries);
                UpdateTabVisual();
            });
        RemoteList.LoadMoreRequested += () => { };
        UpdateTabVisual();
    }

    public void ResetAccount()
    {
        _requestId += 1;
        _remoteTab = false;
        _remote = Array.Empty<Track>();
        _loadedRemote = false;
        _loadingRemote = false;
        LocalList.Reset(Array.Empty<Track>());
        RemoteList.Reset(_remote);
        UpdateTabVisual();
    }

    public void Show()
    {
        UpdateTabVisual();
        if (!_remoteTab || _loadedRemote || _loadingRemote)
        {
            return;
        }

        _ = LoadRemoteAsync();
    }

    private async Task LoadRemoteAsync()
    {
        var epoch = _requestId;
        _loadingRemote = true;
        Ctx!.SetBusy(true);
        try
        {
            var result = await Ctx.Music.GetRemoteHistoryAsync().ConfigureAwait(true);
            if (epoch != _requestId)
            {
                return;
            }

            if (!result.Ok || result.Value == null)
            {
                Ctx.Notice(result.Error!.Message);
                UpdateTabVisual();
                return;
            }

            _remote = result.Value.Tracks;
            _loadedRemote = true;
            RemoteList.Reset(_remote);
            UpdateTabVisual();
        }
        finally
        {
            if (epoch == _requestId)
            {
                _loadingRemote = false;
            }

            Ctx.SetBusy(false);
        }
    }

    private void UpdateTabVisual()
    {
        LocalList.Visibility = _remoteTab ? Visibility.Collapsed : Visibility.Visible;
        RemoteList.Visibility = _remoteTab ? Visibility.Visible : Visibility.Collapsed;
        TabLocalButton.FontWeight = _remoteTab ? FontWeights.Normal : FontWeights.Bold;
        TabRemoteButton.FontWeight = _remoteTab ? FontWeights.Bold : FontWeights.Normal;
        HintText.Text = _remoteTab
            ? "来自华为账号的服务端最近播放。"
            : "仅记录本机播放，不会同步回华为。";
        LocalList.EmptyText = "本机还没有播放记录。";
        RemoteList.EmptyText = "华为历史读取中或为空。";
    }

    private void OnTabLocalClick(object sender, RoutedEventArgs e)
    {
        _remoteTab = false;
        UpdateTabVisual();
    }

    private void OnTabRemoteClick(object sender, RoutedEventArgs e)
    {
        _remoteTab = true;
        UpdateTabVisual();
        if (!_loadedRemote && !_loadingRemote)
        {
            _ = LoadRemoteAsync();
        }
    }
}
