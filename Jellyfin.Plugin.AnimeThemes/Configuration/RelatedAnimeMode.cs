namespace Jellyfin.Plugin.AnimeThemes.Configuration;

/// <summary>
/// Which other anime of the same AnimeThemes series add their themes to a series in the library.
/// </summary>
public enum RelatedAnimeMode
{
    /// <summary>
    /// Only the anime with the series' own AniDB ID.
    /// </summary>
    None,

    /// <summary>
    /// Also all regular TV and TV_SHORT seasons of the same show, including earlier seasons.
    /// </summary>
    LaterSeasons,

    /// <summary>
    /// Also all regular TV and TV_SHORT seasons, movies, OVAs, ONAs and specials of the same show.
    /// </summary>
    LaterSeasonsAndSpecials
}
