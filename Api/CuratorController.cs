using System.Text.Json.Serialization;
using Jellyfin.Plugin.MovieCurator.Curator;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MovieCurator.Api;

/// <summary>Metadata Fetcher on a season: its title, overview and poster, all locked so refreshes keep them.</summary>
public class SeasonMetadataRequest
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("name")] public string? Name { get; set; }

    [JsonPropertyName("overview")] public string? Overview { get; set; }

    /// <summary>Poster URL to download; empty = keep the current one.</summary>
    [JsonPropertyName("imageUrl")] public string? ImageUrl { get; set; }

    [JsonPropertyName("year")] public int? Year { get; set; }

    /// <summary>yyyy-MM-dd, empty = none.</summary>
    [JsonPropertyName("premiereDate")] public string? PremiereDate { get; set; }

    /// <summary>True: remove the current poster ("No image").</summary>
    [JsonPropertyName("removePoster")] public bool RemovePoster { get; set; }

    /// <summary>A new season number (SeasonRenumber): the folder and its episodes are renamed to match.</summary>
    [JsonPropertyName("season")] public int? Season { get; set; }
}

public class FetcherPreviewRequest
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("result")] public RemoteSearchResult Result { get; set; } = new();
}

public class FetcherImage
{
    [JsonPropertyName("type")] public string Type { get; set; } = string.Empty;

    [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;

    [JsonPropertyName("thumb")] public string? Thumb { get; set; }

    [JsonPropertyName("provider")] public string? Provider { get; set; }

    [JsonPropertyName("language")] public string? Language { get; set; }

    [JsonPropertyName("width")] public int? Width { get; set; }

    [JsonPropertyName("height")] public int? Height { get; set; }
}

/// <summary>What the Metadata Fetcher's edit window starts from: the result's full metadata and every image on offer.</summary>
public class FetcherPreview
{
    /// <summary>False: the source couldn't be asked on its own; the fields come from the search result only.</summary>
    [JsonPropertyName("full")] public bool Full { get; set; }

    [JsonPropertyName("edits")] public MetadataEdits Edits { get; set; } = new();

    [JsonPropertyName("images")] public List<FetcherImage> Images { get; set; } = new();
}

public class ApplyRequest : PlanOptions
{
    [JsonPropertyName("itemIds")] public List<string> ItemIds { get; set; } = new();
}

public class LockRequest
{
    [JsonPropertyName("itemIds")] public List<string> ItemIds { get; set; } = new();

    [JsonPropertyName("locked")] public bool Locked { get; set; } = true;
}

public class VerifyRequest
{
    [JsonPropertyName("itemIds")] public List<string> ItemIds { get; set; } = new();

    [JsonPropertyName("verified")] public bool Verified { get; set; } = true;
}

public class NfoRequest
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("lockNfo")] public bool LockNfo { get; set; } = true;
}

public class GroupRequest
{
    [JsonPropertyName("itemIds")] public List<string> ItemIds { get; set; } = new();

    /// <summary>Combine: the folder to keep (optional).</summary>
    [JsonPropertyName("mainItemId")] public string? MainItemId { get; set; }
}

public class FolderRuleRequest
{
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;

    /// <summary>season | show | movies | leave</summary>
    [JsonPropertyName("action")] public string Action { get; set; } = "season";

    [JsonPropertyName("season")] public int? Season { get; set; }

    /// <summary>A video's episode number (set by hand).</summary>
    [JsonPropertyName("episode")] public int? Episode { get; set; }

    /// <summary>"into": the show folder to move it into.</summary>
    [JsonPropertyName("target")] public string? Target { get; set; }

    /// <summary>Its own title (a season folder in a grouped show; kept when a show is grouped).</summary>
    [JsonPropertyName("title")] public string? Title { get; set; }
}

public class SeasonNameRequest
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    /// <summary>Empty = back to the metadata source's title.</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }
}

public class CollectionListItem
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;

    [JsonPropertyName("count")] public int Count { get; set; }
}

public class CollectionImageRequest
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    /// <summary>The show / movie whose poster (and backdrop) the collection gets.</summary>
    [JsonPropertyName("fromItemId")] public string FromItemId { get; set; } = string.Empty;
}

public class CollectionRemoveRequest
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    [JsonPropertyName("itemIds")] public List<string> ItemIds { get; set; } = new();
}

public class CollectionRequest
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    [JsonPropertyName("itemIds")] public List<string> ItemIds { get; set; } = new();
}

public class NameRequest
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    /// <summary>Empty/null resets to the automatic "&lt;Original title&gt; (&lt;Year&gt;)".</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }
}

public class SeasonRequest
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    /// <summary>Season for episodes Jellyfin couldn't place in a season; null resets to automatic.</summary>
    [JsonPropertyName("season")] public int? Season { get; set; }
}

/// <summary>Admin-only API behind the Movie Curator dashboard page.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("MovieCurator")]
[Produces("application/json")]
public class CuratorController : ControllerBase
{
    private readonly ILibraryManager _library;
    private readonly IProviderManager _providers;
    private readonly IFileSystem _fileSystem;
    private readonly ICollectionManager _collections;
    private readonly ILogger<CuratorController> _logger;
    private readonly CuratorService _service;
    private readonly IMediaEncoder _encoder;
    private readonly IMediaSourceManager _mediaSources;

    public CuratorController(ILibraryManager library, ILibraryMonitor monitor, IProviderManager providers, IFileSystem fileSystem, ICollectionManager collections, ILogger<CuratorController> logger,
        IMediaEncoder encoder, IMediaSourceManager mediaSources)
    {
        _encoder = encoder;
        _mediaSources = mediaSources;
        _collections = collections;
        _library = library;
        _providers = providers;
        _fileSystem = fileSystem;
        _logger = logger;
        _service = new CuratorService(library, monitor, logger);
    }

    /// <summary>
    /// Apply picked matches in the background (unlock, remove old NFO, apply, new NFO, lock, verify per item).
    /// Returns at once; poll GET IdentifyJobs/{id}. Avoids reverse-proxy timeouts on slow metadata downloads.
    /// </summary>
    [HttpPost("IdentifyJobs")]
    public ActionResult<IdentifyJob> StartIdentifyJob([FromBody] IdentifyJobRequest request)
    {
        if (request.Items.Count == 0)
        {
            return BadRequest("No items.");
        }

        return IdentifyQueue.Start(request, _service, _library, _providers, _fileSystem, _logger);
    }

    /// <summary>
    /// Metadata Fetcher: the picked result's full metadata (from only its source) and the images the item's enabled image
    /// sources offer for the result's IDs. Nothing is saved; Save sends the edited fields with IdentifyJobs.
    /// </summary>
    [HttpPost("Fetcher/Preview")]
    public async Task<ActionResult<FetcherPreview>> FetcherPreview([FromBody] FetcherPreviewRequest request)
    {
        if (!Guid.TryParse(request.ItemId, out var id) || _library.GetItemById(id) is not { } item || item is not (Movie or Series))
        {
            return NotFound();
        }

        var ct = HttpContext.RequestAborted;
        var r = request.Result;
        BaseItem? f = null;
        try
        {
            f = await IdentifyQueue.FetchFromSource(item, r, _providers, _library, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Curator: {Source} metadata preview failed for {Name}", r.SearchProviderName, r.Name);
        }

        var ids = new Dictionary<string, string>(r.ProviderIds, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in f?.ProviderIds ?? new Dictionary<string, string>())
        {
            ids[kv.Key] = kv.Value;
        }

        var preview = new FetcherPreview
        {
            Full = f != null,
            Edits = new MetadataEdits
            {
                // some sources (AniList) return results without a title: never leave the field empty
                Name = new[] { f?.Name, r.Name, f?.OriginalTitle, item.Name }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                OriginalTitle = f?.OriginalTitle,
                SortName = f?.ForcedSortName,
                Year = f?.ProductionYear ?? r.ProductionYear,
                PremiereDate = (f?.PremiereDate ?? r.PremiereDate)?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                EndDate = f?.EndDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                Overview = f?.Overview ?? r.Overview,
                Tagline = f?.Tagline,
                OfficialRating = f?.OfficialRating,
                CommunityRating = f?.CommunityRating,
                Genres = f?.Genres ?? Array.Empty<string>(),
                Studios = f?.Studios ?? Array.Empty<string>(),
                Tags = f?.Tags ?? Array.Empty<string>(),
                ProviderIds = ids,
            },
        };

        // the result's own poster first (some sources, e.g. AniList, have no image provider of their own)
        if (!string.IsNullOrWhiteSpace(r.ImageUrl))
        {
            preview.Images.Add(new FetcherImage { Type = "Primary", Url = r.ImageUrl, Provider = r.SearchProviderName });
        }

        // the images are asked for a stand-in carrying the result's IDs: the real item still has its old ones until Save
        BaseItem probe = item is Series ? new Series() : new Movie();
        probe.Id = item.Id;
        probe.Name = preview.Edits.Name;
        probe.ProductionYear = preview.Edits.Year;
        probe.Path = item.Path;
        probe.ParentId = item.ParentId;
        probe.PreferredMetadataLanguage = item.GetPreferredMetadataLanguage();
        probe.PreferredMetadataCountryCode = item.GetPreferredMetadataCountryCode();
        probe.ProviderIds = new Dictionary<string, string>(ids);

        var lang = probe.PreferredMetadataLanguage;
        // every image source Jellyfin has for this type, also the ones the library leaves off: more to choose from
        var found = new List<List<RemoteImageInfo>>();
        try
        {
            found.Add((await _providers.GetAvailableRemoteImages(probe, new RemoteImageQuery(null!) { IncludeDisabledProviders = true, IncludeAllLanguages = true }, ct)
                .ConfigureAwait(false)).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Curator: image sources failed for the preview of {Name}", probe.Name);
        }

        if (found.Sum(f => f.Count) == 0)
        {
            // fallback: the library's enabled image sources, asked one by one
            var sources = _providers.GetImageProviders(item, new ImageRefreshOptions(new DirectoryService(_fileSystem)) { ImageRefreshMode = MetadataRefreshMode.FullRefresh })
                .OfType<IRemoteImageProvider>().ToList();
            found.AddRange(await Task.WhenAll(sources.Select(async p =>
            {
                try
                {
                    return (await p.GetImages(probe, ct).ConfigureAwait(false)).ToList();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Curator: {Provider} images failed for the preview of {Name}", p.Name, probe.Name);
                    return new List<RemoteImageInfo>();
                }
            })).ConfigureAwait(false));
        }

        var seen = new HashSet<string>(preview.Images.Select(i => i.Url), StringComparer.OrdinalIgnoreCase);
        var wanted = new[] { ImageType.Primary, ImageType.Backdrop, ImageType.Logo, ImageType.Thumb, ImageType.Banner };
        foreach (var info in found.SelectMany(x => x)
            .Where(i => !string.IsNullOrEmpty(i.Url) && wanted.Contains(i.Type))
            .OrderBy(i => i.ProviderName)
            .OrderBy(i => string.Equals(i.Language, lang, StringComparison.OrdinalIgnoreCase) ? 0 : string.IsNullOrEmpty(i.Language) ? 1 : i.Language == "en" ? 2 : 3)
            .ThenByDescending(i => i.CommunityRating ?? 0))
        {
            if (seen.Add(info.Url) && preview.Images.Count(x => x.Type == info.Type.ToString()) < 40)
            {
                preview.Images.Add(new FetcherImage
                {
                    Type = info.Type.ToString(), Url = info.Url, Thumb = info.ThumbnailUrl, Provider = info.ProviderName,
                    Language = info.Language, Width = info.Width, Height = info.Height,
                });
            }
        }

        return preview;
    }

    /// <summary>Episode thumbnails from the videos (a series or a season); returns at once, poll GET ScreenshotJobs/{id}.</summary>
    [HttpPost("ScreenshotJobs")]
    public ActionResult<ScreenshotJob> StartScreenshotJob([FromBody] ScreenshotJobRequest request) =>
        ScreenshotQueue.Start(request, _library, _providers, _encoder, _mediaSources, _logger) is { } job ? job : NotFound();

    [HttpGet("ScreenshotJobs")]
    public ActionResult<List<ScreenshotJob>> GetRunningScreenshotJobs() => ScreenshotQueue.Running();

    [HttpGet("ScreenshotJobs/{id}")]
    public ActionResult<ScreenshotJob> GetScreenshotJob([FromRoute] string id) =>
        ScreenshotQueue.Get(id) is { } job ? job : NotFound();

    [HttpPost("ScreenshotJobs/{id}/Stop")]
    public ActionResult<ScreenshotJob> StopScreenshotJob([FromRoute] string id) =>
        ScreenshotQueue.Stop(id) is { } job ? job : NotFound();

    [HttpPost("Fetcher/Season")]
    public async Task<ActionResult> SaveSeasonMetadata([FromBody] SeasonMetadataRequest request)
    {
        if (!Guid.TryParse(request.ItemId, out var id) || _library.GetItemById(id) is not Season season)
        {
            return NotFound();
        }

        var error = await ApplySeasonMetadata(season, request, HttpContext.RequestAborted).ConfigureAwait(false);
        return error == null ? NoContent() : Problem(error);
    }

    /// <summary>
    /// A new season number: the folder and its episodes are renamed to match (✏ Rename for that one folder, logged with
    /// undo in History), then the title / poster are put on the season Jellyfin lists for the renamed folder (a new item).
    /// Returns at once; poll GET FolderJobs/{id}.
    /// </summary>
    [HttpPost("Fetcher/SeasonRenumber")]
    public ActionResult<FolderJob> RenumberSeason([FromBody] SeasonMetadataRequest request)
    {
        if (!Guid.TryParse(request.ItemId, out var id) || _library.GetItemById(id) is not Season season || string.IsNullOrEmpty(season.Path))
        {
            return NotFound();
        }

        if (request.Season is not int n || n < 0 || n > 999)
        {
            return BadRequest("Season number must be 0 to 999.");
        }

        if (season.Series is { } show && show.GetRecursiveChildren(c => c is Season s && s.Id != season.Id && s.IndexNumber == n)
                .FirstOrDefault() is { } taken)
        {
            return Conflict($"Season {n} already exists: {taken.Name}");
        }

        var oldPath = season.Path.TrimEnd('/');
        var oldId = season.Id.ToString("N");
        var title = string.IsNullOrWhiteSpace(request.Name) ? season.Name : request.Name.Trim();
        if (!_service.SetFolderRule(oldPath, "season", n, null, null, title))
        {
            return BadRequest("The season folder is not inside a library.");
        }

        var label = $"Renumbering {season.SeriesName} season {season.IndexNumber?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"} → {n}";
        return FolderQueue.Start(label, async report =>
        {
            var opt = new PlanOptions
            {
                Type = "series", Mode = "rename", Rename = true, Episodes = true, Nfo = true, LockNfo = true,
                Paths = new List<string> { oldPath },
            };

            // the show's row(s) with changes for this folder (the show itself, or the main show of a combined group)
            var rows = _service.BuildPlan(opt).Where(p => p.Ops.Count > 0).Select(p => p.ItemId).ToList();
            var result = rows.Count == 0
                ? new ApplyResult { Errors = { "Nothing to rename: the folder already matches. The season number comes from its season.nfo." } }
                : await _service.Apply(rows, opt, CancellationToken.None, report).ConfigureAwait(false);

            report(0, 0, "waiting for Jellyfin to list the renamed season…");
            if (await _service.FindItem(oldId, oldPath, CancellationToken.None).ConfigureAwait(false) is Season moved)
            {
                if (await ApplySeasonMetadata(moved, request, CancellationToken.None).ConfigureAwait(false) is { } err)
                {
                    result.Errors.Add(err);
                }
            }
            else
            {
                result.Errors.Add("Renamed, but Jellyfin hasn't listed the new folder yet: set the title / poster again after the library scan.");
            }

            return result;
        }, _logger);
    }

    /// <summary>A season's title, year, date, overview and poster, then locked (episodes still refresh). Null = ok, else why not.</summary>
    private async Task<string?> ApplySeasonMetadata(Season season, SeasonMetadataRequest request, CancellationToken ct)
    {
        var locked = season.LockedFields.ToList();
        void Lock(MetadataField f)
        {
            if (!locked.Contains(f))
            {
                locked.Add(f);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            season.Name = request.Name.Trim();
            Lock(MetadataField.Name);
        }

        season.Overview = string.IsNullOrWhiteSpace(request.Overview) ? null : request.Overview.Trim();
        Lock(MetadataField.Overview);
        season.ProductionYear = request.Year;
        season.PremiereDate = DateTime.TryParse(request.PremiereDate, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var aired) ? aired : null;
        season.IsLocked = true; // the whole season (year / date / poster too); its episodes still refresh
        season.LockedFields = locked.ToArray();
        await season.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);

        string? error = null;
        try
        {
            if (request.RemovePoster && season.HasImage(ImageType.Primary))
            {
                await season.DeleteImageAsync(ImageType.Primary, 0).ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(request.ImageUrl))
            {
                await _providers.SaveImage(season, request.ImageUrl, ImageType.Primary, null, ct).ConfigureAwait(false);
                await season.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Curator: could not change the poster of season {Name}", season.Name);
            error = "Title saved, but the poster could not be changed: " + ex.Message;
        }

        _logger.LogInformation("Curator: season {Id} set to {Name}{Poster}", season.Id, season.Name,
            request.RemovePoster ? " (poster removed)" : string.IsNullOrWhiteSpace(request.ImageUrl) ? string.Empty : " (new poster)");
        return error;
    }

    /// <summary>Stop a job: force=false finishes the current item and skips the rest; force=true aborts now and rolls back the current item.</summary>
    [HttpPost("IdentifyJobs/{id}/Stop")]
    public ActionResult<IdentifyJob> StopIdentifyJob([FromRoute] string id, [FromQuery] bool force = false) =>
        IdentifyQueue.Stop(id, force) is { } job ? job : NotFound();

    // ------------------------------------------------------------------ background jobs (survive closing the page)
    /// <summary>All curator jobs: running ones and those finished in the last few hours.</summary>
    [HttpGet("Jobs")]
    public ActionResult<List<JobSummary>> Jobs() => JobRegistry.Summaries();

    /// <summary>Search metadata sources for many items on the server (batch "Identify selected").</summary>
    [HttpPost("SearchJobs")]
    public ActionResult<SearchJob> StartSearchJob([FromBody] SearchJobRequest request)
        => request.Items.Count == 0 ? BadRequest("No items.") : SearchQueue.Start(request, _providers, _logger);

    [HttpGet("SearchJobs/{id}")]
    public ActionResult<SearchJob> GetSearchJob([FromRoute] string id) => SearchQueue.Get(id) is { } job ? job : NotFound();

    [HttpPost("SearchJobs/{id}/Stop")]
    public ActionResult<SearchJob> StopSearchJob([FromRoute] string id, [FromQuery] bool force = false)
        => SearchQueue.Stop(id, force) is { } job ? job : NotFound();

    /// <summary>Apply folder changes in the background.</summary>
    [HttpPost("FolderJobs/Apply")]
    public ActionResult<FolderJob> StartApplyJob([FromBody] ApplyRequest request)
    {
        var count = request.ItemIds.Count;
        var title = $"{(request.MoveUp ? "Moving up" : request.Mode == "move" ? "Moving folders" : request.Mode == "rename" ? "Renaming files" : "Adjusting folders")} ({count} {(request.IsSeries ? "series" : count == 1 ? "movie" : "movies")})";
        return FolderQueue.Start(title, report => _service.Apply(request.ItemIds, request, CancellationToken.None, report), _logger);
    }

    /// <summary>Undo the last folder change in the background.</summary>
    [HttpPost("FolderJobs/Undo")]
    public ActionResult<FolderJob> StartUndoJob()
        => FolderQueue.Start("Undoing the last folder change", report => _service.UndoLast(CancellationToken.None, report), _logger);

    /// <summary>Rewind to before a history entry, in the background.</summary>
    [HttpPost("FolderJobs/Rewind/{id}")]
    public ActionResult<FolderJob> StartRewindJob([FromRoute] string id)
        => FolderQueue.Start("Rewinding folder changes", report => _service.Rewind(id, CancellationToken.None, report), _logger);

    [HttpGet("FolderJobs/{id}")]
    public ActionResult<FolderJob> GetFolderJob([FromRoute] string id) => FolderQueue.Get(id) is { } job ? job : NotFound();

    /// <summary>Progress of an identify job.</summary>
    [HttpGet("IdentifyJobs/{id}")]
    public ActionResult<IdentifyJob> GetIdentifyJob([FromRoute] string id) =>
        IdentifyQueue.Get(id) is { } job ? job : NotFound();

    /// <summary>Preview: what would change for every movie (type=movies) or series (type=series). Nothing is touched.</summary>
    [HttpGet("Plan")]
    public ActionResult<List<ItemPlan>> GetPlan(
        [FromQuery] string type = "movies",
        [FromQuery] bool rename = true,
        [FromQuery] bool episodes = false,
        [FromQuery] bool nfo = true,
        [FromQuery] bool lockNfo = true,
        [FromQuery] bool flatten = true,
        [FromQuery] string? ids = null)
        => _service.BuildPlan(new PlanOptions { Type = type, Rename = rename, Episodes = episodes, Nfo = nfo, LockNfo = lockNfo, Flatten = flatten, Ids = ids });

    /// <summary>Apply the plan for the selected movies, then start a library scan.</summary>
    [HttpPost("Apply")]
    public async Task<ActionResult<ApplyResult>> Apply([FromBody] ApplyRequest request)
        => await _service.Apply(request.ItemIds, request, HttpContext.RequestAborted).ConfigureAwait(false);

    /// <summary>Reverse the most recent Apply.</summary>
    [HttpPost("Undo")]
    public async Task<ActionResult<ApplyResult>> Undo()
        => await _service.UndoLast(HttpContext.RequestAborted).ConfigureAwait(false);

    /// <summary>Folder-change history, newest first.</summary>
    [HttpGet("History")]
    public ActionResult<List<HistoryEntry>> History() => _service.History();

    /// <summary>Forget the whole folder change history (nothing can be undone afterwards; files stay as they are).</summary>
    [HttpPost("History/Clear")]
    public ActionResult<int> ClearHistory() => _service.ClearHistory();

    /// <summary>Rewind to just before a history entry: undo it and every applied change after it.</summary>
    [HttpPost("History/{id}/Rewind")]
    public async Task<ActionResult<ApplyResult>> Rewind([FromRoute] string id)
        => await _service.Rewind(id, HttpContext.RequestAborted).ConfigureAwait(false);

    /// <summary>Lock or unlock movies/series (a series includes its seasons and episodes) so library refreshes / "Refresh all metadata" leave them alone.</summary>
    [HttpPost("Lock")]
    public async Task<ActionResult<int>> Lock([FromBody] LockRequest request, CancellationToken cancellationToken)
        => await _service.SetLocked(request.ItemIds, request.Locked, cancellationToken).ConfigureAwait(false);

    /// <summary>Remove an item's NFO (before re-identifying, so the old IDs in it can't override the new match).</summary>
    [HttpPost("RemoveNfo")]
    public ActionResult<int> RemoveNfo([FromBody] NfoRequest request)
        => Guid.TryParse(request.ItemId, out var id) && _library.GetItemById(id) is { } item ? _service.RemoveNfo(item) : NotFound();

    /// <summary>Write a fresh NFO from the item's current metadata (after re-identifying).</summary>
    [HttpPost("WriteNfo")]
    public ActionResult<string> WriteNfo([FromBody] NfoRequest request)
        => Guid.TryParse(request.ItemId, out var id) && _library.GetItemById(id) is { } item ? _service.WriteNfo(item, request.LockNfo) : NotFound();

    /// <summary>
    /// Group shows (e.g. the seasons of one franchise in the flat layout) or movies into a Jellyfin collection.
    /// An existing collection with that name is reused. Returns the collection's id.
    /// </summary>
    /// <summary>Give a collection the poster (and backdrop) of one of its shows / movies.</summary>
    /// <summary>Every collection in Jellyfin (movies and shows alike): name and how many items it holds.</summary>
    [HttpGet("Collections")]
    public ActionResult<List<CollectionListItem>> ListCollections()
        => _library.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.BoxSet }, Recursive = true })
            .OfType<BoxSet>()
            .Select(b => new CollectionListItem { Name = b.Name ?? string.Empty, Id = b.Id.ToString("N"), Count = b.GetLinkedChildren().Count() })
            .Where(c => c.Name.Length > 0)
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    [HttpPost("Collections/Image")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> SetCollectionImage([FromBody] CollectionImageRequest request)
    {
        var box = _library.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.BoxSet }, Recursive = true })
            .OfType<BoxSet>()
            .FirstOrDefault(b => string.Equals(b.Name, request.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (box == null || !Guid.TryParse(request.FromItemId, out var fromId) || _library.GetItemById(fromId) is not { } from)
        {
            return NotFound();
        }

        var copied = 0;
        foreach (var type in new[] { MediaBrowser.Model.Entities.ImageType.Primary, MediaBrowser.Model.Entities.ImageType.Backdrop })
        {
            var image = from.GetImageInfo(type, 0);
            if (image == null || !image.IsLocalFile || !System.IO.File.Exists(image.Path))
            {
                continue;
            }

            var ext = System.IO.Path.GetExtension(image.Path).ToLowerInvariant();
            var mime = ext is ".png" ? "image/png" : ext is ".webp" ? "image/webp" : "image/jpeg";
            await using var stream = System.IO.File.OpenRead(image.Path);
            await _providers.SaveImage(box, stream, mime, type, null, HttpContext.RequestAborted).ConfigureAwait(false);
            copied++;
        }

        if (copied == 0)
        {
            return BadRequest("That item has no local poster to copy (refresh its images first).");
        }

        await box.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, HttpContext.RequestAborted).ConfigureAwait(false);
        _logger.LogInformation("Curator: collection {Name} got the images of {From}", box.Name, from.Name);
        return NoContent();
    }

    [HttpPost("Collections/Remove")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> RemoveFromCollection([FromBody] CollectionRemoveRequest request)
    {
        var ids = request.ItemIds.Select(i => Guid.TryParse(i, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
        var box = _library.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.BoxSet }, Recursive = true })
            .OfType<BoxSet>()
            .FirstOrDefault(b => string.Equals(b.Name, request.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (box == null || ids.Count == 0)
        {
            return NotFound();
        }

        await _collections.RemoveFromCollectionAsync(box.Id, ids).ConfigureAwait(false);
        _logger.LogInformation("Curator: removed {Count} item(s) from collection {Name}", ids.Count, box.Name);
        if (_library.GetItemById(box.Id) is BoxSet left && !left.GetLinkedChildren().Any())
        {
            // nothing left in it: the collection goes too
            _library.DeleteItem(left, new DeleteOptions { DeleteFileLocation = true });
            _logger.LogInformation("Curator: deleted the now empty collection {Name}", box.Name);
        }

        return NoContent();
    }

    [HttpPost("Collections")]
    public async Task<ActionResult<string>> AddToCollection([FromBody] CollectionRequest request)
    {
        var name = request.Name.Trim();
        var ids = request.ItemIds.Select(i => Guid.TryParse(i, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
        if (name.Length == 0 || ids.Count == 0)
        {
            return BadRequest("A name and at least one item are needed.");
        }

        var existing = _library.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.BoxSet }, Recursive = true })
            .OfType<BoxSet>()
            .FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            await _collections.AddToCollectionAsync(existing.Id, ids).ConfigureAwait(false);
            _logger.LogInformation("Curator: added {Count} item(s) to collection {Name}", ids.Count, name);
            return existing.Id.ToString("N");
        }

        var box = await _collections.CreateCollectionAsync(new CollectionCreationOptions
        {
            Name = name,
            ItemIdList = ids.Select(g => g.ToString("N")).ToArray(),
            IsLocked = false,
        }).ConfigureAwait(false);
        _logger.LogInformation("Curator: created collection {Name} with {Count} item(s)", name, ids.Count);
        return box.Id.ToString("N");
    }

    /// <summary>Library scan state: changes waiting for a scan, scan running.</summary>
    [HttpGet("Scan")]
    public ActionResult<ScanStatus> GetScan() => CuratorService.GetScanStatus();

    /// <summary>Tell Jellyfin about the waiting folder changes; with full=true, scan all libraries.</summary>
    [HttpPost("Scan")]
    public ActionResult<ScanStatus> StartScan([FromQuery] bool full = false)
    {
        _service.StartScan(full);
        return CuratorService.GetScanStatus();
    }

    /// <summary>Set a season's title (locked), or clear it to get the metadata source's title back.</summary>
    [HttpPost("SeasonName")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> SetSeasonName([FromBody] SeasonNameRequest request)
        => await _service.SetSeasonName(request.ItemId, request.Name, HttpContext.RequestAborted).ConfigureAwait(false) ? NoContent() : NotFound();

    /// <summary>Set what happens to a subfolder (season number / separate show) or a loose video (Movies library).</summary>
    [HttpPost("FolderRule")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult SetFolderRule([FromBody] FolderRuleRequest request)
        => _service.SetFolderRule(request.Path, request.Action, request.Season, request.Episode, request.Target, request.Title)
            ? NoContent() : BadRequest("Path is not inside a library (or the 'group with' target is invalid).");

    /// <summary>A folder's subfolders and videos ("📂 Open" in the folder tree).</summary>
    [HttpGet("Folder")]
    public ActionResult<List<FolderEntry>> ListFolder([FromQuery] string path) => _service.ListFolder(path);

    /// <summary>Combine series folders into one show (as seasons), whatever their IDs.</summary>
    [HttpPost("Group/Combine")]
    public ActionResult<int> CombineSeries([FromBody] GroupRequest request) => _service.CombineSeries(request.ItemIds, request.MainItemId);

    /// <summary>Detach one series folder from its group.</summary>
    [HttpPost("Group/Detach")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult DetachSeries([FromBody] GroupRequest request)
    {
        foreach (var id in request.ItemIds)
        {
            _service.DetachSeries(id);
        }

        return NoContent();
    }

    /// <summary>Back to automatic grouping for these series folders.</summary>
    [HttpPost("Group/Reset")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult ResetSeriesGrouping([FromBody] GroupRequest request)
    {
        _service.ResetSeriesGrouping(request.ItemIds);
        return NoContent();
    }

    /// <summary>Mark the current identification of items as correct ("Looks right"), or unmark it.</summary>
    [HttpPost("Verify")]
    public ActionResult<int> Verify([FromBody] VerifyRequest request) => _service.SetVerified(request.ItemIds, request.Verified);

    /// <summary>Set (or clear) the season used for a series' episodes that have no season in Jellyfin.</summary>
    [HttpPost("Season")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult SetSeason([FromBody] SeasonRequest request)
    {
        if (!Guid.TryParse(request.ItemId, out var id) || _library.GetItemById(id) is not { } item)
        {
            return NotFound();
        }

        _service.SetSeasonOverride(item, request.Season);
        return NoContent();
    }

    // ------------------------------------------------------------------ collections -> shows with seasons
    /// <summary>For every collection holding shows (or one): what it becomes as one show (seasons, specials).</summary>
    [HttpGet("Nest")]
    public ActionResult<List<NestPlan>> NestPlans([FromQuery] string? collection = null)
        => new CollectionNest(_library, _providers, _service, _logger).Plans(collection);

    /// <summary>Find the collection's show on TMDB (or use the id given) and compare its seasons with ours.</summary>
    [HttpPost("Nest/Check")]
    public async Task<ActionResult<NestPlan>> NestCheck([FromBody] NestCheckRequest request)
    {
        try
        {
            return await new CollectionNest(_library, _providers, _service, _logger)
                .Check(request.CollectionId, request.TmdbId, request.Members, request.MainItemId, HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>Record the layout (combine, seasons, special numbers) and identify the show on TMDB. Nothing moves yet.</summary>
    [HttpPost("Nest/Apply")]
    public ActionResult<NestApplyResult> NestApply([FromBody] NestApplyRequest request)
        => new CollectionNest(_library, _providers, _service, _logger).Apply(request, _fileSystem);

    /// <summary>Switch shows to Jellyfin's standard layout and naming (seasons inside one show).</summary>
    [HttpPost("Nest/Layout")]
    public ActionResult<object> NestLayout()
    {
        var c = Plugin.Instance!.Configuration;
        c.SeriesLayout = "nested";
        c.SeriesFolderTemplate = "{title} ({year})";
        c.SeasonFolderTemplate = "Season {season:00} - {seasonTitle}";
        c.EpisodeTemplate = "{title} ({year}) S{season:00}{episodes} {episodeTitle}";
        Plugin.Instance.SaveConfiguration();
        _logger.LogInformation("Curator: shows switched to Jellyfin's layout (seasons inside one show)");
        return new { layout = c.SeriesLayout, show = c.SeriesFolderTemplate, season = c.SeasonFolderTemplate, episode = c.EpisodeTemplate };
    }

    /// <summary>Set (or clear) a custom folder name for one movie or series.</summary>
    [HttpPost("Name")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult SetName([FromBody] NameRequest request)
    {
        if (!Guid.TryParse(request.ItemId, out var id) || _library.GetItemById(id) is not { } item)
        {
            return NotFound();
        }

        _service.SetOverride(item, request.Name);
        return NoContent();
    }
}
