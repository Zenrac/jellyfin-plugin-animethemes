using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.AnimeThemes.Configuration;
using Jellyfin.Plugin.AnimeThemes.Models;

namespace Jellyfin.Plugin.AnimeThemes;

/// <summary>
/// Selects entries of the same TVDB show from an AnimeThemes series.
/// </summary>
internal static class RelatedAnimeSelector
{
    private static readonly HashSet<string> _seasonFormats = new(StringComparer.Ordinal) { "TV", "TV_SHORT" };
    private static readonly HashSet<string> _specialFormats = new(StringComparer.Ordinal) { "MOVIE", "OVA", "ONA", "SPECIAL" };

    /// <summary>
    /// Selects all mapped seasons, and optionally specials, of the same TVDB show.
    /// </summary>
    /// <param name="anime">The anime found for the library item.</param>
    /// <param name="members">The members of the anime's series.</param>
    /// <param name="mode">Which kinds of entries to keep.</param>
    /// <param name="libraryAniDbIds">AniDB IDs of all the library's items: those have their own themes already.</param>
    /// <param name="libraryTvdbSeriesIds">TVDB show IDs attached to the library series.</param>
    /// <param name="placements">AniBridge TVDB show and season placements keyed by AniDB ID.</param>
    /// <returns>The related anime to add, each once.</returns>
    internal static IEnumerable<SeriesMember> Select(
        Anime anime,
        IEnumerable<SeriesMember> members,
        RelatedAnimeMode mode,
        IReadOnlySet<int> libraryAniDbIds,
        IReadOnlySet<string> libraryTvdbSeriesIds,
        IReadOnlyDictionary<int, AniBridgeAnimePlacement> placements)
    {
        if (mode == RelatedAnimeMode.None
            || anime.AniDbId is not { } mainAniDbId
            || !placements.TryGetValue(mainAniDbId, out var mainPlacement)
            || !libraryTvdbSeriesIds.Contains(mainPlacement.SeriesKey))
        {
            return [];
        }

        return members
            .Where(m => m.Id != anime.Id)
            .Where(m => m.AniDbId is { } id
                && !libraryAniDbIds.Contains(id)
                && placements.TryGetValue(id, out var placement)
                && placement.SeriesKey == mainPlacement.SeriesKey
                && IsIncludedCandidate(m, placement, mode))
            .DistinctBy(m => m.Id);
    }

    internal static IEnumerable<SeriesMember> FindUnmappedCandidates(
        IEnumerable<SeriesMember> members,
        RelatedAnimeMode mode,
        IReadOnlySet<int> libraryAniDbIds,
        IReadOnlyDictionary<int, AniBridgeAnimePlacement> placements)
        => members
            .Where(member => IsCandidateFormat(member.Format, mode)
                && member.AniDbId is { } id
                && !libraryAniDbIds.Contains(id)
                && !placements.ContainsKey(id))
            .DistinctBy(member => member.Id);

    private static bool IsIncludedCandidate(SeriesMember member, AniBridgeAnimePlacement placement, RelatedAnimeMode mode)
        => member.Format is { } format
            && (((_seasonFormats.Contains(format) || format == "ONA") && placement.RegularSeasonNumbers.Any(season => season >= 1))
                || (mode == RelatedAnimeMode.LaterSeasonsAndSpecials && _specialFormats.Contains(format)));

    private static bool IsCandidateFormat(string? format, RelatedAnimeMode mode)
        => mode != RelatedAnimeMode.None
            && format is not null
            && (_seasonFormats.Contains(format)
                || (mode == RelatedAnimeMode.LaterSeasonsAndSpecials && _specialFormats.Contains(format)));
}
