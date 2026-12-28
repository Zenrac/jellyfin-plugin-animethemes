using System.Collections.ObjectModel;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Jellyfin.Plugin.AnimeThemes.Configuration;
using Jellyfin.Plugin.AnimeThemes.Models;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.AnimeThemes.Tests;

/// <summary>
/// Runs the downloader against a temporary series folder, a fake CDN and a fake ffmpeg that copies its input.
/// </summary>
public sealed class AnimeThemesDownloaderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("animethemes-test-").FullName;

    // What the library returns for an id (the item's current state), and the items whose themes were registered.
    private readonly Dictionary<Guid, MediaBrowser.Controller.Entities.BaseItem> _library = [];
    private readonly List<MediaBrowser.Controller.Entities.BaseItem> _refreshed = [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string SeriesFolder => Path.Combine(_root, "series");

    private string MusicFolder => Path.Combine(SeriesFolder, "theme-music");

    private string VideoFolder => Path.Combine(SeriesFolder, "backdrops");

    private static Anime OneAnime(params AnimeTheme[] themes) => AnimeWith(1, 10, themes);

    private static Anime AnimeWith(int id, int aniDbId, params AnimeTheme[] themes)
        => new(id, "Show", "show", 2000, new Collection<Resource>([new Resource(id, aniDbId, Sites.ANIDB)]), new Collection<AnimeTheme>(themes));

    private static AnimeTheme Theme(int id, ThemeType type, params AnimeThemeEntry[] entries)
        => new(id, type, id, null, $"{type}{id}", new Collection<AnimeThemeEntry>(entries));

    private static AnimeThemeEntry Entry(int id, int version, string videoName, string audioName, VideoSource source = VideoSource.BD, OverlapType overlap = OverlapType.None, bool spoiler = false)
        => new(id, version, null, false, spoiler, new Collection<Video>([
            new Video(id, videoName + ".webm", videoName, source, overlap, $"https://v.test/{videoName}.webm", true,
                new Audio(id, audioName + ".ogg", audioName, "audio/ogg", $"https://a.test/{audioName}.ogg"))
        ]));

    private (AnimeThemesDownloader Downloader, List<string> Requests) CreateDownloader(HttpStatusCode mediaStatus, params string[] apiResponseBodies)
    {
        // A stand-in for ffmpeg: "-hide_banner -nostdin -y -i <input> ... <output>" copies input to output.
        var ffmpeg = Path.Combine(_root, "fake-ffmpeg.sh");
        File.WriteAllText(ffmpeg, "#!/bin/sh\nfor last; do :; done\ncp \"$5\" \"$last\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(ffmpeg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var requests = new List<string>();
        var factory = new MediaFactory(requests, mediaStatus, apiResponseBodies);
        var encoder = DispatchProxy.Create<IMediaEncoder, EncoderProxy>();
        ((EncoderProxy)(object)encoder).EncoderPath = ffmpeg;
        var downloader = new AnimeThemesDownloader(
            encoder,
            factory,
            NullLogger<AnimeThemesDownloader>.Instance,
            id => _library.GetValueOrDefault(id),
            (item, _) =>
            {
                _refreshed.Add(item);
                return Task.CompletedTask;
            },
            new AniBridgeSeriesMappings(Path.Combine(_root, "anidb", "anibridge-mappings.json"), NullLogger<AnimeThemesDownloader>.Instance));
        return (downloader, requests);
    }

    private Series CreateSeries(int? aniDbId = null)
    {
        Directory.CreateDirectory(SeriesFolder);
        var series = new Series { Id = Guid.NewGuid(), Name = "Show", Path = SeriesFolder };
        if (aniDbId is { } id)
        {
            series.ProviderIds["AniDB"] = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        _library[series.Id] = series;
        return series;
    }

    private static PluginConfiguration Config(bool forceSync, FetchType audio, FetchType video, bool allVersions = false)
    {
        var config = new PluginConfiguration { ForceSync = forceSync };
        config.AudioSettings.FetchType = audio;
        config.AudioSettings.Volume = 0.4;
        config.AudioSettings.AllVersions = allVersions;
        config.VideoSettings.FetchType = video;
        config.VideoSettings.Volume = 0.4;
        config.VideoSettings.IgnoreThemesWithCredits = false;
        config.VideoSettings.AllVersions = allVersions;
        return config;
    }

    private static string[] Names(string folder) => Directory.Exists(folder)
        ? Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!
        : [];

    private async Task WriteAniBridgeMappings(string contents)
    {
        var mappingPath = Path.Combine(_root, "anidb", "anibridge-mappings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(mappingPath)!);
        await File.WriteAllTextAsync(mappingPath, contents);
    }

    private static async Task<ItemWithAnime> ResolveSingle(
        AnimeThemesDownloader downloader,
        Series series,
        RelatedAnimeMode mode,
        IReadOnlySet<int> libraryAniDbIds,
        IReadOnlyDictionary<Guid, IReadOnlySet<string>> tvdbSeriesIdsBySeries)
    {
        var resolved = new List<ItemWithAnime>();
        await foreach (var item in downloader.ResolveItems(
            [series],
            new PluginConfiguration { RelatedAnime = mode },
            CancellationToken.None,
            libraryAniDbIds,
            tvdbSeriesIdsBySeries))
        {
            resolved.Add(item);
        }

        return Assert.Single(resolved);
    }

    private static string AnimeLookupResponse(params (int Id, int AniDbId, string Name, string Format, string SeriesSlug)[] entries)
    {
        var anime = entries.Select(entry => new
        {
            id = entry.Id,
            slug = $"anime-{entry.AniDbId}",
            year = 2020,
            format = entry.Format,
            title = new { romaji = entry.Name },
            resourcesV2 = new[] { new { id = entry.Id, site = "ANIDB", externalId = entry.AniDbId } },
            series = new { nodes = new[] { new { slug = entry.SeriesSlug } } },
            themes = Array.Empty<object>(),
        });
        return JsonSerializer.Serialize(new { data = new { filterAnimeByExternalSite = anime } });
    }

    private static string SeriesMembersResponse(params (int Id, int AniDbId, string Name, string Format)[] entries)
    {
        var nodes = entries.Select(entry => new
        {
            id = entry.Id,
            slug = $"anime-{entry.AniDbId}",
            year = 2020,
            format = entry.Format,
            title = new { romaji = entry.Name },
            resourcesV2 = new[] { new { id = entry.Id, site = "ANIDB", externalId = entry.AniDbId } },
        });
        var data = new Dictionary<string, object>
        {
            ["s0"] = new { slug = "franchise", anime = new { nodes } },
        };
        return JsonSerializer.Serialize(new { data });
    }

    [Fact]
    public async Task FailedDownloadKeepsTheExistingThemes()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.NotFound);
        using var _d = downloader;
        var series = CreateSeries();
        Directory.CreateDirectory(MusicFolder);
        await File.WriteAllTextAsync(Path.Combine(MusicFolder, "Show-OP1__40.mp3"), "old");

        // The API now names the theme differently, so the old file is obsolete -- but its replacement fails.
        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1-NCBD1080", "Show-OP1-NCBD1080")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: true, FetchType.All, FetchType.None), CancellationToken.None);

        Assert.Equal(["Show-OP1__40.mp3"], Names(MusicFolder));
    }

    [Fact]
    public async Task SuccessfulDownloadReplacesObsoleteThemesButNotForeignFiles()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();
        Directory.CreateDirectory(MusicFolder);
        await File.WriteAllTextAsync(Path.Combine(MusicFolder, "Show-OP1__40.mp3"), "old");
        await File.WriteAllTextAsync(Path.Combine(MusicFolder, "my-own.mp3"), "user's");

        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1-NCBD1080", "Show-OP1-NCBD1080")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: true, FetchType.All, FetchType.None), CancellationToken.None);

        Assert.Equal(["Show-OP1-NCBD1080__40.mp3", "my-own.mp3"], Names(MusicFolder));
    }

    [Fact]
    public async Task MissingAniBridgeMappingsKeepExistingThemesDuringForceSync()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        Assert.False(downloader.HasAniBridgePlacements);

        var series = CreateSeries();
        Directory.CreateDirectory(MusicFolder);
        Directory.CreateDirectory(VideoFolder);
        await File.WriteAllTextAsync(Path.Combine(MusicFolder, "Related-OP1__40.mp3"), "old");
        await File.WriteAllTextAsync(Path.Combine(VideoFolder, "Related-OP1__40.webm"), "old");

        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")));
        await downloader.HandleAsync(
            series,
            [anime],
            Config(forceSync: true, FetchType.None, FetchType.None),
            CancellationToken.None,
            canCleanObsoleteThemes: downloader.HasAniBridgePlacements);

        Assert.Equal(["Related-OP1__40.mp3"], Names(MusicFolder));
        Assert.Equal(["Related-OP1__40.webm"], Names(VideoFolder));
    }

    [Fact]
    public async Task MainShowMatchDoesNotRequireTheMainSeasonToBePresentInTheLibrary()
    {
        var mainResponse = AnimeLookupResponse((1, 11370, "Re:Zero", "TV", "franchise"));
        var membersResponse = SeriesMembersResponse(
            (2, 14792, "Re:Zero season 2", "TV"),
            (3, 15593, "Re:Zero season 2 part 2", "TV"),
            (4, 17947, "Re:Zero season 3", "TV"),
            (5, 19242, "Re:Zero season 4", "TV"));
        var relatedResponse = AnimeLookupResponse(
            (2, 14792, "Re:Zero season 2", "TV", "rezero"),
            (3, 15593, "Re:Zero season 2 part 2", "TV", "rezero"),
            (4, 17947, "Re:Zero season 3", "TV", "rezero"),
            (5, 19242, "Re:Zero season 4", "TV", "rezero"));
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK, mainResponse, membersResponse, relatedResponse);
        using var _d = downloader;
        var series = CreateSeries(11370);
        await WriteAniBridgeMappings("""
            {
              "$meta": { "schema_version": "3.0.3" },
              "anidb:11370:R": { "tvdb_show:305089:s1": { "1-25": "1-25" } },
              "anidb:14792:R": { "tvdb_show:305089:s2": { "1-13": "1-13" } },
              "anidb:15593:R": { "tvdb_show:305089:s2": { "14-25": "1-12" } },
              "anidb:17947:R": { "tvdb_show:305089:s3": { "1-16": "1-16" } },
              "anidb:19242:R": { "tvdb_show:305089:s4": { "1-19": "1-19" } }
            }
            """);

        var resolved = await ResolveSingle(
            downloader,
            series,
            RelatedAnimeMode.LaterSeasons,
            new HashSet<int> { 11370 },
            new Dictionary<Guid, IReadOnlySet<string>> { [series.Id] = new HashSet<string> { "305089" } });

        Assert.True(resolved.CanCleanObsoleteThemes);
        Assert.Equal([11370, 14792, 15593, 17947, 19242], resolved.Anime.Select(anime => anime.AniDbId!.Value));
    }

    [Fact]
    public async Task VerifiedMainWithoutRelatedSeriesSlugsAllowsObsoleteThemeCleanup()
    {
        const string apiResponse = """{"data":{"filterAnimeByExternalSite":[{"id":1,"slug":"show","year":2020,"format":"TV","title":{"romaji":"Show"},"resourcesV2":[{"id":1,"site":"ANIDB","externalId":10}],"series":{"nodes":[]},"themes":[]}]}}""";
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK, apiResponse);
        using var _d = downloader;
        var series = CreateSeries(10);
        await WriteAniBridgeMappings("""
            {
              "$meta": { "schema_version": "3.0.3" },
              "anidb:10:R": { "tvdb_show:12345:s1": { "1-12": "1-12" } }
            }
            """);

        var resolved = await ResolveSingle(
            downloader,
            series,
            RelatedAnimeMode.LaterSeasons,
            new HashSet<int> { 10 },
            new Dictionary<Guid, IReadOnlySet<string>> { [series.Id] = new HashSet<string> { "12345" } });

        Assert.True(resolved.CanCleanObsoleteThemes);
    }

    [Theory]
    [InlineData("TV", RelatedAnimeMode.LaterSeasons, false, false)]
    [InlineData("MOVIE", RelatedAnimeMode.LaterSeasons, false, true)]
    [InlineData("MOVIE", RelatedAnimeMode.LaterSeasonsAndSpecials, false, false)]
    [InlineData("TV", RelatedAnimeMode.LaterSeasons, true, true)]
    public async Task UnmappedRelatedCandidatesOnlyBlockCleanupWhenRelevantAndNotInTheLibrary(
        string format,
        RelatedAnimeMode mode,
        bool alreadyInLibrary,
        bool canClean)
    {
        var (downloader, _) = CreateDownloader(
            HttpStatusCode.OK,
            AnimeLookupResponse((1, 10, "Show", "TV", "franchise")),
            SeriesMembersResponse((2, 20, "Unmapped candidate", format)));
        using var _d = downloader;
        var series = CreateSeries(10);
        await WriteAniBridgeMappings("""
            {
              "$meta": { "schema_version": "3.0.3" },
              "anidb:10:R": { "tvdb_show:12345:s1": { "1-12": "1-12" } }
            }
            """);

        var libraryIds = alreadyInLibrary ? new HashSet<int> { 10, 20 } : new HashSet<int> { 10 };
        var resolved = await ResolveSingle(
            downloader,
            series,
            mode,
            libraryIds,
            new Dictionary<Guid, IReadOnlySet<string>> { [series.Id] = new HashSet<string> { "12345" } });

        Assert.Equal(canClean, resolved.CanCleanObsoleteThemes);
    }

    [Theory]
    [InlineData(2, "AobutaSantaClaus-ED1", "AobutaSantaClaus-S2-ED1__40.webm")]
    [InlineData(2, "AobutaSantaClaus-S2-ED1", "AobutaSantaClaus-S2-ED1__40.webm")]
    [InlineData(1, "AobutaSantaClaus-ED1", "AobutaSantaClaus-ED1__40.webm")]
    public async Task RelatedRegularSeasonIsAddedToThemeFilenameWhenMissing(int seasonNumber, string videoName, string expectedName)
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        await WriteAniBridgeMappings($$"""
            {
              "$meta": { "schema_version": "3.0.3" },
              "anidb:20:R": { "tvdb_show:305089:s{{seasonNumber}}": { "1-12": "1-12" } }
            }
            """);

        var theme = Theme(1, ThemeType.ED, Entry(11, 1, videoName, "AobutaSantaClaus-ED1"));
        var entry = Assert.Single(theme.Entries);
        var video = Assert.Single(entry.Videos);
        var flattenedTheme = new FlattenedTheme(20, theme, entry, video, video.Audio);
        var extractLinks = typeof(AnimeThemesDownloader).GetMethod("ExtractLinks", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var links = (IEnumerable<(string Url, string Filepath)>)extractLinks.Invoke(
            downloader,
            [MediaType.Video, new[] { flattenedTheme }, new MediaTypeConfiguration { Volume = 0.4 }])!;

        Assert.Equal(Path.Combine("backdrops", expectedName), Assert.Single(links).Filepath);
    }

    [Fact]
    public async Task BlockedCleanupStillRemovesOnlyVolumeVariantsAfterTheTargetFileExists()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();
        Directory.CreateDirectory(VideoFolder);
        await File.WriteAllTextAsync(Path.Combine(VideoFolder, "Show-OP1__40.webm"), "current");
        await File.WriteAllTextAsync(Path.Combine(VideoFolder, "Show-OP1__100.webm"), "old volume");
        await File.WriteAllTextAsync(Path.Combine(VideoFolder, "Show-ED1__100.webm"), "other plugin theme");
        await File.WriteAllTextAsync(Path.Combine(VideoFolder, "manual.webm"), "user file");

        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")));
        await downloader.HandleAsync(
            series,
            [anime],
            Config(forceSync: true, FetchType.None, FetchType.All),
            CancellationToken.None,
            canCleanObsoleteThemes: false);

        Assert.Equal(["Show-ED1__100.webm", "Show-OP1__40.webm", "manual.webm"], Names(VideoFolder));
    }

    [Fact]
    public async Task BlockedCleanupKeepsVolumeVariantsWhenTheTargetDownloadFails()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.NotFound);
        using var _d = downloader;
        var series = CreateSeries();
        Directory.CreateDirectory(VideoFolder);
        await File.WriteAllTextAsync(Path.Combine(VideoFolder, "Show-OP1__100.webm"), "old volume");

        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")));
        await downloader.HandleAsync(
            series,
            [anime],
            Config(forceSync: true, FetchType.None, FetchType.All),
            CancellationToken.None,
            canCleanObsoleteThemes: false);

        Assert.Equal(["Show-OP1__100.webm"], Names(VideoFolder));
    }

    [Fact]
    public async Task WithoutAllVersionsOnlyTheFirstVersionOfEachThemeIsDownloaded()
    {
        var (downloader, requests) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();

        var anime = OneAnime(
            Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1"), Entry(12, 2, "Show-OP1v2", "Show-OP1")),
            Theme(2, ThemeType.ED, Entry(21, 1, "Show-ED1", "Show-ED1")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: false, FetchType.All, FetchType.All), CancellationToken.None);

        Assert.Equal(["Show-ED1__40.webm", "Show-OP1__40.webm"], Names(VideoFolder));
        Assert.Equal(["Show-ED1__40.mp3", "Show-OP1__40.mp3"], Names(MusicFolder));
    }

    [Fact]
    public void ExtractedThemeFilenamesIncludeOverlapAndSpoilerMetadata()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var theme = Theme(
            1,
            ThemeType.OP,
            Entry(11, 1, "Show-OP1", "Show-OP1", overlap: OverlapType.Transition, spoiler: true),
            Entry(12, 2, "Show-OP1v2", "Show-OP1", overlap: OverlapType.Over));
        var flattenedThemes = theme.Entries.Select(entry =>
        {
            var video = Assert.Single(entry.Videos);
            return new FlattenedTheme(1, theme, entry, video, video.Audio);
        }).ToArray();
        var extractLinks = typeof(AnimeThemesDownloader).GetMethod("ExtractLinks", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var audioLinks = (IEnumerable<(string Url, string Filepath)>)extractLinks.Invoke(
            downloader,
            [MediaType.Audio, flattenedThemes, new MediaTypeConfiguration { Volume = 0.4 }])!;
        var videoLinks = (IEnumerable<(string Url, string Filepath)>)extractLinks.Invoke(
            downloader,
            [MediaType.Video, flattenedThemes, new MediaTypeConfiguration { Volume = 0.4 }])!;

        Assert.Equal(Path.Combine("theme-music", "Show-OP1-TRANS-SPOILER__40.mp3"), Assert.Single(audioLinks).Filepath);
        Assert.Equal(
            [
                Path.Combine("backdrops", "Show-OP1-TRANS-SPOILER__40.webm"),
                Path.Combine("backdrops", "Show-OP1v2-OVER__40.webm"),
            ],
            videoLinks.Select(it => it.Filepath));
    }

    [Fact]
    public async Task AllVersionsDownloadsEveryVideoAndASharedAudioTrackOnce()
    {
        var (downloader, requests) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();

        var anime = OneAnime(
            Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1"), Entry(12, 2, "Show-OP1v2", "Show-OP1")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: true, FetchType.All, FetchType.All, allVersions: true), CancellationToken.None);

        Assert.Equal(["Show-OP1__40.webm", "Show-OP1v2__40.webm"], Names(VideoFolder));
        Assert.Equal(["Show-OP1__40.mp3"], Names(MusicFolder));
        Assert.Single(requests, r => r.EndsWith(".ogg", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SingleFetchPrefersTheFirstVersion()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();

        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(12, 2, "Show-OP1v2", "Show-OP1v2"), Entry(11, 1, "Show-OP1", "Show-OP1")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: false, FetchType.None, FetchType.Single, allVersions: true), CancellationToken.None);

        Assert.Equal(["Show-OP1__40.webm"], Names(VideoFolder));
    }

    [Fact]
    public async Task SingleKeepsTheSeriesOwnThemeOverABetterRatedLaterSeason()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries(aniDbId: 10);

        var own = AnimeWith(1, 10, Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1", VideoSource.WEB)));
        var season2 = AnimeWith(2, 20, Theme(2, ThemeType.OP, Entry(21, 1, "ShowS2-OP1", "ShowS2-OP1")));
        await downloader.HandleAsync(series, [own, season2], Config(forceSync: false, FetchType.Single, FetchType.None), CancellationToken.None);

        Assert.Equal(["Show-OP1__40.mp3"], Names(MusicFolder));
    }

    [Fact]
    public async Task SingleFallsBackToALaterSeasonWhenTheSeriesOwnThemesAreFilteredOut()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries(aniDbId: 10);

        var config = Config(forceSync: false, FetchType.Single, FetchType.None);
        config.AudioSettings.IgnoreOPs = true;
        var own = AnimeWith(1, 10, Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")));
        var season2 = AnimeWith(2, 20, Theme(2, ThemeType.ED, Entry(21, 1, "ShowS2-ED1", "ShowS2-ED1")));
        await downloader.HandleAsync(series, [own, season2], config, CancellationToken.None);

        Assert.Equal(["ShowS2-ED1__40.mp3"], Names(MusicFolder));
    }

    [Fact]
    public async Task VersionsOnlyBreakTiesInsideATheme()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();

        // Only a v2 of the OP passes the filters; it must still come before the ED, as AnimeThemes lists it.
        var anime = OneAnime(
            Theme(1, ThemeType.OP, Entry(12, 2, "Show-OP1v2", "Show-OP1v2")),
            Theme(2, ThemeType.ED, Entry(21, 1, "Show-ED1", "Show-ED1")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: false, FetchType.None, FetchType.Single), CancellationToken.None);

        Assert.Equal(["Show-OP1v2__40.webm"], Names(VideoFolder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransitionsFillInOnlyWhenAskedAndNothingElseIsLeft(bool fallback)
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();

        var config = Config(forceSync: true, FetchType.All, FetchType.None);
        config.AudioSettings.IgnoreOverlapping = true;
        config.AudioSettings.TransitionsAsFallback = fallback;
        var anime = OneAnime(
            Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1", overlap: OverlapType.Transition)),
            Theme(2, ThemeType.ED, Entry(21, 1, "Show-ED1", "Show-ED1", overlap: OverlapType.Over)));
        await downloader.HandleAsync(series, [anime], config, CancellationToken.None);

        Assert.Equal(fallback ? ["Show-OP1-TRANS__40.mp3"] : [], Names(MusicFolder));
    }

    [Fact]
    public async Task TransitionsDoNotFillInWhenAThemeWithoutOverlapIsThere()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();

        var config = Config(forceSync: true, FetchType.All, FetchType.None);
        config.AudioSettings.IgnoreOverlapping = true;
        config.AudioSettings.TransitionsAsFallback = true;
        var anime = OneAnime(
            Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")),
            Theme(2, ThemeType.ED, Entry(21, 1, "Show-ED1", "Show-ED1", overlap: OverlapType.Transition)));
        await downloader.HandleAsync(series, [anime], config, CancellationToken.None);

        Assert.Equal(["Show-OP1__40.mp3"], Names(MusicFolder));
    }

    [Fact]
    public async Task ASeasonGetsItsThemesInItsOwnFolderAndLosesThemWhenTheOptionIsOff()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var seasonFolder = Path.Combine(SeriesFolder, "Season 02");
        Directory.CreateDirectory(seasonFolder);
        var season = new Season { Id = Guid.NewGuid(), Name = "Season 2", Path = seasonFolder, IndexNumber = 2 };
        _library[season.Id] = season;

        var anime = AnimeWith(2, 20, Theme(2, ThemeType.OP, Entry(21, 1, "ShowS2-OP1", "ShowS2-OP1")));
        await downloader.HandleAsync(season, [anime], Config(forceSync: true, FetchType.All, FetchType.All), CancellationToken.None);

        Assert.Equal(["ShowS2-OP1__40.mp3"], Names(Path.Combine(seasonFolder, "theme-music")));
        Assert.Equal(["ShowS2-OP1__40.webm"], Names(Path.Combine(seasonFolder, "backdrops")));
        Assert.Empty(Names(MusicFolder));

        await File.WriteAllTextAsync(Path.Combine(seasonFolder, "theme-music", "my-own.mp3"), "user's");
        Assert.True(await downloader.RemoveManagedThemes(season, CancellationToken.None));

        Assert.Equal(["my-own.mp3"], Names(Path.Combine(seasonFolder, "theme-music")));
        Assert.Empty(Names(Path.Combine(seasonFolder, "backdrops")));
    }

    [Fact]
    public async Task ThemeFoldersAndFilesTakeThePermissionsOfTheItemFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();
        File.SetUnixFileMode(SeriesFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);

        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: false, FetchType.All, FetchType.None), CancellationToken.None);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute,
            File.GetUnixFileMode(MusicFolder));
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite,
            File.GetUnixFileMode(Path.Combine(MusicFolder, "Show-OP1__40.mp3")));

        // A file of an older version, with the umask's 644, is aligned on the next run.
        var file = Path.Combine(MusicFolder, "Show-OP1__40.mp3");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        await downloader.HandleAsync(series, [anime], Config(forceSync: false, FetchType.All, FetchType.None), CancellationToken.None);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite, File.GetUnixFileMode(file));
    }

    [Fact]
    public async Task ThemesAreRegisteredOnTheItemAsTheLibraryHasItNowNotOnTheCopyLoadedAtTheStart()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();

        // Another refresh replaced the item while the run was downloading.
        var current = new Series { Id = series.Id, Name = "Show", Path = SeriesFolder, Overview = "new overview" };
        _library[series.Id] = current;

        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: false, FetchType.All, FetchType.None), CancellationToken.None);

        Assert.Same(current, Assert.Single(_refreshed));
    }

    [Fact]
    public async Task AnItemGoneFromTheLibraryIsNotRefreshed()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();
        _library.Remove(series.Id);

        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")));
        await downloader.HandleAsync(series, [anime], Config(forceSync: false, FetchType.All, FetchType.None), CancellationToken.None);

        Assert.Empty(_refreshed);
        Assert.Equal(["Show-OP1__40.mp3"], Names(MusicFolder));
    }

    [Fact]
    public async Task NothingIsRefreshedWhenNothingChanged()
    {
        var (downloader, _) = CreateDownloader(HttpStatusCode.OK);
        using var _d = downloader;
        var series = CreateSeries();
        var anime = OneAnime(Theme(1, ThemeType.OP, Entry(11, 1, "Show-OP1", "Show-OP1")));
        var config = Config(forceSync: false, FetchType.All, FetchType.None);

        await downloader.HandleAsync(series, [anime], config, CancellationToken.None);
        await downloader.HandleAsync(series, [anime], config, CancellationToken.None);

        Assert.Single(_refreshed);
    }

    public class EncoderProxy : DispatchProxy
    {
        public string EncoderPath { get; set; } = string.Empty;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => targetMethod?.Name == "get_EncoderPath" ? EncoderPath : throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class MediaFactory(List<string> requests, HttpStatusCode status, string[] apiResponseBodies) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
            => new(new Handler(requests, status, name == "AnimeThemes" ? GetNextApiResponseBody : null))
            {
                BaseAddress = new Uri("https://example.test"),
            };

        private int _apiResponseIndex;

        private string? GetNextApiResponseBody()
        {
            lock (apiResponseBodies)
            {
                if (_apiResponseIndex >= apiResponseBodies.Length)
                {
                    return null;
                }

                return apiResponseBodies[_apiResponseIndex++];
            }
        }

        private sealed class Handler(
            List<string> requests,
            HttpStatusCode status,
            Func<string?>? getApiResponseBody) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                lock (requests)
                {
                    requests.Add(request.RequestUri!.ToString());
                }

                var apiResponseBody = getApiResponseBody?.Invoke();
                if (apiResponseBody is not null)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(apiResponseBody) });
                }

                return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent([1, 2, 3]) });
            }
        }
    }
}
