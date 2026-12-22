namespace Jellyfin.Plugin.AnimeThemes.Models;

internal sealed record FlattenedTheme(int? AniDbId, AnimeTheme Theme, AnimeThemeEntry Entry, Video Video, Audio? Audio);
