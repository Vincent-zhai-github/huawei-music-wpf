using System.Windows;
using System.Windows.Controls;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class DownloadFlyoutRow
{
    public DownloadFlyoutRow(DownloadTask task)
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
        StateText = StateTextOf(task);
        QualityLabel = task.Quality == null ? string.Empty : Qualities.LabelOf(task.Quality.Value);
        HasQuality = task.Quality != null;
        Progress = task.Progress;
        ShowProgress = task.State == DownloadTaskState.Downloading;
        (ActionGlyph, ActionToolTip) = ActionOf(task);
    }

    public string TrackId { get; }

    public string Title { get; }

    public string Subtitle { get; }

    public string StateText { get; }

    public string QualityLabel { get; }

    public bool HasQuality { get; }

    public double Progress { get; }

    public bool ShowProgress { get; }

    public string ActionGlyph { get; }

    public string ActionToolTip { get; }

    internal static string StateTextOf(DownloadTask task)
    {
        return task.State switch
        {
            DownloadTaskState.Queued => "排队中…",
            DownloadTaskState.Resolving => "获取下载地址…",
            DownloadTaskState.Downloading => task.TotalBytes is { } total && total > 0
                ? $"{(int)Math.Round(task.Progress * 100)}% · {UiFormat.FormatBytes(task.ReceivedBytes)} / {UiFormat.FormatBytes(total)}"
                : $"{UiFormat.FormatBytes(task.ReceivedBytes)}",
            DownloadTaskState.Completed => $"已完成 · {UiFormat.FormatBytes(task.ReceivedBytes)}",
            DownloadTaskState.Failed => $"失败：{task.Error ?? "未知原因"}",
            _ => "已取消",
        };
    }

    private static (string Glyph, string ToolTip) ActionOf(DownloadTask task)
    {
        return task.State switch
        {
            DownloadTaskState.Failed or DownloadTaskState.Cancelled => ("\uE72C", "重试"),
            DownloadTaskState.Completed => ("\uED25", "打开文件位置"),
            _ => ("\uE74A", "取消下载"),
        };
    }
}

public partial class DownloadFlyoutControl : UserControl
{
    private IReadOnlyList<DownloadTask> _tasks = Array.Empty<DownloadTask>();

    public event Action<string>? CancelRequested;

    public event Action<string>? RetryRequested;

    public event Action<string?>? OpenFileRequested;

    public event Action? OpenDirectoryRequested;

    public event Action? ClearRequested;

    public event Action? OpenPageRequested;

    public DownloadFlyoutControl()
    {
        InitializeComponent();
    }

    public void Render(IReadOnlyList<DownloadTask> tasks)
    {
        _tasks = tasks;
        TaskList.ItemsSource = tasks.Select(task => new DownloadFlyoutRow(task)).ToList();
        var hasFinished = tasks.Any(task => task.State is DownloadTaskState.Completed
            or DownloadTaskState.Failed
            or DownloadTaskState.Cancelled);
        EmptyText.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearFinishedButton.IsEnabled = hasFinished;
    }

    private void OnRowActionClick(object sender, RoutedEventArgs e)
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

        switch (task.State)
        {
            case DownloadTaskState.Failed or DownloadTaskState.Cancelled:
                RetryRequested?.Invoke(trackId);
                break;
            case DownloadTaskState.Completed:
                OpenFileRequested?.Invoke(task.FilePath);
                break;
            default:
                CancelRequested?.Invoke(trackId);
                break;
        }
    }

    private void OnOpenDirectoryClick(object sender, RoutedEventArgs e)
    {
        OpenDirectoryRequested?.Invoke();
    }

    private void OnClearFinishedClick(object sender, RoutedEventArgs e)
    {
        ClearRequested?.Invoke();
    }

    private void OnOpenPageClick(object sender, RoutedEventArgs e)
    {
        OpenPageRequested?.Invoke();
    }
}
