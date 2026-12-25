using System.Windows;
using System.Windows.Input;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class DownloadPageRow
{
    public DownloadPageRow(DownloadTask task)
    {
        TrackId = task.TrackId;
        Title = string.IsNullOrWhiteSpace(task.Title) ? "未知标题" : task.Title;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(task.Artist))
        {
            parts.Add(task.Artist);
        }

        if (!string.IsNullOrWhiteSpace(task.AlbumTitle))
        {
            parts.Add(task.AlbumTitle);
        }

        Subtitle = parts.Count > 0 ? string.Join(" · ", parts) : "未知艺人";
        State = task.State;
        StateText = DownloadFlyoutRow.StateTextOf(task);
        QualityLabel = task.Quality == null ? string.Empty : Qualities.LabelOf(task.Quality.Value);
        HasQuality = task.Quality != null;
        Progress = task.Progress;
        ShowProgress = task.State == DownloadTaskState.Downloading;
        ShowCancel = task.State is DownloadTaskState.Queued
            or DownloadTaskState.Resolving
            or DownloadTaskState.Downloading;
        ShowRetry = task.State is DownloadTaskState.Failed or DownloadTaskState.Cancelled;
        ShowLocate = task.State == DownloadTaskState.Completed;
    }

    public string TrackId { get; }

    public string Title { get; }

    public string Subtitle { get; }

    public DownloadTaskState State { get; }

    public string StateText { get; }

    public string QualityLabel { get; }

    public bool HasQuality { get; }

    public double Progress { get; }

    public bool ShowProgress { get; }

    public bool ShowCancel { get; }

    public bool ShowRetry { get; }

    public bool ShowLocate { get; }
}

public partial class DownloadsPageControl : PageControl
{
    private IReadOnlyList<DownloadTask> _tasks = Array.Empty<DownloadTask>();
    private bool _stale = true;
    private string? _confirmTrackId;
    private bool _confirmClearAll;

    public event Action<string>? CancelRequested;

    public event Action<string>? RetryRequested;

    public event Action<string?>? OpenFileRequested;

    public event Action? OpenDirectoryRequested;

    public event Action? ClearRequested;

    public event Action<string, bool>? RemoveRequested;

    public DownloadsPageControl()
    {
        InitializeComponent();
    }

    public void Render(IReadOnlyList<DownloadTask> tasks)
    {
        _tasks = tasks;
        if (!IsVisible)
        {
            _stale = true;
            return;
        }

        _stale = false;
        RenderNow();
    }

    public void Activate()
    {
        if (_stale)
        {
            _stale = false;
            RenderNow();
        }
    }

    private void RenderNow()
    {
        var active = new List<DownloadPageRow>();
        var completed = new List<DownloadPageRow>();
        var failed = new List<DownloadPageRow>();
        foreach (var task in _tasks)
        {
            var row = new DownloadPageRow(task);
            switch (task.State)
            {
                case DownloadTaskState.Queued
                    or DownloadTaskState.Resolving
                    or DownloadTaskState.Downloading:
                    active.Add(row);
                    break;
                case DownloadTaskState.Completed:
                    completed.Add(row);
                    break;
                default:
                    failed.Add(row);
                    break;
            }
        }

        ActiveList.ItemsSource = active;
        DoneList.ItemsSource = completed;
        FailedList.ItemsSource = failed;
        ActiveHeaderText.Text = $"进行中（{active.Count}）";
        DoneHeaderText.Text = $"已完成（{completed.Count}）";
        FailedHeaderText.Text = $"失败 / 已取消（{failed.Count}）";
        ActiveSection.Visibility = active.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DoneSection.Visibility = completed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FailedSection.Visibility = failed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = _tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SummaryText.Text = BuildSummary(active.Count, completed.Count, failed.Count);
        ClearFinishedButton.IsEnabled = completed.Count + failed.Count > 0;
        if (_confirmTrackId != null && _tasks.All(task => task.TrackId != _confirmTrackId))
        {
            CloseConfirm();
        }
    }

    private static string BuildSummary(int active, int completed, int failed)
    {
        if (active + completed + failed == 0)
        {
            return "下载记录保存在本机，不会上传。";
        }

        var parts = new List<string>(3);
        if (active > 0)
        {
            parts.Add($"进行中 {active}");
        }

        if (completed > 0)
        {
            parts.Add($"已完成 {completed}");
        }

        if (failed > 0)
        {
            parts.Add($"失败 / 已取消 {failed}");
        }

        return string.Join("，", parts) + "。";
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string trackId)
        {
            CancelRequested?.Invoke(trackId);
        }
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string trackId)
        {
            RetryRequested?.Invoke(trackId);
        }
    }

    private void OnLocateClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string trackId)
        {
            return;
        }

        OpenFileRequested?.Invoke(
            _tasks.FirstOrDefault(task => task.TrackId == trackId)?.FilePath);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string trackId)
        {
            return;
        }

        var task = _tasks.FirstOrDefault(item => item.TrackId == trackId);
        if (task == null)
        {
            return;
        }

        _confirmClearAll = false;
        _confirmTrackId = trackId;
        ConfirmTitle.Text = "删除下载记录";
        ConfirmText.Text = $"删除「{task.Title}」的下载记录？";
        DeleteFileCheck.Visibility = task.State == DownloadTaskState.Completed && task.FilePath != null
            ? Visibility.Visible
            : Visibility.Collapsed;
        DeleteFileCheck.IsChecked = false;
        ConfirmOverlay.Visibility = Visibility.Visible;
    }

    private void OnConfirmRemoveClick(object sender, RoutedEventArgs e)
    {
        if (_confirmClearAll)
        {
            CloseConfirm();
            ClearRequested?.Invoke();
            return;
        }

        if (_confirmTrackId == null)
        {
            return;
        }

        var trackId = _confirmTrackId;
        var deleteFile = DeleteFileCheck.IsChecked == true;
        CloseConfirm();
        RemoveRequested?.Invoke(trackId, deleteFile);
    }

    private void OnCancelRemoveClick(object sender, RoutedEventArgs e) => CloseConfirm();

    private void OnBackdropClick(object sender, MouseButtonEventArgs e) => CloseConfirm();

    private void CloseConfirm()
    {
        _confirmTrackId = null;
        _confirmClearAll = false;
        ConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnClearFinishedClick(object sender, RoutedEventArgs e)
    {
        var count = _tasks.Count(task => task.State is DownloadTaskState.Completed
            or DownloadTaskState.Failed
            or DownloadTaskState.Cancelled);
        if (count == 0)
        {
            return;
        }

        _confirmClearAll = true;
        ConfirmTitle.Text = "清空下载记录";
        ConfirmText.Text = $"将清空 {count} 条已完成或失败的下载记录？此操作不会删除已下载至本地的音频文件。";
        DeleteFileCheck.Visibility = Visibility.Collapsed;
        DeleteFileCheck.IsChecked = false;
        ConfirmOverlay.Visibility = Visibility.Visible;
    }

    private void OnOpenDirectoryClick(object sender, RoutedEventArgs e)
    {
        OpenDirectoryRequested?.Invoke();
    }
}
