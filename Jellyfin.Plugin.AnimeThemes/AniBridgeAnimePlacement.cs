using System.Collections.Generic;

namespace Jellyfin.Plugin.AnimeThemes;

internal sealed record AniBridgeAnimePlacement(
    string SeriesKey,
    IReadOnlySet<int> SeasonNumbers,
    IReadOnlySet<int> RegularSeasonNumbers);
