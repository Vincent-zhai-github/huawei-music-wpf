namespace HuaweiMusic.Core;

public static class FavoritesPagination
{
    public static FavoritesPage<TTrack> MergeFavoritesPage<TTrack>(
        IReadOnlyList<TTrack> existingTracks,
        FavoritesPage<TTrack> page,
        Func<TTrack, string> idOf)
    {
        var knownIds = new HashSet<string>(existingTracks.Select(idOf));
        var appended = new List<TTrack>();
        foreach (var track in page.Tracks)
        {
            if (!knownIds.Add(idOf(track)))
            {
                continue;
            }

            appended.Add(track);
        }

        var tracks = existingTracks.Concat(appended).ToArray();
        return new FavoritesPage<TTrack>(
            tracks, page.NextStart, page.HasMore && appended.Count > 0, null, page.Truncated);
    }
}
