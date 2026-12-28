using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace HuaweiMusic.Wpf;

public sealed class CoverImage : Grid
{
    private const int MaxCachedCovers = 160;
    private const int MaxDecodeWidth = 1024;
    private const double DecodeScale = 1.25;
    private const int MaxConcurrentDownloads = 6;
    private const long MaxCoverBytes = 10 * 1024 * 1024;

    private static readonly FontFamily IconFont = new("Segoe MDL2 Assets");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly SemaphoreSlim DownloadSlots = new(MaxConcurrentDownloads, MaxConcurrentDownloads);
    private static readonly Dictionary<string, LinkedListNode<CachedCover>> CoverIndex = new(StringComparer.Ordinal);
    private static readonly LinkedList<CachedCover> CoverOrder = new();
    private static readonly object InFlightLock = new();
    private static readonly Dictionary<string, Task<BitmapSource?>> InFlight = new(StringComparer.Ordinal);

    private readonly Image _image = new()
    {
        Stretch = Stretch.UniformToFill,
        Visibility = System.Windows.Visibility.Collapsed,
    };

    private readonly TextBlock _glyph = new()
    {
        Text = "\uE8D6",
        FontFamily = IconFont,
        FontSize = 14,
        Foreground = Brushes.Gray,
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        VerticalAlignment = System.Windows.VerticalAlignment.Center,
    };

    private string? _url;
    private string? _failedUrl;
    private string? _currentKey;
    private int _decodedWidth;
    private CancellationTokenSource? _pending;

    public static readonly DependencyProperty SourceUrlProperty = DependencyProperty.Register(
        nameof(SourceUrl), typeof(string), typeof(CoverImage), new PropertyMetadata(null, OnSourceUrlChanged));

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(CoverImage),
        new PropertyMetadata(default(CornerRadius), OnCornerRadiusChanged));

    public static readonly DependencyProperty FallbackGlyphProperty = DependencyProperty.Register(
        nameof(FallbackGlyph), typeof(string), typeof(CoverImage),
        new PropertyMetadata("\uE8D6", OnFallbackGlyphChanged));

    public CoverImage()
    {
        ClipToBounds = true;
        Children.Add(_glyph);
        Children.Add(_image);
        Loaded += (_, _) => TryLoad();
        SizeChanged += (_, _) =>
        {
            UpdateClip();
            TryLoad();
        };
        Unloaded += (_, _) => CancelPending();
        _image.ImageFailed += (_, _) => OnImageFailed();
    }

    public string? SourceUrl
    {
        get => (string?)GetValue(SourceUrlProperty);
        set => SetValue(SourceUrlProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public string FallbackGlyph
    {
        get => (string)GetValue(FallbackGlyphProperty);
        set => SetValue(FallbackGlyphProperty, value);
    }

    public static void ClearCache()
    {
        CoverIndex.Clear();
        CoverOrder.Clear();
        lock (InFlightLock)
        {
            InFlight.Clear();
        }
    }

    private static void OnCornerRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((CoverImage)d).UpdateClip();
    }

    private static void OnFallbackGlyphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((CoverImage)d)._glyph.Text = (string?)e.NewValue ?? "\uE8D6";
    }

    private void UpdateClip()
    {
        var radius = CornerRadius.TopLeft;
        Clip = radius > 0 && ActualWidth > 0 && ActualHeight > 0
            ? new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), radius, radius)
            : null;
    }

    private static void OnSourceUrlChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var cover = (CoverImage)sender;
        cover.CancelPending();
        cover._url = (string?)args.NewValue;
        cover._failedUrl = null;
        cover._currentKey = null;
        cover._decodedWidth = 0;
        if (string.IsNullOrWhiteSpace(cover._url))
        {
            cover.ShowGlyph();
            return;
        }

        cover.TryLoad();
    }

    private bool TryLoad()
    {
        var url = _url;
        if (string.IsNullOrWhiteSpace(url))
        {
            ShowGlyph();
            return true;
        }

        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return false;
        }

        if (url == _failedUrl)
        {
            return true;
        }

        var width = TargetDecodeWidth();
        if (_currentKey != null && width > 0 && _decodedWidth > 0 && width <= _decodedWidth * 1.4)
        {
            return true;
        }

        var key = $"{url}#{width}";
        if (_currentKey == key)
        {
            return true;
        }

        if (TryGetCached(key, out var cached))
        {
            CancelPending();
            Apply(cached, width, key);
            return true;
        }

        RequestLoad(url, width, key);
        return true;
    }

    private int TargetDecodeWidth()
    {
        if (ActualWidth <= 0)
        {
            return 0;
        }

        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var pixels = (int)Math.Ceiling(ActualWidth * scale * DecodeScale);
        if (pixels <= 0)
        {
            return 0;
        }

        return Math.Min(pixels, MaxDecodeWidth);
    }

    private void RequestLoad(string url, int width, string key)
    {
        CancelPending();
        var cts = new CancellationTokenSource();
        _pending = cts;
        _ = LoadAndApplyAsync(url, width, key, cts.Token);
    }

    private async Task LoadAndApplyAsync(string url, int width, string key, CancellationToken token)
    {
        BitmapSource? source = null;
        try
        {
            source = await LoadSharedAsync(url, width, key, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            source = null;
        }

        if (token.IsCancellationRequested || !string.Equals(_url, url, StringComparison.Ordinal))
        {
            return;
        }

        if (source == null)
        {
            _failedUrl = url;
            if (_currentKey != null)
            {
                RemoveCached(_currentKey);
                _currentKey = null;
                _decodedWidth = 0;
            }

            ShowGlyph();
            return;
        }

        if (!TryGetCached(key, out var cached))
        {
            Store(key, source);
            cached = source;
        }

        Apply(cached, width, key);
    }

    private void CancelPending()
    {
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }

    private static async Task<BitmapSource?> LoadSharedAsync(string url, int width, string key, CancellationToken token)
    {
        Task<BitmapSource?> task;
        lock (InFlightLock)
        {
            if (!InFlight.TryGetValue(key, out var running))
            {
                running = Task.Run(() => DownloadAndDecodeAsync(url, width));
                InFlight[key] = running;
                _ = running.ContinueWith(
                    static (completed, state) =>
                    {
                        var id = (string)state!;
                        lock (InFlightLock)
                        {
                            if (InFlight.TryGetValue(id, out var current) && ReferenceEquals(current, completed))
                            {
                                InFlight.Remove(id);
                            }
                        }
                    },
                    key,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            task = running;
        }

        return await task.WaitAsync(token).ConfigureAwait(false);
    }

    private static async Task<BitmapSource?> DownloadAndDecodeAsync(string url, int width)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.IsFile)
        {
            return DecodeUri(uri, width);
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return null;
        }

        await DownloadSlots.WaitAsync().ConfigureAwait(false);
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength > MaxCoverBytes)
            {
                return null;
            }

            var bytes = await ReadBoundedBytesAsync(response.Content, MaxCoverBytes).ConfigureAwait(false);
            return bytes is not { Length: > 0 } ? null : DecodeBytes(bytes, width);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            DownloadSlots.Release();
        }
    }

    private static async Task<byte[]?> ReadBoundedBytesAsync(HttpContent content, long maxBytes)
    {
        await using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(chunk).ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }
    }

    private static BitmapSource? DecodeUri(Uri uri, int width)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = uri;
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (width > 0)
            {
                image.DecodePixelWidth = width;
            }

            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (IsDecodeFailure(ex))
        {
            return null;
        }
    }

    private static BitmapSource? DecodeBytes(byte[] bytes, int width)
    {
        try
        {
            var image = new BitmapImage();
            using var stream = new MemoryStream(bytes, writable: false);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (width > 0)
            {
                image.DecodePixelWidth = width;
            }

            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (IsDecodeFailure(ex))
        {
            return null;
        }
    }

    private static bool IsDecodeFailure(Exception ex) =>
        ex is IOException
            or NotSupportedException
            or ArgumentException
            or InvalidOperationException
            or System.Runtime.InteropServices.COMException;

    private void Apply(BitmapSource source, int decodedWidth, string key)
    {
        _currentKey = key;
        _decodedWidth = decodedWidth;
        _image.Source = source;
        _image.Visibility = System.Windows.Visibility.Visible;
        _glyph.Visibility = System.Windows.Visibility.Collapsed;
    }

    private void OnImageFailed()
    {
        _failedUrl = _url;
        if (_currentKey != null)
        {
            RemoveCached(_currentKey);
            _currentKey = null;
            _decodedWidth = 0;
        }

        ShowGlyph();
    }

    private void ShowGlyph()
    {
        _image.Source = null;
        _image.Visibility = System.Windows.Visibility.Collapsed;
        _glyph.Visibility = System.Windows.Visibility.Visible;
    }

    private static bool TryGetCached(string key, out BitmapSource image)
    {
        if (CoverIndex.TryGetValue(key, out var node))
        {
            CoverOrder.Remove(node);
            CoverOrder.AddFirst(node);
            image = node.Value.Image;
            return true;
        }

        image = null!;
        return false;
    }

    private static void Store(string key, BitmapSource image)
    {
        if (CoverIndex.TryGetValue(key, out var existing))
        {
            CoverOrder.Remove(existing);
            CoverIndex.Remove(key);
        }

        var node = new LinkedListNode<CachedCover>(new CachedCover(key, image));
        CoverOrder.AddFirst(node);
        CoverIndex[key] = node;
        while (CoverOrder.Count > MaxCachedCovers)
        {
            var oldest = CoverOrder.Last;
            if (oldest == null)
            {
                break;
            }

            CoverOrder.RemoveLast();
            CoverIndex.Remove(oldest.Value.Key);
        }
    }

    private static void RemoveCached(string key)
    {
        if (CoverIndex.TryGetValue(key, out var node))
        {
            CoverOrder.Remove(node);
            CoverIndex.Remove(key);
        }
    }

    private sealed class CachedCover
    {
        public CachedCover(string key, BitmapSource image)
        {
            Key = key;
            Image = image;
        }

        public string Key { get; }

        public BitmapSource Image { get; }
    }
}
