using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class PlaylistCard
{
    public PlaylistCard(Playlist playlist)
    {
        Playlist = playlist;
        KindText = playlist.Kind switch
        {
            PlaylistKind.Owned => "自建歌单",
            PlaylistKind.Collected => "收藏歌单",
            PlaylistKind.Chart => "榜单",
            _ => "未知类型",
        };
        if (playlist.Count is { } count)
        {
            KindText += $" · {(int)count} 首";
        }
    }

    public Playlist Playlist { get; }

    public string Title => Playlist.Title;

    public string? CoverUrl => Playlist.CoverUrl;

    public string KindText { get; }
}

public partial class PlaylistGridControl : UserControl
{
    private readonly ObservableCollection<PlaylistCard> _cards = new();

    public PlaylistGridControl()
    {
        InitializeComponent();
        Grid.ItemsSource = _cards;
    }

    public event Action<Playlist>? PlaylistRequested;

    public string EmptyText
    {
        get => EmptyTextBlock.Text;
        set
        {
            EmptyTextBlock.Text = value;
            EmptyTextBlock.Visibility = _cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void Reset(IReadOnlyList<Playlist> playlists)
    {
        _cards.Clear();
        foreach (var playlist in playlists)
        {
            _cards.Add(new PlaylistCard(playlist));
        }

        EmptyTextBlock.Visibility = _cards.Count == 0 && EmptyText.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PlaylistCard card)
        {
            PlaylistRequested?.Invoke(card.Playlist);
        }
    }
}
