using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.AnimeThemes.Tests;

public sealed class AniBridgeSeriesMappingsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("anibridge-mappings-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task ReadsAniDbToTvdbShowAndSeasonPlacements()
    {
        var path = Path.Combine(_root, "anibridge-mappings.json");
        await File.WriteAllTextAsync(path, """
            {
              "$meta": { "schema_version": "3.0.3" },
              "anidb:3574:R": {
                "tvdb_show:79682:s1": { "1-26": "1-26" },
                "tmdb_show:123:s1": { "1-26": "1-26" }
              },
              "anidb:3574:S": {
                "tvdb_show:79682:s5": { "1": "1" }
              },
              "anidb:4894:R": {
                "tvdb_show:79682:s2": { "1-24": "1-24" }
              },
              "anidb:15350:R": {
                "tvdb_show:385002:s1": { "1-24": "1-24" }
              },
              "mal:934": {
                "tvdb_show:79682:s2": { "1-24": "1-24" }
              },
              "anidb:9999:R": {
                "tvdb_show:79682:s3": { "1-12": null }
              }
            }
            """);

        var reader = new AniBridgeSeriesMappings(path, NullLogger.Instance);
        var mappings = reader.GetPlacements();

        Assert.Equal("79682", mappings[3574].SeriesKey);
        Assert.Equal(new[] { 1, 5 }, mappings[3574].SeasonNumbers.Order());
        Assert.Equal([1], mappings[3574].RegularSeasonNumbers);
        Assert.Equal("79682", mappings[4894].SeriesKey);
        Assert.Equal([2], mappings[4894].SeasonNumbers);
        Assert.Equal("385002", mappings[15350].SeriesKey);
        Assert.Equal([1], mappings[15350].SeasonNumbers);
        Assert.Equal([new TvdbSeasonIdentity("79682", 2)], reader.GetTvdbSeasonsForMalId(934));
        Assert.DoesNotContain(9999, mappings.Keys);
    }

    [Fact]
    public async Task RejectsUnsupportedSchemaInsteadOfUsingPotentiallyWrongMappings()
    {
        var path = Path.Combine(_root, "anibridge-mappings.json");
        await File.WriteAllTextAsync(path, """
            {
              "$meta": { "schema_version": "4.0.0" },
              "anidb:3574:R": {
                "tvdb_show:79682:s1": { "1-26": "1-26" }
              }
            }
            """);

        var mappings = new AniBridgeSeriesMappings(path, NullLogger.Instance).GetPlacements();

        Assert.Empty(mappings);
    }
}
