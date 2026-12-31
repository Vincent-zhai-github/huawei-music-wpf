using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HuaweiMusic.Core;

public enum Quality
{
    Standard,
    Hq,
    Lossless,
    HiRes,
    Ultra,
}

public enum PlaylistKind
{
    Owned,
    Collected,
    Chart,
    Unknown,
}

public sealed record TrackQualityInfo(Quality Quality, string? Format, double? FileSize);

public sealed record ArtistRef(string? Id, string Name);

public sealed record AlbumRef(string Id, string Title);

public sealed record Track
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required IReadOnlyList<ArtistRef> Artists { get; init; }
    public AlbumRef? Album { get; init; }
    public string? CoverUrl { get; init; }
    public double? DurationSeconds { get; init; }
    public bool Available { get; init; }
    public IReadOnlyList<TrackQualityInfo>? Qualities { get; init; }
}

public sealed record Playlist(
    string Id,
    string Title,
    string? CoverUrl,
    double? Count,
    PlaylistKind Kind,
    string? Description);

public sealed record PlaylistList(IReadOnlyList<Playlist> Playlists, bool Truncated);

public sealed record AlbumSummary(
    string Id,
    string Title,
    string? CoverUrl,
    double? Count,
    IReadOnlyList<ArtistRef> Artists);

public sealed record ArtistSummary(string Id, string Name, string? CoverUrl);

public sealed record AlbumEntry(string Id, string Title, string? CoverUrl, double? Count);

public sealed record Playback(string Url, Quality? ActualQuality, string? ContentType, double? DurationSeconds);

public sealed record UserProfile(string? Nickname, string? AvatarUrl);

public sealed record MusicSession(
    string Token,
    string? SnsUserID,
    string? ExpireTime,
    MusicOAuth? Oauth,
    string? DeviceId = null,
    UserProfile? Profile = null);

public sealed record MusicOAuth(
    string RefreshToken,
    string? AccessToken = null,
    long? AccessExpiresAt = null);

public sealed record RecentPlayEntry(
    string? SongCode,
    string ContentCode,
    string ContentType,
    string? SongName,
    string? ListenType,
    double? Duration,
    string CreateTime,
    int? PlayCount,
    double? SongDuration);

public sealed record RecentPlayInput(
    string TrackId,
    string Title,
    double ListenedSeconds,
    double? SongDurationSeconds);

public sealed record FavoritesPage(
    IReadOnlyList<Track> Tracks,
    IReadOnlyList<string> EntryIds,
    int NextStart,
    bool HasMore);

public sealed record PlaylistDetail(
    Playlist Playlist,
    IReadOnlyList<Track> Tracks,
    int NextStart,
    bool HasMore);

public sealed record SearchPage(IReadOnlyList<Track> Tracks, double? Total, int NextStart, bool HasMore);

public enum OperationItemKind
{
    Other,
    Banner,
    Song,
    Album,
    Playlist,
    Chart,
}

public sealed record OperationItem(
    string Id,
    string Title,
    string? Subtitle,
    string? CoverUrl,
    string? Description,
    OperationItemKind Kind,
    double? PlayCount,
    double? TotalCount);

public sealed record OperationColumn(
    string Id,
    string Title,
    string ContentType,
    IReadOnlyList<OperationItem> Items);

public sealed record OperationPage(int PageType, IReadOnlyList<OperationColumn> Columns);

public sealed record HistoryPage(IReadOnlyList<Track> Tracks);

public sealed record DailyRecommendPage(
    string Title,
    string? Description,
    string? CoverUrl,
    IReadOnlyList<Track> Tracks);

public sealed record PrivateFmFeedback(
    IReadOnlyList<string>? Play = null,
    IReadOnlyList<string>? Collect = null,
    IReadOnlyList<string>? Cancel = null,
    IReadOnlyList<string>? Dislike = null,
    IReadOnlyList<string>? Download = null,
    IReadOnlyList<string>? Share = null);

public sealed record PrivateFmBatch(IReadOnlyList<Track> Tracks);

public sealed record AlbumDetail(AlbumSummary Album, IReadOnlyList<Track> Tracks, int NextStart, bool HasMore);

public sealed record ArtistDetail(
    ArtistSummary Artist,
    IReadOnlyList<Track> Tracks,
    IReadOnlyList<AlbumEntry> Albums);

public static class CoreJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
