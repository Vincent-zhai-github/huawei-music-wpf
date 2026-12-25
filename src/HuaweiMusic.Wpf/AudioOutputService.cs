using System.Windows;
using System.Windows.Threading;
using HuaweiMusic.Core;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;
using Windows.Media.Playback;

namespace HuaweiMusic.Wpf;

public sealed class AudioOutputService : IDisposable
{
    public sealed record OutputDeviceInfo(string Id, string Name);

    private const string DeviceNameProperty = "System.ItemNameDisplay";

    private readonly MediaPlayer _player;
    private readonly Dispatcher _dispatcher;
    private readonly DeviceWatcher _watcher;
    private readonly object _gate = new();
    private readonly Dictionary<string, OutputDeviceInfo> _devices = new(StringComparer.Ordinal);
    private string? _targetDeviceId;
    private bool _disposed;

    public event Action<IReadOnlyList<OutputDeviceInfo>>? DevicesChanged;

    public event Action? TargetDeviceLost;

    public AudioOutputService(MediaPlayer player)
    {
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _watcher = DeviceInformation.CreateWatcher(MediaDevice.GetAudioRenderSelector());
        _watcher.Added += OnDeviceAdded;
        _watcher.Updated += OnDeviceUpdated;
        _watcher.Removed += OnDeviceRemoved;
        _watcher.EnumerationCompleted += OnEnumerationCompleted;
    }

    public async Task<IReadOnlyList<OutputDeviceInfo>> ListDevicesAsync()
    {
        var found = await DeviceInformation
            .FindAllAsync(MediaDevice.GetAudioRenderSelector())
            .AsTask()
            .ConfigureAwait(false);
        var list = found
            .Select(device => new OutputDeviceInfo(device.Id, device.Name))
            .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        lock (_gate)
        {
            _devices.Clear();
            foreach (var device in list)
            {
                _devices[device.Id] = device;
            }
        }

        return list;
    }

    public async Task<AudioOutputDecision> InitializeAsync(string savedDeviceId)
    {
        var devices = await ListDevicesAsync().ConfigureAwait(false);
        var decision = AudioOutputResolver.Resolve(
            savedDeviceId, devices.Select(device => device.Id).ToArray());
        if (!await SetTargetAsync(decision.EffectiveDeviceId).ConfigureAwait(false))
        {
            decision = new AudioOutputDecision(null, true);
            await SetTargetAsync(null).ConfigureAwait(false);
        }

        StartWatcher();
        return decision;
    }

    private void StartWatcher()
    {
        if (_disposed)
        {
            return;
        }

        if (_watcher.Status is DeviceWatcherStatus.Created
            or DeviceWatcherStatus.Stopped
            or DeviceWatcherStatus.Aborted)
        {
            try
            {
                _watcher.Start();
            }
            catch
            {
            }
        }
    }

    public async Task<bool> SetTargetAsync(string? deviceId)
    {
        if (_disposed)
        {
            return false;
        }

        if (string.IsNullOrEmpty(deviceId))
        {
            lock (_gate)
            {
                _targetDeviceId = null;
            }

            try
            {
                _player.AudioDevice = null;
            }
            catch
            {
            }

            return true;
        }

        DeviceInformation device;
        try
        {
            device = await DeviceInformation.CreateFromIdAsync(deviceId).AsTask().ConfigureAwait(false);
        }
        catch
        {
            return false;
        }

        if (_disposed)
        {
            return false;
        }

        lock (_gate)
        {
            _targetDeviceId = deviceId;
        }

        try
        {
            _player.AudioDevice = device;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watcher.Added -= OnDeviceAdded;
        _watcher.Updated -= OnDeviceUpdated;
        _watcher.Removed -= OnDeviceRemoved;
        _watcher.EnumerationCompleted -= OnEnumerationCompleted;
        if (_watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
        {
            try
            {
                _watcher.Stop();
            }
            catch
            {
            }
        }
    }

    private void OnDeviceAdded(DeviceWatcher sender, DeviceInformation info)
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            _devices[info.Id] = new OutputDeviceInfo(info.Id, info.Name);
        }

        NotifyDevicesChanged();
    }

    private void OnDeviceUpdated(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        if (_disposed)
        {
            return;
        }

        var renamed = false;
        lock (_gate)
        {
            if (_devices.TryGetValue(update.Id, out var existing)
                && update.Properties.TryGetValue(DeviceNameProperty, out var value)
                && value is string name
                && !string.Equals(name, existing.Name, StringComparison.Ordinal))
            {
                _devices[update.Id] = existing with { Name = name };
                renamed = true;
            }
        }

        if (renamed)
        {
            NotifyDevicesChanged();
        }
    }

    private void OnDeviceRemoved(DeviceWatcher sender, DeviceInformationUpdate update)
    {
        if (_disposed)
        {
            return;
        }

        var targetLost = false;
        lock (_gate)
        {
            _devices.Remove(update.Id);
            if (_targetDeviceId != null
                && string.Equals(_targetDeviceId, update.Id, StringComparison.Ordinal))
            {
                _targetDeviceId = null;
                targetLost = true;
            }
        }

        if (targetLost)
        {
            BeginOnUiThread(() =>
            {
                if (_disposed)
                {
                    return;
                }

                try
                {
                    _player.AudioDevice = null;
                }
                catch
                {
                }

                TargetDeviceLost?.Invoke();
            });
        }

        NotifyDevicesChanged();
    }

    private void OnEnumerationCompleted(DeviceWatcher sender, object args)
    {
        NotifyDevicesChanged();
    }

    private void NotifyDevicesChanged()
    {
        if (_disposed)
        {
            return;
        }

        OutputDeviceInfo[] snapshot;
        lock (_gate)
        {
            snapshot = _devices.Values
                .OrderBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        BeginOnUiThread(() =>
        {
            if (!_disposed)
            {
                DevicesChanged?.Invoke(snapshot);
            }
        });
    }

    private void BeginOnUiThread(Action action)
    {
        try
        {
            _dispatcher.BeginInvoke(() =>
            {
                try
                {
                    action();
                }
                catch
                {
                }
            });
        }
        catch
        {
        }
    }
}
