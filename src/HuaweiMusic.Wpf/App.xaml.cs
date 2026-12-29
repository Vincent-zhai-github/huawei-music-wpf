using System.Windows;
using Velopack;

namespace HuaweiMusic.Wpf;

public partial class App : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => AppBrandingSync.ApplyInstalledBranding())
            .OnAfterUpdateFastCallback(_ => AppBrandingSync.ApplyInstalledBranding())
            .OnBeforeUninstallFastCallback(_ => AppBrandingSync.CleanupBeforeUninstall())
            .Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        AppUserModelId.SetForProcess();
        AppBrandingSync.ApplyInstalledBranding();
        AppServices.Initialize();
        if (!SingleInstance.Acquire())
        {
            SingleInstance.SignalExisting();
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                AppLog.Write(AppServices.DataDirectory, $"[crash] AppDomain unhandled: {ex}");
            }
        };
        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Write(AppServices.DataDirectory, $"[crash] Dispatcher unhandled: {args.Exception}");
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Write(AppServices.DataDirectory, $"[crash] UnobservedTask: {args.Exception}");
            args.SetObserved();
        };
        AppServices.Settings.Changed += () =>
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return;
            }

            Dispatcher.BeginInvoke(() => ThemeController.Apply(AppServices.Settings.Current));
        };
        _ = AppServices.Settings.LoadAsync();
        SingleInstance.StartListening();
    }
}
