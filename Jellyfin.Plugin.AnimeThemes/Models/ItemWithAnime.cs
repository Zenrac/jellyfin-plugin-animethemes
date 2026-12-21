using System.Collections.ObjectModel;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.AnimeThemes.Models;

/// <summary>
/// BaseItem and the corresponding anime object.
/// </summary>
/// <param name="Item">BaseItem object.</param>
/// <param name="Anime">Anime object.</param>
/// <param name="CanCleanObsoleteThemes">Whether obsolete themes can be safely removed for this item.</param>
public sealed record ItemWithAnime(BaseItem Item, ReadOnlyCollection<Anime> Anime, bool CanCleanObsoleteThemes = true);
