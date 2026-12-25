// 决定性对照实验：系统代理（xray 127.0.0.1:10808）是否是播放失败根因。
// 1) 默认 HttpClient（走系统代理）请求失败组 URL，回调打印实际收到的证书
// 2) 直连 HttpClient（UseProxy=false）下载同一 URL -> 本地 .flac
// 3) MediaPlayer 打开原样 URL（走系统代理，与 WPF 应用同路径）
// 4) MediaPlayer 打开直连下载的本地文件
// 5) 成功组 URL 原样打开作为对照
using System.Net;
using System.Net.Http;
using System.Net.Security;
using HuaweiMusic.Core;
using Windows.Media.Core;
using Windows.Media.Playback;

var dataDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HuaweiMusic");
var stored = await SessionStore.LoadSessionAsync(dataDir);
if (stored == null)
{
    Console.WriteLine("no session");
    return 1;
}

var session = new MusicSession(stored.Music.Token, stored.Music.SnsUserID, stored.Music.ExpireTime, null);

Playback failPlayback;
Playback okPlayback;
try
{
    failPlayback = await HuaweiApi.ResolvePlaybackAsync(session, "66709387", Quality.Lossless);
    okPlayback = await HuaweiApi.ResolvePlaybackAsync(session, "74922996", Quality.Lossless);
}
catch (Exception error)
{
    Console.WriteLine($"resolve failed: {error.Message}");
    return 1;
}

Console.WriteLine($"FAIL url host={new Uri(failPlayback.Url).Host}");
Console.WriteLine($"OK   url host={new Uri(okPlayback.Url).Host}");

// 1) 走系统代理：抓实际证书
using (var proxied = new HttpClient(new SocketsHttpHandler
{
    SslOptions = new SslClientAuthenticationOptions
    {
        RemoteCertificateValidationCallback = (_, cert, _, errors) =>
        {
            var x509 = new System.Security.Cryptography.X509Certificates.X509Certificate2(cert!);
            Console.WriteLine($"  proxied cert subject={x509.Subject}");
            Console.WriteLine($"  proxied cert issuer={x509.Issuer} errors={errors}");
            return true;
        },
    },
}) { Timeout = TimeSpan.FromSeconds(30) })
{
    try
    {
        using var response = await proxied.GetAsync(failPlayback.Url, HttpCompletionOption.ResponseHeadersRead);
        Console.WriteLine($"proxy-get : HTTP {(int)response.StatusCode} ctype={response.Content.Headers.ContentType}");
    }
    catch (Exception error)
    {
        Console.WriteLine($"proxy-get : FAIL {error.GetBaseException().GetType().Name}: {error.GetBaseException().Message}");
    }
}

// 2) 直连下载
var tempDir = Path.Combine(Path.GetTempPath(), "hw-probe");
Directory.CreateDirectory(tempDir);
var local = Path.Combine(tempDir, "66709387.flac");
using (var direct = new HttpClient(new SocketsHttpHandler { UseProxy = false })
       { Timeout = TimeSpan.FromSeconds(60) })
{
    try
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, failPlayback.Url);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 2_097_151);
        using var response = await direct.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        await File.WriteAllBytesAsync(local, bytes);
        Console.WriteLine($"direct-get: HTTP {(int)response.StatusCode} bytes={bytes.Length}");
    }
    catch (Exception error)
    {
        Console.WriteLine($"direct-get: FAIL {error.GetBaseException().Message}");
        return 1;
    }
}

// 3) 原样 URL（走系统代理）
Console.WriteLine($"url-open (proxy): {await OpenWithMediaPlayerAsync(failPlayback.Url)}");
// 4) 本地文件
Console.WriteLine($"local-open      : {await OpenWithMediaPlayerAsync(new Uri(local).AbsoluteUri)}");
// 5) 成功组对照
Console.WriteLine($"ok-open (proxy) : {await OpenWithMediaPlayerAsync(okPlayback.Url)}");

try { Directory.Delete(tempDir, recursive: true); } catch { }
return 0;

static async Task<string> OpenWithMediaPlayerAsync(string url)
{
    var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var player = new MediaPlayer();
    void OnFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => completion.TrySetResult(
        $"FAILED error={args.Error} hr=0x{(args.ExtendedErrorCode?.HResult ?? 0):x8}");
    void OnOpened(MediaPlayer sender, object args) => completion.TrySetResult(
        $"OPENED duration={sender.NaturalDuration.TotalSeconds:0.0}s");
    player.MediaFailed += OnFailed;
    player.MediaOpened += OnOpened;
    player.Source = MediaSource.CreateFromUri(new Uri(url));
    player.Play();
    var finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(8)));
    var result = finished == completion.Task ? await completion.Task : "TIMEOUT";
    player.MediaFailed -= OnFailed;
    player.MediaOpened -= OnOpened;
    player.Dispose();
    return result;
}
