using System.IO;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public static class AppServices
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "HuaweiMusic");

    public static AuthService Auth { get; private set; } = null!;

    public static MusicService Music { get; private set; } = null!;

    public static PlaybackService Playback { get; private set; } = null!;

    public static DownloadService Download { get; private set; } = null!;

    public static LocalHistoryStore LocalHistory { get; private set; } = null!;

    public static AppSettingsController Settings { get; private set; } = null!;

    public static UpdateService Updates { get; private set; } = null!;

    public static void Initialize()
    {
        Settings = new AppSettingsController(DataDirectory);
        Updates = new UpdateService(Settings);
        Auth = new AuthService(
            () => SessionStore.LoadSessionAsync(DataDirectory),
            session => SessionStore.SaveSessionAsync(DataDirectory, session),
            async () =>
            {
                await SessionStore.ClearSessionAsync(DataDirectory).ConfigureAwait(false);
                await LoginService.ClearLoginProfileAsync(DataDirectory).ConfigureAwait(false);
            },
            LoginService.RunAsync,
            candidate => HuaweiApi.FavoritesPageAsync(candidate, 0, 1),
            () => Task.CompletedTask,
            () => Task.CompletedTask,
            LoginService.RunRefreshAsync);
        Music = new MusicService(
            () => Auth.CurrentSession,
            () => Auth.IsTransitioning,
            () => Auth.LoginInProgress,
            () => Auth.EpochVersion,
            captured => Auth.IsEpochCurrent(captured),
            error => Auth.ExpiredFailure(error),
            DataDirectory);
        Auth.SessionChanged += () => Music.ResetAccountState();
        Playback = new PlaybackService(() => Auth.CurrentSession, Settings, DataDirectory, error => Auth.ExpiredFailure(error));
        Download = new DownloadService(() => Auth.CurrentSession, Settings, DataDirectory);
        LocalHistory = new LocalHistoryStore(DataDirectory);
    }
}
