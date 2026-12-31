using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices.WindowsRuntime;
using HuaweiMusic.Core;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace HuaweiMusic.Wpf;

/// <summary>
/// Wraps a remote HTTP FLAC stream without a SEEKTABLE so MediaPlayer reads through a
/// persistent sequential Range stream while reporting the exact FLAC frame timestamp
/// landed on after every seek.
/// </summary>
internal sealed class FlacHttpRandomAccessStream : IRandomAccessStream
{
    private const int InitialProbeBytes = 131_072;
    private const int MaxHeaderBytes = 2 * 1024 * 1024;
    private const int MaxSeekScanBytes = 262_144;

    private sealed class SharedState
    {
        public readonly HttpClient Http;
        public readonly string Url;
        public readonly ulong TotalSize;
        public readonly FlacStreamInfo Info;
        public readonly byte[] HeaderCache;

        private readonly object _seekGate = new();
        private int _armedEpoch;
        private bool _seekObserved;
        private ulong _seekTargetByteOffset;
        private int _scannedBytes;

        public event Action<int, double>? SeekFrameDetected;

        public SharedState(HttpClient http, string url, ulong totalSize, FlacStreamInfo info, byte[] headerCache)
        {
            Http = http;
            Url = url;
            TotalSize = totalSize;
            Info = info;
            HeaderCache = headerCache;
        }

        public void ArmSeek(int epoch)
        {
            lock (_seekGate)
            {
                _armedEpoch = epoch;
                _seekObserved = false;
                _seekTargetByteOffset = 0;
                _scannedBytes = 0;
            }
        }

        public void NotifySeek(ulong targetByteOffset)
        {
            lock (_seekGate)
            {
                if (_armedEpoch <= 0)
                {
                    return;
                }

                _seekObserved = true;
                _seekTargetByteOffset = targetByteOffset;
                _scannedBytes = 0;
            }
        }

        public void InspectSeekChunk(ulong chunkStart, ReadOnlySpan<byte> chunk)
        {
            if (chunk.Length == 0 || chunkStart < (ulong)Info.FirstFrameOffset)
            {
                return;
            }

            int epoch;
            ulong targetOffset;
            lock (_seekGate)
            {
                epoch = _armedEpoch;
                if (epoch <= 0 || !_seekObserved)
                {
                    return;
                }

                targetOffset = _seekTargetByteOffset;
            }

            if (chunkStart < targetOffset || chunkStart - targetOffset > (ulong)MaxSeekScanBytes)
            {
                return;
            }

            if (FlacParser.TryFindFirstFrame(chunk, Info, out var frameSeconds))
            {
                var shouldNotify = false;
                lock (_seekGate)
                {
                    if (_armedEpoch == epoch)
                    {
                        _armedEpoch = 0;
                        _seekObserved = false;
                        _scannedBytes = 0;
                        shouldNotify = true;
                    }
                }

                if (shouldNotify)
                {
                    SeekFrameDetected?.Invoke(epoch, frameSeconds);
                }

                return;
            }

            lock (_seekGate)
            {
                if (_armedEpoch == epoch)
                {
                    _scannedBytes += chunk.Length;
                    if (_scannedBytes >= MaxSeekScanBytes)
                    {
                        _armedEpoch = 0;
                        _seekObserved = false;
                    }
                }
            }
        }
    }

    private readonly SharedState _state;
    private readonly SemaphoreSlim _readLock = new(1, 1);
    private ulong _position;
    private HttpResponseMessage? _activeResponse;
    private Stream? _activeStream;
    private ulong _activeStreamPosition;
    private bool _disposed;

    private FlacHttpRandomAccessStream(SharedState state)
    {
        _state = state;
    }

    public FlacStreamInfo StreamInfo => _state.Info;

    public event Action<int, double>? SeekFrameDetected
    {
        add => _state.SeekFrameDetected += value;
        remove => _state.SeekFrameDetected -= value;
    }

    public void ArmSeekDetection(int epoch)
    {
        _state.ArmSeek(epoch);
    }

    public static async Task<FlacHttpRandomAccessStream?> TryCreateAsync(
        HttpClient http,
        string url,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var headRequest = new HttpRequestMessage(HttpMethod.Get, url);
            headRequest.Headers.Range = new RangeHeaderValue(0, InitialProbeBytes - 1);
            using var headResponse = await http
                .SendAsync(headRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (headResponse.StatusCode != HttpStatusCode.PartialContent
                || headResponse.Content.Headers.ContentRange?.Length is not { } totalLength
                || totalLength <= 0)
            {
                return null;
            }

            var headerBytes = await headResponse.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (!FlacParser.LooksLikeFlac(headerBytes))
            {
                return null;
            }

            if (!FlacParser.TryParseHeader(headerBytes, out var info, out var neededBytes))
            {
                if (neededBytes <= headerBytes.Length || neededBytes > MaxHeaderBytes || neededBytes > totalLength)
                {
                    return null;
                }

                var fetchEnd = Math.Min(totalLength - 1, Math.Max(neededBytes + 32_768 - 1, neededBytes - 1));
                using var moreRequest = new HttpRequestMessage(HttpMethod.Get, url);
                moreRequest.Headers.Range = new RangeHeaderValue(headerBytes.Length, fetchEnd);
                using var moreResponse = await http
                    .SendAsync(moreRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                if (moreResponse.StatusCode != HttpStatusCode.PartialContent)
                {
                    return null;
                }

                var extraBytes = await moreResponse.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                var combined = new byte[headerBytes.Length + extraBytes.Length];
                System.Buffer.BlockCopy(headerBytes, 0, combined, 0, headerBytes.Length);
                System.Buffer.BlockCopy(extraBytes, 0, combined, headerBytes.Length, extraBytes.Length);
                headerBytes = combined;

                if (!FlacParser.TryParseHeader(headerBytes, out info, out _))
                {
                    return null;
                }
            }

            if (info == null || info.HasSeekTable)
            {
                return null;
            }

            var state = new SharedState(http, url, (ulong)totalLength, info, headerBytes);
            return new FlacHttpRandomAccessStream(state);
        }
        catch
        {
            return null;
        }
    }

    public bool CanRead => true;

    public bool CanWrite => false;

    public ulong Position => _position;

    public ulong Size
    {
        get => _state.TotalSize;
        set => throw new NotSupportedException();
    }

    public void Seek(ulong position)
    {
        if (position != _position && position >= (ulong)_state.Info.FirstFrameOffset)
        {
            _state.NotifySeek(position);
        }

        _position = position;
    }

    public IInputStream GetInputStreamAt(ulong position) => throw new NotSupportedException();

    public IOutputStream GetOutputStreamAt(ulong position) => throw new NotSupportedException();

    public IRandomAccessStream CloneStream() => new FlacHttpRandomAccessStream(_state);

    public IAsyncOperationWithProgress<uint, uint> WriteAsync(IBuffer buffer) => throw new NotSupportedException();

    public IAsyncOperation<bool> FlushAsync() => throw new NotSupportedException();

    public IAsyncOperationWithProgress<IBuffer, uint> ReadAsync(
        IBuffer buffer,
        uint count,
        InputStreamOptions options)
    {
        return AsyncInfo.Run<IBuffer, uint>(async (ct, _) =>
        {
            if (_disposed || count == 0 || _position >= _state.TotalSize)
            {
                buffer.Length = 0;
                return buffer;
            }

            await _readLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_disposed || _position >= _state.TotalSize)
                {
                    buffer.Length = 0;
                    return buffer;
                }

                var start = _position;
                var toRead = (int)Math.Min(count, _state.TotalSize - start);
                var data = new byte[toRead];
                var totalRead = 0;

                // Serve from the pre-fetched header cache when possible.
                if (start < (ulong)_state.HeaderCache.Length)
                {
                    var cacheAvailable = (int)Math.Min((ulong)toRead, (ulong)_state.HeaderCache.Length - start);
                    System.Buffer.BlockCopy(_state.HeaderCache, (int)start, data, 0, cacheAvailable);
                    totalRead = cacheAvailable;
                }

                if (totalRead < toRead && (options != InputStreamOptions.Partial || totalRead == 0))
                {
                    var streamRead = await ReadFromHttpAsync(
                        start + (ulong)totalRead,
                        data,
                        totalRead,
                        toRead - totalRead,
                        ct).ConfigureAwait(false);
                    totalRead += streamRead;
                }

                _position = start + (ulong)totalRead;
                if (totalRead > 0)
                {
                    _state.InspectSeekChunk(start, data.AsSpan(0, totalRead));
                    data.CopyTo(0, buffer, 0, totalRead);
                }

                buffer.Length = (uint)totalRead;
                return buffer;
            }
            finally
            {
                _readLock.Release();
            }
        });
    }

    private async Task<int> ReadFromHttpAsync(
        ulong offset,
        byte[] destination,
        int destOffset,
        int count,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await EnsureStreamAtAsync(offset, ct).ConfigureAwait(false);
                if (_activeStream == null)
                {
                    return 0;
                }

                var filled = 0;
                while (filled < count)
                {
                    var n = await _activeStream
                        .ReadAsync(destination.AsMemory(destOffset + filled, count - filled), ct)
                        .ConfigureAwait(false);
                    if (n == 0)
                    {
                        CloseActiveStream();
                        break;
                    }

                    filled += n;
                    _activeStreamPosition += (ulong)n;
                }

                return filled;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                CloseActiveStream();
                if (attempt == 1)
                {
                    throw;
                }
            }
        }

        return 0;
    }

    private async Task EnsureStreamAtAsync(ulong offset, CancellationToken ct)
    {
        if (_activeStream != null && _activeStreamPosition == offset)
        {
            return;
        }

        CloseActiveStream();
        var request = new HttpRequestMessage(HttpMethod.Get, _state.Url);
        request.Headers.Range = new RangeHeaderValue((long)offset, null);
        var response = await _state.Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        request.Dispose();
        if (response.StatusCode != HttpStatusCode.PartialContent && response.StatusCode != HttpStatusCode.OK)
        {
            response.Dispose();
            throw new HttpRequestException($"Unexpected status {(int)response.StatusCode} seeking FLAC stream.");
        }

        if (response.StatusCode == HttpStatusCode.OK && offset > 0)
        {
            response.Dispose();
            throw new HttpRequestException("Origin ignored Range header for FLAC stream.");
        }

        _activeResponse = response;
        _activeStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        _activeStreamPosition = offset;
    }

    private void CloseActiveStream()
    {
        try
        {
            _activeStream?.Dispose();
        }
        catch
        {
        }

        try
        {
            _activeResponse?.Dispose();
        }
        catch
        {
        }

        _activeStream = null;
        _activeResponse = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CloseActiveStream();
        _readLock.Dispose();
    }
}
