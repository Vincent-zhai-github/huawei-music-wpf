using System.IO;

namespace HuaweiMusic.Wpf;

internal static class AppLog
{
    private static readonly object Gate = new();

    public static void Write(string dataDirectory, string message)
    {
        try
        {
            lock (Gate)
            {
                var directory = Path.Combine(dataDirectory, "logs");
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "playback.log");
                if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
                {
                    File.Delete(path);
                }

                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }
}
