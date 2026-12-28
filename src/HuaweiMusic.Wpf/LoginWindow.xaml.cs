using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using HuaweiMusic.Core;
using Microsoft.Web.WebView2.Core;

namespace HuaweiMusic.Wpf;

public partial class LoginWindow : Window
{
    private readonly LoginAttempt _attempt;

    private readonly LoginCallback _callback;

    private readonly string _userDataFolder;

    private readonly bool _silent;

    private readonly TimeSpan _timeoutDuration;

    private DispatcherTimer? _timeout;

    private DispatcherTimer? _loginPageGrace;

    public LoginWindow(
        string? userDataFolder = null,
        bool silent = false,
        bool silentPromptNone = false,
        TimeSpan? timeout = null)
    {
        InitializeComponent();
        _silent = silent;
        _attempt = AuthProtocol.CreateAttempt(silentPromptNone: silent && silentPromptNone);
        _callback = new LoginCallback(_attempt);
        _userDataFolder = string.IsNullOrWhiteSpace(userDataFolder)
            ? LoginService.ProfileDirectory(AppServices.DataDirectory)
            : userDataFolder;
        _timeoutDuration = timeout ?? (silent ? TimeSpan.FromSeconds(12) : TimeSpan.FromMinutes(10));

        if (_silent)
        {
            ShowInTaskbar = false;
            ShowActivated = false;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = -32000;
        }
    }

    public LoginAttempt Attempt => _attempt;

    public bool IsSilent => _silent;

    public async Task<string> StartAsync(CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(() => RequestCancel());
        StateText.Text = "正在打开华为官方登录页面…";
        try
        {
            Directory.CreateDirectory(_userDataFolder);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _userDataFolder)
                .ConfigureAwait(true);
            await LoginView.EnsureCoreWebView2Async(environment).ConfigureAwait(true);
        }
        catch (Exception error)
        {
            _callback.Reject(new InvalidOperationException(
                "无法启动登录组件，请安装 Microsoft Edge WebView2 运行时后重试。", error));
            Close();
            return await _callback.Promise.ConfigureAwait(true);
        }

        var core = LoginView.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.NavigationCompleted += OnNavigationCompleted;
        Closing += OnWindowClosing;
        _timeout = new DispatcherTimer { Interval = _timeoutDuration };
        _timeout.Tick += (_, _) =>
        {
            if (_silent)
            {
                AppLog.Write(
                    AppServices.DataDirectory,
                    $"[auth-refresh] silent timeout url={SanitizeUrlForLog(core.Source)} title={core.DocumentTitle}");
            }

            RequestCancel(_silent ? "静默授权超时，账号登录态可能已过期" : "登录等待超时，请重新发起");
        };
        _timeout.Start();
        core.Navigate(_attempt.AuthorizeUrl);
        StateText.Text = "请在官方页面完成扫码和授权。";
        try
        {
            return await _callback.Promise.ConfigureAwait(true);
        }
        finally
        {
            _timeout?.Stop();
            _loginPageGrace?.Stop();
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (AuthProtocol.IsCallback(e.Uri, _attempt))
        {
            if (_silent)
            {
                AppLog.Write(AppServices.DataDirectory, "[auth-refresh] silent nav callback matched");
            }

            e.Cancel = true;
            StateText.Text = "授权成功，正在换取音乐会话…";
            _callback.Accept(e.Uri);
            return;
        }

        if (!AuthProtocol.IsAllowedLoginUrl(e.Uri))
        {
            if (_silent)
            {
                AppLog.Write(
                    AppServices.DataDirectory,
                    $"[auth-refresh] silent nav blocked url={SanitizeUrlForLog(e.Uri)}");
            }

            e.Cancel = true;
            return;
        }

        if (_silent)
        {
            AppLog.Write(
                AppServices.DataDirectory,
                $"[auth-refresh] silent nav start url={SanitizeUrlForLog(e.Uri)}");
        }
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (AuthProtocol.IsCallback(e.Uri, _attempt))
        {
            StateText.Text = "授权成功，正在换取音乐会话…";
            _callback.Accept(e.Uri);
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_callback.Settled)
        {
            return;
        }

        if (_silent)
        {
            var core = LoginView.CoreWebView2;
            var sanitized = SanitizeUrlForLog(core?.Source);
            AppLog.Write(
                AppServices.DataDirectory,
                $"[auth-refresh] silent nav done ok={e.IsSuccess} status={e.WebErrorStatus} url={sanitized} title={core?.DocumentTitle}");
            if (e.IsSuccess && IsLoginAuthPage(core?.Source))
            {
                ScheduleLoginPageFastFail(core);
            }
        }

        if (!e.IsSuccess)
        {
            StateText.Text = LoginFlow.LoadFailureMessage;
            if (_silent)
            {
                RequestCancel(LoginFlow.LoadFailureMessage);
            }
        }
    }

    private static bool IsLoginAuthPage(string? raw)
    {
        return Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            && uri.AbsolutePath.Contains("/CAS/portal/loginAuth.html", StringComparison.OrdinalIgnoreCase);
    }

    private void ScheduleLoginPageFastFail(CoreWebView2? core)
    {
        if (_loginPageGrace != null)
        {
            return;
        }

        _loginPageGrace = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _loginPageGrace.Tick += (_, _) =>
        {
            _loginPageGrace?.Stop();
            if (!_callback.Settled && IsLoginAuthPage(core?.Source))
            {
                AppLog.Write(
                    AppServices.DataDirectory,
                    $"[auth-refresh] silent fast-fail on login page title={core?.DocumentTitle}");
                RequestCancel("账号登录态已过期，需重新扫码");
            }
        };
        _loginPageGrace.Start();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_callback.Settled)
        {
            _callback.Reject(new InvalidOperationException(_silent ? "静默授权窗口已关闭" : "登录窗口已关闭"));
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _timeout?.Stop();
        _loginPageGrace?.Stop();
        try
        {
            if (LoginView.CoreWebView2 is { } core)
            {
                core.NavigationStarting -= OnNavigationStarting;
                core.NewWindowRequested -= OnNewWindowRequested;
                core.NavigationCompleted -= OnNavigationCompleted;
            }
        }
        catch
        {
        }

        try
        {
            LoginView.Dispose();
        }
        catch
        {
        }

        base.OnClosed(e);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        RequestCancel();
    }

    private void RequestCancel(string message = "用户取消登录")
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => RequestCancel(message));
            return;
        }

        if (_callback.Reject(new InvalidOperationException(message)))
        {
            Close();
        }
    }

    private static string SanitizeUrlForLog(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "(empty)";
        }

        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            return $"{uri.Scheme}://{uri.Host}{uri.AbsolutePath}";
        }

        return "(invalid-uri)";
    }
}
