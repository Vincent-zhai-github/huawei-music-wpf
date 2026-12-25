using System.Runtime.InteropServices;

namespace HuaweiMusic.Wpf;

public static class AppUserModelId
{
    public const string Value = "HuaweiMusic.Desktop";

    public static void SetForProcess()
    {
        NativeMethods.SetCurrentProcessExplicitAppUserModelID(Value);
    }

    internal static class NativeMethods
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        internal static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    }
}
