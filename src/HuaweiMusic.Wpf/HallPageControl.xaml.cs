using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public enum HallCardKind
{
    Track,
    Playlist,
    Banner,
}

public abstract class HallCard
{
    protected HallCard(HallCardKind kind, string? coverUrl, string title, string subtitle, string tooltip)
    {
        Kind = kind;
        CoverUrl = coverUrl;
        Title = title;
        Subtitle = subtitle;
        Tooltip = tooltip;
    }

    public HallCardKind Kind { get; }

    public string? CoverUrl { get; }

    public string Title { get; }

    public string Subtitle { get; }

    public string Tooltip { get; }
}

public sealed class HallOperationCard : HallCard
{
    public HallOperationCard(OperationItem item, IReadOnlyList<Track> queue, int index, HallCardKind kind)
        : base(kind, item.CoverUrl, item.Title, SubtitleOf(item), TooltipOf(item))
    {
        Item = item;
        Queue = queue;
        Index = index;
    }

    public OperationItem Item { get; }

    public IReadOnlyList<Track> Queue { get; }

    public int Index { get; }

    private static string SubtitleOf(OperationItem item) => item.Kind switch
    {
        OperationItemKind.Song => item.Subtitle is { Length: > 0 } artist ? artist : "未知艺人",
        OperationItemKind.Playlist or OperationItemKind.Chart => item.PlayCount is { } plays && plays > 0
            ? FormatCount(plays)
            : item.TotalCount is { } count ? $"{(int)count} 首" : "歌单",
        _ => item.Subtitle ?? string.Empty,
    };

    private static string TooltipOf(OperationItem item) => item.Subtitle is { Length: > 0 } subtitle
        ? $"{item.Title} · {subtitle}"
        : item.Title;

    private static string FormatCount(double value)
    {
        if (value >= 100_000_000)
        {
            return (value / 100_000_000).ToString("0.#", CultureInfo.InvariantCulture) + " 亿";
        }

        return value >= 10_000
            ? (value / 10_000).ToString("0.#", CultureInfo.InvariantCulture) + " 万"
            : ((long)value).ToString(CultureInfo.InvariantCulture);
    }
}

public sealed class HallSection
{
    public HallSection(string title, HallCardKind kind, IReadOnlyList<HallCard> items, string emptyText)
    {
        Title = title;
        Kind = kind;
        Items = items;
        EmptyText = emptyText;
    }

    public string Title { get; }

    public HallCardKind Kind { get; }

    public IReadOnlyList<HallCard> Items { get; }

    public string EmptyText { get; }

    public Visibility EmptyVisibility => Items.Count == 0 && EmptyText.Length > 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility BannerVisibility => Items.Count > 0 && Kind == HallCardKind.Banner
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility TrackVisibility => Items.Count > 0 && Kind == HallCardKind.Track
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility PlaylistVisibility => Items.Count > 0 && Kind == HallCardKind.Playlist
        ? Visibility.Visible
        : Visibility.Collapsed;
}

public partial class HallPageControl : PageControl
{
    private const int MaxOperationSections = 16;
    private const int MaxOperationItems = 9;
    private const int MusicHallPageType = 1002;

    private IReadOnlyList<OperationColumn> _operation = Array.Empty<OperationColumn>();
    private int _generation;

    public HallPageControl()
    {
        InitializeComponent();
    }

    public void Activate()
    {
        _ = RefreshAsync(false);
    }

    public void ResetAccount(bool authenticated)
    {
        _generation += 1;
        _operation = Array.Empty<OperationColumn>();
        SectionList.ItemsSource = null;
        LoadingText.Visibility = Visibility.Collapsed;
        if (authenticated)
        {
            Activate();
        }
    }

    private async Task RefreshAsync(bool force)
    {
        if (Ctx == null)
        {
            return;
        }

        var generation = ++_generation;
        LoadingText.Visibility = Visibility.Visible;
        try
        {
            var columns = await LoadOperationAsync(force).ConfigureAwait(true);
            if (generation != _generation)
            {
                return;
            }

            _operation = columns;
        }
        finally
        {
            if (generation == _generation)
            {
                LoadingText.Visibility = Visibility.Collapsed;
                Render();
            }
        }
    }

    private async Task<IReadOnlyList<OperationColumn>> LoadOperationAsync(bool force)
    {
        if (!force && _operation.Count > 0)
        {
            return _operation;
        }

        var result = await Ctx!.Music.GetOperationPageAsync(MusicHallPageType, force).ConfigureAwait(true);
        return result.Ok && result.Value != null
            ? result.Value.Columns
            : Array.Empty<OperationColumn>();
    }

    private void Render()
    {
        SectionList.ItemsSource = OperationSections();
    }

    private IEnumerable<HallSection> OperationSections()
    {
        var sections = new List<HallSection>();
        foreach (var column in _operation)
        {
            if (sections.Count >= MaxOperationSections)
            {
                break;
            }

            var items = column.Items
                .Where(item => item.Kind != OperationItemKind.Other)
                .Take(MaxOperationItems)
                .ToArray();
            if (items.Length == 0)
            {
                continue;
            }

            if (items[0].Kind == OperationItemKind.Banner)
            {
                items = items.Take(1).ToArray();
            }
            else if (items.Length < 3)
            {
                continue;
            }

            sections.Add(OperationSection(column, items));
        }

        if (sections.Count == 0)
        {
            sections.Add(new HallSection(
                "音乐厅精选",
                HallCardKind.Playlist,
                Array.Empty<HallCard>(),
                "运营内容暂时无法加载。"));
        }

        return sections;
    }

    private static HallSection OperationSection(OperationColumn column, IReadOnlyList<OperationItem> items)
    {
        var kind = items[0].Kind switch
        {
            OperationItemKind.Banner => HallCardKind.Banner,
            OperationItemKind.Song => HallCardKind.Track,
            _ => HallCardKind.Playlist,
        };
        var queue = items
            .Where(item => item.Kind == OperationItemKind.Song)
            .Select(OperationTrackOf)
            .ToArray();
        var cards = items
            .Select((item, index) => (HallCard)new HallOperationCard(item, queue, index, kind))
            .ToArray();
        return new HallSection(column.Title, kind, cards, string.Empty);
    }

    private static Track OperationTrackOf(OperationItem item) => new()
    {
        Id = item.Id,
        Title = item.Title,
        Artists = item.Subtitle is { Length: > 0 } name
            ? new[] { new ArtistRef(null, name) }
            : Array.Empty<ArtistRef>(),
        CoverUrl = item.CoverUrl,
        Available = true,
    };

    private void OnCardClick(object sender, RoutedEventArgs e)
    {
        if (Ctx == null || ((FrameworkElement)sender).DataContext is not HallCard card)
        {
            return;
        }

        if (card is HallOperationCard operation)
        {
            OpenOperation(operation);
        }
    }

    private void OpenOperation(HallOperationCard card)
    {
        if (Ctx == null)
        {
            return;
        }

        switch (card.Item.Kind)
        {
            case OperationItemKind.Song:
                if (card.Queue.Count > 0)
                {
                    _ = Ctx.Playback.PlayAsync(
                        card.Queue, Math.Clamp(card.Index, 0, card.Queue.Count - 1));
                }

                break;
            case OperationItemKind.Album:
                Ctx.Navigate(new AppView(AppViewKind.Album, AlbumId: card.Item.Id));
                break;
            case OperationItemKind.Playlist:
            case OperationItemKind.Chart:
                Ctx.Navigate(new AppView(AppViewKind.Playlist, new Playlist(
                    card.Item.Id,
                    card.Item.Title,
                    card.Item.CoverUrl,
                    card.Item.TotalCount,
                    card.Item.Kind == OperationItemKind.Chart ? PlaylistKind.Chart : PlaylistKind.Collected,
                    card.Item.Description)));
                break;
        }
    }
}
