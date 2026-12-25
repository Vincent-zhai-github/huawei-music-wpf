using System.Windows;
using Velopack;

namespace HuaweiMusic.Wpf;

public partial class App : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        AppUserModelId.SetForProcess();
        AppServices.Initialize();
        if (!SingleInstance.Acquire())
        {
            SingleInstance.SignalExisting();
            Shutdown(0);
            return;
        }

        base.OnStartup(e);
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
