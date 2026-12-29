using System.IO;
using Microsoft.Win32;

namespace HuaweiMusic.Wpf;

/// <summary>
/// Keeps desktop/Start Menu shortcuts and the Windows Uninstall display name localized to
/// "华为音乐" while the Velopack package keeps an ASCII packTitle ("HuaweiMusic") so
/// zstd delta generation works reliably on Windows CI.
/// </summary>
internal static class AppBrandingSync
{
    private const string PackId = "HuaweiMusic";
    private const string AsciiShortcutFile = PackId + ".lnk";
    private const string DisplayShortcutFile = AppName.Display + ".lnk";
    private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + PackId;

    public static void ApplyInstalledBranding()
    {
        try
        {
            RenameShortcutInDirectory(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            RenameShortcutInDirectory(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
            UpdateUninstallDisplayName(Registry.CurrentUser);
            UpdateUninstallDisplayName(Registry.LocalMachine);
        }
        catch
        {
        }
    }

    public static void CleanupBeforeUninstall()
    {
        try
        {
            DeleteShortcutInDirectory(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            DeleteShortcutInDirectory(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
        }
        catch
        {
        }
    }

    private static void RenameShortcutInDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        var asciiPath = Path.Combine(directory, AsciiShortcutFile);
        if (!File.Exists(asciiPath))
        {
            return;
        }

        var localizedPath = Path.Combine(directory, DisplayShortcutFile);
        try
        {
            File.Move(asciiPath, localizedPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static void DeleteShortcutInDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        var localizedPath = Path.Combine(directory, DisplayShortcutFile);
        if (!File.Exists(localizedPath))
        {
            return;
        }

        try
        {
            File.Delete(localizedPath);
        }
        catch
        {
        }
    }

    private static void UpdateUninstallDisplayName(RegistryKey root)
    {
        try
        {
            using var key = root.OpenSubKey(UninstallSubKey, writable: true);
            if (key == null)
            {
                return;
            }

            if (!string.Equals(key.GetValue("DisplayName") as string, AppName.Display, StringComparison.Ordinal))
            {
                key.SetValue("DisplayName", AppName.Display, RegistryValueKind.String);
            }
        }
        catch
        {
        }
    }
}
