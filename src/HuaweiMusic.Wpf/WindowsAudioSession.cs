using System.Runtime.InteropServices;

namespace HuaweiMusic.Wpf;

internal enum EDataFlow
{
    Render = 0,
    Capture = 1,
    All = 2,
}

internal enum ERole
{
    Console = 0,
    Multimedia = 1,
    Communications = 2,
}

[ComImport]
[Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorComObject
{
}

[ComImport]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig]
    int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out IntPtr devices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice device);

    [PreserveSig]
    int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

    [PreserveSig]
    int RegisterEndpointNotificationCallback(IntPtr client);

    [PreserveSig]
    int UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig]
    int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);

    [PreserveSig]
    int OpenPropertyStore(uint access, out IntPtr properties);

    [PreserveSig]
    int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

    [PreserveSig]
    int GetState(out uint state);
}

[ComImport]
[Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl
{
    [PreserveSig]
    int GetState(out int state);

    [PreserveSig]
    int GetDisplayName(out IntPtr name);

    [PreserveSig]
    int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid eventContext);

    [PreserveSig]
    int GetIconPath(out IntPtr path);

    [PreserveSig]
    int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid eventContext);

    [PreserveSig]
    int GetGroupingParam(out Guid groupingParam);

    [PreserveSig]
    int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);

    [PreserveSig]
    int RegisterAudioSessionNotification(IntPtr client);

    [PreserveSig]
    int UnregisterAudioSessionNotification(IntPtr client);
}

[ComImport]
[Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    [PreserveSig]
    int GetState(out int state);

    [PreserveSig]
    int GetDisplayName(out IntPtr name);

    [PreserveSig]
    int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid eventContext);

    [PreserveSig]
    int GetIconPath(out IntPtr path);

    [PreserveSig]
    int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid eventContext);

    [PreserveSig]
    int GetGroupingParam(out Guid groupingParam);

    [PreserveSig]
    int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);

    [PreserveSig]
    int RegisterAudioSessionNotification(IntPtr client);

    [PreserveSig]
    int UnregisterAudioSessionNotification(IntPtr client);

    [PreserveSig]
    int GetSessionIdentifier(out IntPtr id);

    [PreserveSig]
    int GetSessionInstanceIdentifier(out IntPtr id);

    [PreserveSig]
    int GetProcessId(out uint processId);

    [PreserveSig]
    int IsSystemSoundsSession();

    [PreserveSig]
    int SetDuckingPreference(bool optOut);
}

[ComImport]
[Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig]
    int SetMasterVolume(float level, ref Guid eventContext);

    [PreserveSig]
    int GetMasterVolume(out float level);

    [PreserveSig]
    int SetMute(bool mute, ref Guid eventContext);

    [PreserveSig]
    int GetMute(out bool mute);
}

[ComImport]
[Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig]
    int GetCount(out int count);

    [PreserveSig]
    int GetSession(int index, out IAudioSessionControl session);
}

[ComImport]
[Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    [PreserveSig]
    int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IAudioSessionControl session);

    [PreserveSig]
    int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out ISimpleAudioVolume volume);

    [PreserveSig]
    int GetSessionEnumerator(out IAudioSessionEnumerator sessions);

    [PreserveSig]
    int RegisterSessionNotification(IntPtr client);

    [PreserveSig]
    int UnregisterSessionNotification(IntPtr client);

    [PreserveSig]
    int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr client);

    [PreserveSig]
    int UnregisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId);
}

internal static class WindowsAudioSession
{
    private const uint ClsCtxAll = 23;

    public static bool TryRead(out double volume, out string? instanceId, string? targetDeviceId = null)
    {
        var level = 1d;
        string? instance = null;
        var read = ForOwnSession((simple, control) =>
        {
            if (simple.GetMasterVolume(out var current) < 0)
            {
                return false;
            }

            level = ClampVolume(current);
            if (control.GetSessionInstanceIdentifier(out var pointer) >= 0 && pointer != IntPtr.Zero)
            {
                instance = Marshal.PtrToStringUni(pointer);
                Marshal.FreeCoTaskMem(pointer);
            }

            return true;
        }, targetDeviceId);

        volume = level;
        instanceId = instance;
        return read;
    }

    public static bool TryWrite(double volume, string? targetDeviceId = null)
    {
        var level = (float)ClampVolume(volume);
        var context = Guid.Empty;
        return ForOwnSession((simple, _) => simple.SetMasterVolume(level, ref context) >= 0, targetDeviceId);
    }

    private static double ClampVolume(double value)
    {
        return double.IsNaN(value) ? 1 : Math.Clamp(value, 0, 1);
    }

    private static bool ForOwnSession(Func<ISimpleAudioVolume, IAudioSessionControl2, bool> action, string? targetDeviceId)
    {
        var processId = (uint)Environment.ProcessId;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? manager = null;
        IAudioSessionEnumerator? sessions = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            var endpointId = HuaweiMusic.Core.AudioOutputResolver.EndpointIdOf(targetDeviceId);
            var deviceFound = endpointId is null
                ? enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device)
                : enumerator.GetDevice(endpointId, out device);
            if (deviceFound < 0)
            {
                return false;
            }

            var iid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var activated) < 0)
            {
                return false;
            }

            manager = (IAudioSessionManager2)activated;
            if (manager.GetSessionEnumerator(out sessions) < 0 || sessions.GetCount(out var count) < 0)
            {
                return false;
            }

            for (var index = 0; index < count; index++)
            {
                IAudioSessionControl? control = null;
                try
                {
                    if (sessions.GetSession(index, out control) < 0
                        || control is not IAudioSessionControl2 detailed
                        || detailed.GetProcessId(out var owner) < 0
                        || owner != processId
                        || control is not ISimpleAudioVolume simple)
                    {
                        continue;
                    }

                    return action(simple, detailed);
                }
                finally
                {
                    if (control != null)
                    {
                        Marshal.ReleaseComObject(control);
                    }
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            Release(sessions);
            Release(manager);
            Release(device);
            Release(enumerator);
        }
    }

    private static void Release(object? instance)
    {
        if (instance == null)
        {
            return;
        }

        try
        {
            Marshal.ReleaseComObject(instance);
        }
        catch
        {
        }
    }
}
