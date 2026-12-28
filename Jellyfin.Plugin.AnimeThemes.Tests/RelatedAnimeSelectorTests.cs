using System.Collections.ObjectModel;
using Jellyfin.Plugin.AnimeThemes.Configuration;
using Jellyfin.Plugin.AnimeThemes.Models;
using Xunit;

namespace Jellyfin.Plugin.AnimeThemes.Tests;

public sealed class RelatedAnimeSelectorTests
{
    private static Anime CreateMain(int id, string name, int aniDbId)
        => new(
            id,
            name,
            "series",
            2020,
            new Collection<Resource>([new Resource(1, aniDbId, Sites.ANIDB)]),
            []);

    private static SeriesMember Member(int id, string name, string format, int? aniDbId)
        => new(id, name, format, 2020, aniDbId);

    private static IReadOnlyDictionary<int, AniBridgeAnimePlacement> Placements(params (int AniDbId, string SeriesKey, int[] Seasons)[] entries)
        => entries.ToDictionary(
            entry => entry.AniDbId,
            entry => new AniBridgeAnimePlacement(entry.SeriesKey, entry.Seasons.ToHashSet(), entry.Seasons.ToHashSet()));

    private static AniBridgeAnimePlacement Placement(string seriesKey, int[] seasons, int[] regularSeasons)
        => new(seriesKey, seasons.ToHashSet(), regularSeasons.ToHashSet());

    private static string[] Pick(
        Anime main,
        RelatedAnimeMode mode,
        int[] libraryAniDbIds,
        string[] libraryTvdbSeriesIds,
        IReadOnlyDictionary<int, AniBridgeAnimePlacement> placements,
        params SeriesMember[] members)
        => RelatedAnimeSelector.Select(
                main,
                members,
                mode,
                libraryAniDbIds.ToHashSet(),
                libraryTvdbSeriesIds.ToHashSet(StringComparer.Ordinal),
                placements)
            .Select(member => member.Name)
            .ToArray();

    [Fact]
    public void Higurashi2006KeepsKaiButNotTheSeparateGouSotsuContinuity()
    {
        var mappings = Placements(
            (3574, "79682", [1]),
            (4894, "79682", [2]),
            (15350, "385002", [1]),
            (16137, "385002", [2]));

        var picked = Pick(
            CreateMain(1, "Higurashi no Naku Koro ni", 3574),
            RelatedAnimeMode.LaterSeasons,
            [3574],
            ["79682"],
            mappings,
            Member(2, "Higurashi no Naku Koro ni Kai", "TV", 4894),
            Member(3, "Higurashi no Naku Koro ni Gou", "TV", 15350),
            Member(4, "Higurashi no Naku Koro ni Sotsu", "TV", 16137));

        Assert.Equal(["Higurashi no Naku Koro ni Kai"], picked);
    }

    [Fact]
    public void SelectsEarlierAndLaterRegularSeasonsWithoutRequiringThemInTheLibrary()
    {
        var mappings = Placements(
            (100, "12345", [3]),
            (101, "12345", [1]),
            (102, "12345", [2]),
            (103, "12345", [0]),
            (104, "54321", [4]));

        var picked = Pick(
            CreateMain(1, "Main show", 100),
            RelatedAnimeMode.LaterSeasons,
            [100],
            ["12345"],
            mappings,
            Member(2, "Earlier season entry", "TV", 101),
            Member(3, "Later season entry", "TV_SHORT", 102),
            Member(4, "Season zero entry", "TV", 103),
            Member(5, "Other TVDB show", "TV", 104),
            Member(6, "Movie", "MOVIE", 105));

        Assert.Equal(["Earlier season entry", "Later season entry"], picked);
    }

    [Fact]
    public void SpecialsModeIncludesAllSpecialFormatsOfTheSameShowAndNoOtherShow()
    {
        var mappings = new Dictionary<int, AniBridgeAnimePlacement>
        {
            [100] = Placement("12345", [1], [1]),
            [101] = Placement("12345", [0], []),
            [102] = Placement("12345", [0], []),
            [103] = Placement("12345", [0], []),
            [104] = Placement("12345", [0], []),
            [105] = Placement("54321", [0], []),
        };

        var picked = Pick(
            CreateMain(1, "Main show", 100),
            RelatedAnimeMode.LaterSeasonsAndSpecials,
            [100],
            ["12345"],
            mappings,
            Member(2, "Movie", "MOVIE", 101),
            Member(3, "OVA", "OVA", 102),
            Member(4, "ONA", "ONA", 103),
            Member(5, "Special", "SPECIAL", 104),
            Member(6, "Unrelated special", "SPECIAL", 105));

        Assert.Equal(["Movie", "OVA", "ONA", "Special"], picked);
    }

    [Fact]
    public void SpecialsAreNotIncludedWithoutTheSpecialsModeButRegularOnaIsIncluded()
    {
        var mappings = new Dictionary<int, AniBridgeAnimePlacement>
        {
            [100] = Placement("12345", [1], [1]),
            [101] = Placement("12345", [0], []),
            [102] = Placement("12345", [5], [5]),
        };

        var picked = Pick(
            CreateMain(1, "Main show", 100),
            RelatedAnimeMode.LaterSeasons,
            [100],
            ["12345"],
            mappings,
            Member(2, "Movie", "MOVIE", 101),
            Member(3, "ONA special", "ONA", 101),
            Member(4, "ONA regular season", "ONA", 102));

        Assert.Equal(["ONA regular season"], picked);
    }

    [Fact]
    public void RequiresOnlyTheSameLibraryTvdbShowIdForTheMainAnime()
    {
        var mappings = Placements(
            (100, "12345", [1]),
            (101, "12345", [2]));

        var picked = Pick(
            CreateMain(1, "Main show", 100),
            RelatedAnimeMode.LaterSeasons,
            [100],
            ["54321"],
            mappings,
            Member(2, "Second season", "TV", 101));

        Assert.Empty(picked);
    }

    [Fact]
    public void LibraryItemsAndMembersWithoutAniDbIdsAreNotAdded()
    {
        var mappings = Placements(
            (100, "12345", [1]),
            (101, "12345", [2]));

        var picked = Pick(
            CreateMain(1, "Main show", 100),
            RelatedAnimeMode.LaterSeasons,
            [100, 101],
            ["12345"],
            mappings,
            Member(2, "Already in library", "TV", 101),
            Member(3, "No AniDB id", "TV", null));

        Assert.Empty(picked);
    }

    [Fact]
    public void UnmappedCandidatesAreLimitedByModeAndIgnoredWhenAlreadyInLibrary()
    {
        var members = new[]
        {
            Member(1, "Unmapped TV", "TV", 201),
            Member(2, "Library TV", "TV_SHORT", 202),
            Member(3, "Unmapped movie", "MOVIE", 203),
            Member(4, "Unmapped OVA", "OVA", 204),
            Member(5, "Unsupported", "MUSIC", 205),
        };
        var libraryIds = new HashSet<int> { 202 };
        var placements = Placements();

        var withoutSpecials = RelatedAnimeSelector.FindUnmappedCandidates(
            members,
            RelatedAnimeMode.LaterSeasons,
            libraryIds,
            placements);
        var withSpecials = RelatedAnimeSelector.FindUnmappedCandidates(
            members,
            RelatedAnimeMode.LaterSeasonsAndSpecials,
            libraryIds,
            placements);

        Assert.Equal(["Unmapped TV"], withoutSpecials.Select(member => member.Name));
        Assert.Equal(["Unmapped TV", "Unmapped movie", "Unmapped OVA"], withSpecials.Select(member => member.Name));
    }

    [Fact]
    public void NoneSelectsNothing()
    {
        var picked = Pick(
            CreateMain(1, "Main show", 100),
            RelatedAnimeMode.None,
            [100],
            ["12345"],
            Placements(),
            Member(2, "Second season", "TV", 101));

        Assert.Empty(picked);
    }
}
