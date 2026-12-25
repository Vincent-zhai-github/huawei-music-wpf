using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HuaweiMusic.Wpf;

public partial class NoticeDialogControl : UserControl
{
    private sealed record Request(string Title, string Message, string? ConfirmText, bool Danger, Action? OnConfirm);

    private readonly Queue<Request> _queue = new();
    private Request? _current;
    private const int MaxPending = 32;

    public NoticeDialogControl()
    {
        InitializeComponent();
    }

    public bool IsOpen => _current != null;

    public void EnqueueInfo(string title, string message)
    {
        Enqueue(new Request(title, message, "知道了", false, null));
    }

    public void EnqueueConfirm(string title, string message, string confirmText, bool danger, Action? onConfirm)
    {
        Enqueue(new Request(title, message, confirmText, danger, onConfirm));
    }

    public void HandleKey(Key key)
    {
        if (_current == null)
        {
            return;
        }

        switch (key)
        {
            case Key.Escape:
                CloseCurrent(confirmed: false);
                break;
            case Key.Return:
                var cancelFocused = CancelButton.Visibility == Visibility.Visible && CancelButton.IsKeyboardFocusWithin;
                CloseCurrent(confirmed: !cancelFocused);
                break;
        }
    }

    private void Enqueue(Request request)
    {
        if (_current == null && _queue.Count == 0)
        {
            Show(request);
            return;
        }

        while (_queue.Count >= MaxPending)
        {
            _queue.Dequeue();
        }

        _queue.Enqueue(request);
    }

    private void Show(Request request)
    {
        _current = request;
        TitleText.Text = request.Title;
        MessageText.Text = request.Message;
        ConfirmButton.Content = request.ConfirmText ?? "知道了";
        ConfirmButton.Style = request.Danger
            ? (Style)FindResource("DangerButton")
            : (Style)FindResource("PrimaryButton");
        CancelButton.Visibility = request.OnConfirm == null ? Visibility.Collapsed : Visibility.Visible;
        Root.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => ConfirmButton.Focus());
    }

    private void CloseCurrent(bool confirmed)
    {
        var request = _current;
        _current = null;
        Root.Visibility = Visibility.Collapsed;
        if (confirmed)
        {
            request?.OnConfirm?.Invoke();
        }

        if (_queue.Count > 0)
        {
            Show(_queue.Dequeue());
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e) => CloseCurrent(confirmed: true);

    private void OnCancelClick(object sender, RoutedEventArgs e) => CloseCurrent(confirmed: false);

    private void OnBackdropClick(object sender, MouseButtonEventArgs e) => CloseCurrent(confirmed: false);
}
