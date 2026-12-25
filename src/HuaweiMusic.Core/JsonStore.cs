using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace HuaweiMusic.Core;

public static class JsonStore
{
    private static readonly object PendingLock = new();
    private static readonly Dictionary<string, Task> PendingWrites = new();

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record SchemaEnvelope(long SchemaVersion, object? Data);

    public static async Task<T?> LoadAsync<T>(string directory, string name, T? fallback)
    {
        var file = Path.Combine(directory, $"{name}.json");
        string raw;
        try
        {
            raw = await File.ReadAllTextAsync(file).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return fallback;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schemaVersion)
                || schemaVersion.ValueKind != JsonValueKind.Number
                || !schemaVersion.TryGetInt64(out var parsedSchemaVersion)
                || parsedSchemaVersion != 1
                || !root.TryGetProperty("data", out var data))
            {
                MoveToBackup(file);
                return fallback;
            }

            return data.Deserialize<T>(SerializerOptions);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            MoveToBackup(file);
            return fallback;
        }
    }

    public static Task SaveAsync<T>(string directory, string name, T data)
    {
        var key = Path.Combine(directory, name);
        lock (PendingLock)
        {
            PendingWrites.TryGetValue(key, out var previous);
            var next = ChainWriteAsync(directory, name, data, previous);
            PendingWrites[key] = next;
            _ = FinalizeWriteAsync(key, next);
            return next;
        }
    }

    public static async Task ClearAsync(string directory, string name)
    {
        var key = Path.Combine(directory, name);
        Task next;
        lock (PendingLock)
        {
            PendingWrites.TryGetValue(key, out var previous);
            next = ChainClearAsync(directory, name, previous);
            PendingWrites[key] = next;
        }

        try
        {
            await next.ConfigureAwait(false);
        }
        finally
        {
            lock (PendingLock)
            {
                if (PendingWrites.TryGetValue(key, out var current) && ReferenceEquals(current, next))
                {
                    PendingWrites.Remove(key);
                }
            }
        }
    }

    private static void MoveToBackup(string file)
    {
        try
        {
            File.Move(file, $"{file}.bak", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task ChainWriteAsync<T>(string directory, string name, T data, Task? previous)
    {
        if (previous != null)
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        await WriteCoreAsync(directory, name, data).ConfigureAwait(false);
    }

    private static async Task WriteCoreAsync(string directory, string name, object? data)
    {
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, $"{name}.json");
        var temporary = Path.Combine(directory, $"{name}-{RandomNumberGenerator.GetHexString(8, lowercase: true)}.tmp");
        try
        {
            var payload = JsonSerializer.Serialize(new SchemaEnvelope(1, data), SerializerOptions);
            await File.WriteAllTextAsync(temporary, payload).ConfigureAwait(false);
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task FinalizeWriteAsync(string key, Task next)
    {
        try
        {
            await next.ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            lock (PendingLock)
            {
                if (PendingWrites.TryGetValue(key, out var current) && ReferenceEquals(current, next))
                {
                    PendingWrites.Remove(key);
                }
            }
        }
    }

    private static async Task ChainClearAsync(string directory, string name, Task? previous)
    {
        if (previous != null)
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (var suffix in new[] { ".json", ".json.bak" })
        {
            File.Delete(Path.Combine(directory, $"{name}{suffix}"));
        }
    }
}
