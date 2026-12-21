using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeThemes;

internal sealed class AniBridgeSeriesMappings
{
    private const string _schemaMajorVersion = "3";
    private static readonly IReadOnlyDictionary<int, AniBridgeAnimePlacement> _empty = new Dictionary<int, AniBridgeAnimePlacement>();
    private static readonly IReadOnlyDictionary<int, IReadOnlySet<TvdbSeasonIdentity>> _emptyMalPlacements = new Dictionary<int, IReadOnlySet<TvdbSeasonIdentity>>();
    private static readonly IReadOnlySet<TvdbSeasonIdentity> _emptySeasonSet = new HashSet<TvdbSeasonIdentity>();

    private readonly object _gate = new();
    private readonly ILogger _logger;
    private readonly string _path;

    private IReadOnlyDictionary<int, AniBridgeAnimePlacement> _placements = _empty;
    private IReadOnlyDictionary<int, IReadOnlySet<TvdbSeasonIdentity>> _malPlacements = _emptyMalPlacements;
    private DateTime _lastWriteTimeUtc = DateTime.MinValue;
    private long _lastLength = -1;
    private bool _hasRead;

    public AniBridgeSeriesMappings(IApplicationPaths applicationPaths, ILogger logger)
        : this(Path.Combine(applicationPaths.CachePath, "anidb", "anibridge-mappings.json"), logger)
    {
    }

    internal AniBridgeSeriesMappings(string path, ILogger logger)
    {
        _path = path;
        _logger = logger;
    }

    public IReadOnlyDictionary<int, AniBridgeAnimePlacement> GetPlacements()
    {
        lock (_gate)
        {
            try
            {
                var file = new FileInfo(_path);
                if (!file.Exists || file.Length == 0)
                {
                    if (!_hasRead || _lastLength != -1)
                    {
                        _logger.LogWarning("AniBridge mappings are unavailable at {Path}; related anime will be skipped", _path);
                    }

                    _placements = _empty;
                    _malPlacements = _emptyMalPlacements;
                    _lastWriteTimeUtc = DateTime.MinValue;
                    _lastLength = -1;
                    _hasRead = true;
                    return _placements;
                }

                if (_hasRead && file.LastWriteTimeUtc == _lastWriteTimeUtc && file.Length == _lastLength)
                {
                    return _placements;
                }

                _lastWriteTimeUtc = file.LastWriteTimeUtc;
                _lastLength = file.Length;
                _hasRead = true;
                _placements = Parse(_path, out var malPlacements);
                _malPlacements = malPlacements;
                return _placements;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning(exception, "Could not read AniBridge mappings at {Path}; related anime will be skipped", _path);
                _placements = _empty;
                _malPlacements = _emptyMalPlacements;
                _hasRead = true;
                return _placements;
            }
        }
    }

    public IReadOnlySet<TvdbSeasonIdentity> GetTvdbSeasonsForMalId(int malId)
    {
        _ = GetPlacements();
        lock (_gate)
        {
            return _malPlacements.GetValueOrDefault(malId) ?? _emptySeasonSet;
        }
    }

    private static IReadOnlyDictionary<int, AniBridgeAnimePlacement> Parse(
        string path,
        out IReadOnlyDictionary<int, IReadOnlySet<TvdbSeasonIdentity>> malPlacementsById)
    {
        var bytes = File.ReadAllBytes(path);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("AniBridge mappings do not begin with an object");
        }

        var placements = new Dictionary<int, MutablePlacement>();
        var malPlacements = new Dictionary<int, HashSet<TvdbSeasonIdentity>>();
        string? schemaVersion = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var descriptor = reader.GetString()!;
            reader.Read();

            if (descriptor == "$meta")
            {
                schemaVersion = ReadSchemaVersion(ref reader);
                continue;
            }

            if (TryReadAniDbId(descriptor, out var aniDbId, out var isRegular))
            {
                ReadTargets(ref reader, aniDbId, null, isRegular, placements, malPlacements);
                continue;
            }

            if (TryReadMalId(descriptor, out var malId))
            {
                ReadTargets(ref reader, null, malId, false, placements, malPlacements);
            }
            else
            {
                reader.Skip();
            }
        }

        if (schemaVersion is null || !schemaVersion.StartsWith(_schemaMajorVersion + ".", StringComparison.Ordinal))
        {
            throw new JsonException($"Unsupported AniBridge schema: {schemaVersion ?? "missing"}");
        }

        malPlacementsById = malPlacements.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlySet<TvdbSeasonIdentity>)pair.Value);

        return placements.ToDictionary(
            pair => pair.Key,
            pair => new AniBridgeAnimePlacement(
                pair.Value.SeriesKey,
                pair.Value.SeasonNumbers.ToHashSet(),
                pair.Value.RegularSeasonNumbers.ToHashSet()));
    }

    private static string? ReadSchemaVersion(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            return null;
        }

        string? version = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            reader.Read();
            if (name == "schema_version" && reader.TokenType == JsonTokenType.String)
            {
                version = reader.GetString();
            }
            else
            {
                reader.Skip();
            }
        }

        return version;
    }

    private static void ReadTargets(
        ref Utf8JsonReader reader,
        int? aniDbId,
        int? malId,
        bool isRegular,
        Dictionary<int, MutablePlacement> placements,
        Dictionary<int, HashSet<TvdbSeasonIdentity>> malPlacements)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var descriptor = reader.GetString()!;
            reader.Read();
            if (!TryReadTvdbSeason(descriptor, out var seriesKey, out var seasonNumber))
            {
                reader.Skip();
                continue;
            }

            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }

            var hasMappedRange = false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var animeRange = reader.GetString();
                reader.Read();
                var seasonRange = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }

                hasMappedRange |= IsRangeList(animeRange) && IsTargetRangeList(seasonRange);
            }

            if (!hasMappedRange)
            {
                continue;
            }

            if (malId is { } mappedMalId)
            {
                if (!malPlacements.TryGetValue(mappedMalId, out var seasons))
                {
                    seasons = [];
                    malPlacements.Add(mappedMalId, seasons);
                }

                seasons.Add(new TvdbSeasonIdentity(seriesKey, seasonNumber));
                continue;
            }

            if (aniDbId is not { } mappedAniDbId)
            {
                continue;
            }

            if (!placements.TryGetValue(mappedAniDbId, out var placement))
            {
                placement = new MutablePlacement(seriesKey);
                placements.Add(mappedAniDbId, placement);
            }
            else if (placement.SeriesKey != seriesKey && isRegular && !placement.HasRegularMapping)
            {
                placement = new MutablePlacement(seriesKey);
                placements[mappedAniDbId] = placement;
            }

            if (placement.SeriesKey == seriesKey)
            {
                placement.SeasonNumbers.Add(seasonNumber);
                if (isRegular)
                {
                    placement.RegularSeasonNumbers.Add(seasonNumber);
                    placement.HasRegularMapping = true;
                }
            }
        }
    }

    private static bool TryReadAniDbId(string descriptor, out int aniDbId, out bool isRegular)
    {
        aniDbId = 0;
        isRegular = false;
        var parts = descriptor.Split(':');
        if (parts.Length != 3
            || parts[0] != "anidb"
            || parts[2] is not ("R" or "S" or "O")
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out aniDbId)
            || aniDbId <= 0)
        {
            return false;
        }

        isRegular = parts[2] == "R";
        return true;
    }

    private static bool TryReadMalId(string descriptor, out int malId)
    {
        malId = 0;
        var parts = descriptor.Split(':');
        return parts.Length == 2
            && parts[0] == "mal"
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out malId)
            && malId > 0;
    }

    private static bool TryReadTvdbSeason(string descriptor, out string seriesKey, out int seasonNumber)
    {
        seriesKey = string.Empty;
        seasonNumber = 0;
        var parts = descriptor.Split(':');
        if (parts.Length != 3
            || parts[0] != "tvdb_show"
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var seriesId)
            || seriesId <= 0
            || parts[2].Length < 2
            || parts[2][0] != 's'
            || !int.TryParse(parts[2].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out seasonNumber))
        {
            return false;
        }

        seriesKey = seriesId.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private static bool IsTargetRangeList(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var ratioSeparator = value.IndexOf('|', StringComparison.Ordinal);
        if (ratioSeparator >= 0)
        {
            var ratioText = value.AsSpan(ratioSeparator + 1);
            if (ratioText.IndexOf('|') >= 0
                || !int.TryParse(ratioText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ratio)
                || ratio == 0)
            {
                return false;
            }

            value = value[..ratioSeparator];
        }

        return IsRangeList(value);
    }

    private static bool IsRangeList(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var parts = value.Split(',');
        var hasOpenEndedRange = false;
        foreach (var part in parts)
        {
            if (!TryReadRange(part, out var hasEnd))
            {
                return false;
            }

            if (hasOpenEndedRange)
            {
                return false;
            }

            hasOpenEndedRange = !hasEnd;
        }

        return true;
    }

    private static bool TryReadRange(string value, out bool hasEnd)
    {
        hasEnd = true;
        var span = value.AsSpan().Trim();
        if (span.IsEmpty || span.IndexOfAny(',', '|') >= 0)
        {
            return false;
        }

        var separator = span.IndexOf('-');
        if (separator < 0)
        {
            return int.TryParse(span, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
        }

        if (!int.TryParse(span[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        var end = span[(separator + 1)..];
        if (end.IsEmpty)
        {
            hasEnd = false;
            return true;
        }

        return int.TryParse(end, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);
    }

    private sealed class MutablePlacement(string seriesKey)
    {
        public string SeriesKey { get; } = seriesKey;

        public HashSet<int> SeasonNumbers { get; } = [];

        public HashSet<int> RegularSeasonNumbers { get; } = [];

        public bool HasRegularMapping { get; set; }
    }
}
