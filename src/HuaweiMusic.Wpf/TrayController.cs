using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Drawing = System.Drawing;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class TrayController : IDisposable
{
    private NotifyIcon? _icon;
    private IntPtr _iconHandle;

    public event Action? ShowRequested;

    public event Action? MenuRequested;

    public void Initialize()
    {
        if (_icon != null)
        {
            return;
        }

        try
        {
            NotifyIcon icon = new()
            {
                Text = AppName.Display,
                Visible = true,
            };
            icon.Icon = IconFromPng();
            icon.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ShowRequested?.Invoke();
                }
                else if (e.Button == MouseButtons.Right)
                {
                    MenuRequested?.Invoke();
                }
            };
            _icon = icon;
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "hw-tray-diag.txt"), ex.ToString());
            _icon?.Dispose();
            _icon = null;
            ReleaseIconHandle();
        }
    }

    public void Dispose()
    {
        if (_icon != null)
        {
            _icon.Visible = false;
            _icon.Dispose();
            _icon = null;
        }

        ReleaseIconHandle();
    }

    private Drawing.Icon IconFromPng()
    {
        var bytes = Convert.FromBase64String(TrayIconData.PngBase64);
        using var stream = new MemoryStream(bytes);
        using var bitmap = new Drawing.Bitmap(stream);
        ReleaseIconHandle();
        _iconHandle = bitmap.GetHicon();
        return Drawing.Icon.FromHandle(_iconHandle);
    }

    private void ReleaseIconHandle()
    {
        if (_iconHandle != IntPtr.Zero)
        {
            DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
