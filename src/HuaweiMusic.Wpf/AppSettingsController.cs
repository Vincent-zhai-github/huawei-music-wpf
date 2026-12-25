using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class AppSettingsController
{
    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AppSettingsController(string directory)
    {
        _directory = directory;
    }

    public AppSettings Current { get; private set; } = SettingsStore.Defaults;

    public event Action? Changed;

    public async Task LoadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Current = await SettingsStore.LoadAsync(_directory).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke();
    }

    public async Task<bool> UpdateAsync(Func<AppSettings, AppSettings> mutate)
    {
        var changed = false;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var next = mutate(Current);
            if (Equals(next, Current))
            {
                return true;
            }

            Current = next;
            changed = true;
            try
            {
                await SettingsStore.SaveAsync(_directory, next).ConfigureAwait(false);
                return true;
            }
            catch
            {
                return false;
            }
        }
        finally
        {
            _gate.Release();
            if (changed)
            {
                Changed?.Invoke();
            }
        }
    }
}
