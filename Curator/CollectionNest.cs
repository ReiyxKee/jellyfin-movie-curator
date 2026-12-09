using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MovieCurator.Curator;

// "Collections -> shows with seasons": the flat layout (every season its own show, identified on AniList / MAL) grouped
// by collection is turned into Jellyfin's standard layout - one show per collection, its seasons as folders, OVAs /
// specials as season 0 - matched on TMDB (whose season numbering Jellyfin follows) and checked against it.

/// <summary>One show of a collection and what it becomes.</summary>
public class NestMember
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;

    /// <summary>tv | special | movie (from its name / folder: OVA, OAD, SP, Special...; movies stay in the Movies library).</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "tv";

    [JsonPropertyName("premiere")] public string? Premiere { get; set; }

    [JsonPropertyName("episodes")] public int Episodes { get; set; }

    /// <summary>Season it becomes (0 = Specials); null = left out (stays as it is).</summary>
    [JsonPropertyName("season")] public int? Season { get; set; }

    /// <summary>Specials: the number of its first episode in season 0 (they continue each other, by air date).</summary>
    [JsonPropertyName("firstEpisode")] public int? FirstEpisode { get; set; }
}

/// <summary>TMDB's view of one season, next to ours.</summary>
public class NestCheck
{
    [JsonPropertyName("season")] public int Season { get; set; }

    /// <summary>Episodes we'd put in it (season 0: the highest special number).</summary>
    [JsonPropertyName("ours")] public int Ours { get; set; }

    /// <summary>ok | different | missing (TMDB has no such season / episode) | unknown (couldn't ask).</summary>
    [JsonPropertyName("status")] public string Status { get; set; } = "unknown";

    [JsonPropertyName("note")] public string? Note { get; set; }
}

public class NestPlan
{
    [JsonPropertyName("collection")] public string Collection { get; set; } = string.Empty;

    [JsonPropertyName("collectionId")] public string CollectionId { get; set; } = string.Empty;

    /// <summary>The show the others are put into (its folder becomes the show folder).</summary>
    [JsonPropertyName("mainItemId")] public string? MainItemId { get; set; }

    [JsonPropertyName("members")] public List<NestMember> Members { get; set; } = new();

    /// <summary>Already one show with seasons (grouped): nothing to do.</summary>
    [JsonPropertyName("grouped")] public bool Grouped { get; set; }

    [JsonPropertyName("tmdbId")] public string? TmdbId { get; set; }

    [JsonPropertyName("tmdbName")] public string? TmdbName { get; set; }

    [JsonPropertyName("tmdbYear")] public int? TmdbYear { get; set; }

    [JsonPropertyName("checks")] public List<NestCheck>? Checks { get; set; }

    /// <summary>Every season matches TMDB.</summary>
    [JsonPropertyName("ready")] public bool Ready { get; set; }
}

public class NestApplyRequest
{
    [JsonPropertyName("collectionId")] public string CollectionId { get; set; } = string.Empty;

    [JsonPropertyName("mainItemId")] public string MainItemId { get; set; } = string.Empty;

    [JsonPropertyName("members")] public List<NestMember> Members { get; set; } = new();

    /// <summary>TMDB show id to identify the combined show with (empty = keep its current match).</summary>
    [JsonPropertyName("tmdbId")] public string? TmdbId { get; set; }

    [JsonPropertyName("tmdbName")] public string? TmdbName { get; set; }

    [JsonPropertyName("tmdbYear")] public int? TmdbYear { get; set; }
}

public class NestApplyResult
{
    [JsonPropertyName("combined")] public int Combined { get; set; }

    [JsonPropertyName("episodeNumbers")] public int EpisodeNumbers { get; set; }

    [JsonPropertyName("identifyJobId")] public string? IdentifyJobId { get; set; }

    [JsonPropertyName("errors")] public List<string> Errors { get; set; } = new();
}

public class CollectionNest
{
    private static readonly Regex SpecialName = new(@"(?<![a-z0-9])(ova|ovas|oad|oads|sp|specials?)(?![a-z])", RegexOptions.IgnoreCase);
    private static readonly Regex MovieName = new(@"\b(the movie|movie|film|gekijou?ban)\b|劇場版|剧场版", RegexOptions.IgnoreCase);

    private readonly ILibraryManager _library;
    private readonly IProviderManager _providers;
    private readonly CuratorService _service;
    private readonly ILogger _logger;

    public CollectionNest(ILibraryManager library, IProviderManager providers, CuratorService service, ILogger logger)
    {
        _library = library;
        _providers = providers;
        _service = service;
        _logger = logger;
    }

    /// <summary>
    /// The franchises: every collection holding shows, joined with the shows whose title matches it (a collection can
    /// lose shows: it stores paths, and a renamed folder is a new item), plus groups of shows sharing a title that
    /// aren't in a collection ("To Love Ru", "Motto To Love Ru", "To Love Ru Darkness 2"...). "ids:a,b,c" = those shows.
    /// </summary>
    public List<NestPlan> Plans(string? key)
    {
        if (key is { } k && k.StartsWith("ids:", StringComparison.Ordinal))
        {
            var picked = k[4..].Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(id => Guid.TryParse(id, out var g) ? _library.GetItemById(g) as Series : null)
                .Where(s => s != null && !string.IsNullOrEmpty(s.Path)).Select(s => s!).ToList();
            return picked.Count == 0 ? new List<NestPlan>()
                : new List<NestPlan> { Propose(k, BaseTitle(picked.OrderBy(s => s.PremiereDate ?? DateTime.MaxValue).First().Name), picked, false) };
        }

        var all = _library.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.Series }, Recursive = true })
            .OfType<Series>().Where(s => !string.IsNullOrEmpty(s.Path)).ToList();
        var groups = TitleGroups(all);
        var used = new HashSet<Guid>();
        var plans = new List<NestPlan>();
        foreach (var box in _library.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.BoxSet }, Recursive = true }).OfType<BoxSet>())
        {
            var shows = box.GetLinkedChildren().OfType<Series>().Where(s => !string.IsNullOrEmpty(s.Path)).ToList();
            if (shows.Count == 0)
            {
                continue;
            }

            // + the shows its title matches (members it lost, or never had)
            foreach (var g in groups.Where(g => g.Any(s => shows.Contains(s))))
            {
                shows.AddRange(g.Where(s => !shows.Contains(s)));
            }

            used.UnionWith(shows.Select(s => s.Id));
            plans.Add(Propose(box.Id.ToString("N"), box.Name ?? string.Empty, shows, true));
        }

        foreach (var g in groups.Where(g => g.Count >= 2 && !g.Any(s => used.Contains(s.Id))))
        {
            var first = g.OrderBy(s => s.PremiereDate ?? DateTime.MaxValue).First();
            plans.Add(Propose("ids:" + string.Join(",", g.Select(s => s.Id.ToString("N"))), BaseTitle(first.Name), g, false));
        }

        return plans.Where(p => string.IsNullOrEmpty(key) || p.CollectionId == key)
            .OrderBy(p => p.Collection, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly Regex SeasonSuffix = new(
        @"(\s+(season|part|cour|s)\s*\d+|\s+\d+(st|nd|rd|th)\s+(season|part)|\s+(ii|iii|iv|v|vi|vii|viii|ix|x)|\s+\d{1,2}|\s+(ova|ovas|oad|specials?|sp|movie|the movie|final season|final))+\s*$",
        RegexOptions.IgnoreCase);

    /// <summary>A show's franchise title: before its subtitle (":", " - "), without "Season 3" / "II" / "2nd Season" / "OVA".</summary>
    private static string BaseTitle(string? name)
    {
        var t = (name ?? string.Empty).Split(new[] { ": ", " - ", "：" }, 2, StringSplitOptions.None)[0];
        t = Regex.Replace(t.ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
        return SeasonSuffix.Replace(" " + t, string.Empty).Trim();
    }

    private static string Words(string? name) => " " + Regex.Replace((name ?? string.Empty).ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim() + " ";

    /// <summary>
    /// Shows of one franchise, by title: the same franchise title, or one's title containing another's franchise title
    /// as whole words when that title is distinctive (2+ words, 6+ letters): "motto to love ru" contains "to love ru".
    /// </summary>
    private static List<List<Series>> TitleGroups(List<Series> all)
    {
        var parent = all.ToDictionary(s => s.Id, s => s.Id);
        Guid Find(Guid x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
        var bases = all.ToDictionary(s => s.Id, s => BaseTitle(s.Name));
        var words = all.ToDictionary(s => s.Id, s => Words(s.Name));
        foreach (var a in all)
        {
            var b0 = bases[a.Id];
            if (b0.Length == 0)
            {
                continue;
            }

            var distinctive = b0.Contains(' ', StringComparison.Ordinal) && b0.Replace(" ", string.Empty, StringComparison.Ordinal).Length >= 6;
            foreach (var b in all)
            {
                if (a.Id != b.Id && (bases[b.Id] == b0 || (distinctive && words[b.Id].Contains(" " + b0 + " ", StringComparison.Ordinal))))
                {
                    parent[Find(b.Id)] = Find(a.Id);
                }
            }
        }

        return all.GroupBy(s => Find(s.Id)).Select(g => g.ToList()).ToList();
    }

    private NestPlan Propose(string key, string title, List<Series> shows, bool isCollection)
    {
        var plan = new NestPlan
        {
            Collection = isCollection ? title : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(title) + " (by title)",
            CollectionId = key,
        };
        var members = shows.Select(s => new NestMember
        {
            ItemId = s.Id.ToString("N"),
            Name = s.Name ?? System.IO.Path.GetFileName(s.Path),
            Path = s.Path.TrimEnd('/'),
            Kind = KindOf(s),
            Premiere = s.PremiereDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                ?? (s.ProductionYear is int y ? y.ToString(CultureInfo.InvariantCulture) : null),
            Episodes = EpisodeCount(s),
        }).ToList();

        // seasons: TV entries in air order; specials: season 0, numbered on from each other in air order
        var season = 1;
        foreach (var m in members.Where(m => m.Kind == "tv").OrderBy(m => m.Premiere ?? "9999", StringComparer.Ordinal).ThenBy(m => Natural(m.Path), StringComparer.OrdinalIgnoreCase))
        {
            m.Season = season++;
        }

        var next = 1;
        foreach (var m in members.Where(m => m.Kind == "special").OrderBy(m => m.Premiere ?? "9999", StringComparer.Ordinal).ThenBy(m => Natural(m.Path), StringComparer.OrdinalIgnoreCase))
        {
            m.Season = 0;
            m.FirstEpisode = next;
            next += Math.Max(1, m.Episodes);
        }

        plan.Members = members.OrderBy(m => m.Season is null ? 2 : m.Season == 0 ? 1 : 0).ThenBy(m => m.Season).ThenBy(m => m.FirstEpisode).ToList();
        plan.MainItemId = plan.Members.FirstOrDefault(m => m.Season == 1)?.ItemId;
        plan.Grouped = members.Count(m => m.Season != null) < 2 && shows.Count == 1 && Directory.GetDirectories(shows[0].Path).Any(d =>
            Regex.IsMatch(System.IO.Path.GetFileName(d), @"^(season\s*\d+|specials)", RegexOptions.IgnoreCase));
        return plan;
    }

    /// <summary>TMDB match for the collection's main show (searched by its name and year), and the season check.</summary>
    public async Task<NestPlan> Check(string collectionId, string? tmdbId, List<NestMember>? members, string? mainItemId, CancellationToken ct)
    {
        // your choices (seasons, special numbers) when given, else the proposal
        var plan = members is { Count: > 0 }
            ? new NestPlan { CollectionId = collectionId, Members = members, MainItemId = mainItemId ?? members.FirstOrDefault(m => m.Season == 1)?.ItemId }
            : Plans(collectionId).FirstOrDefault() ?? throw new KeyNotFoundException("Collection not found");

        var main = plan.MainItemId is { } mid ? _library.GetItemById(Guid.Parse(mid)) as Series : null;
        if (main == null)
        {
            plan.Checks = new List<NestCheck>();
            return plan;
        }

        // the show on TMDB: the id typed in, else a search by the main show's name (+ year)
        if (string.IsNullOrWhiteSpace(tmdbId))
        {
            var found = await _providers.GetRemoteSearchResults<Series, SeriesInfo>(
                new RemoteSearchQuery<SeriesInfo>
                {
                    SearchInfo = new SeriesInfo { Name = main.Name, Year = main.ProductionYear },
                    SearchProviderName = "TheMovieDb",
                    IncludeDisabledProviders = true,
                },
                ct).ConfigureAwait(false);
            var best = found.FirstOrDefault(r => r.ProviderIds.ContainsKey("Tmdb"));
            if (best != null)
            {
                plan.TmdbId = best.ProviderIds["Tmdb"];
                plan.TmdbName = best.Name;
                plan.TmdbYear = best.ProductionYear;
            }
        }
        else
        {
            plan.TmdbId = tmdbId.Trim();
        }

        plan.Checks = new List<NestCheck>();
        if (string.IsNullOrEmpty(plan.TmdbId))
        {
            return plan;
        }

        // TMDB's episode source itself - whether or not this library uses it for episodes (it only answers the check)
        var episodes = _providers.GetMetadataProviders<Episode>(new Episode(), new MediaBrowser.Model.Configuration.LibraryOptions())
            .OfType<IRemoteMetadataProvider<Episode, EpisodeInfo>>()
            .FirstOrDefault(p => p.Name == "TheMovieDb");
        if (episodes == null)
        {
            plan.Checks.Add(new NestCheck { Status = "unknown", Note = "TheMovieDb isn't available for this library" });
            return plan;
        }

        // TMDB has season s with exactly n episodes: episode n exists, n+1 doesn't (season 0: our highest number exists)
        foreach (var g in plan.Members.Where(m => m.Season != null).GroupBy(m => m.Season!.Value).OrderBy(g => g.Key))
        {
            var ours = g.Key == 0 ? g.Max(m => (m.FirstEpisode ?? 1) + Math.Max(1, m.Episodes) - 1) : g.Sum(m => m.Episodes);
            var check = new NestCheck { Season = g.Key, Ours = ours };
            try
            {
                var last = await Has(episodes, plan.TmdbId, g.Key, ours, ct).ConfigureAwait(false);
                var beyond = g.Key != 0 && last && await Has(episodes, plan.TmdbId, g.Key, ours + 1, ct).ConfigureAwait(false);
                if (!last)
                {
                    var any = await Has(episodes, plan.TmdbId, g.Key, 1, ct).ConfigureAwait(false);
                    check.Status = any ? "different" : "missing";
                    check.Note = any ? $"TMDB has fewer than {ours} episodes in this season" : "TMDB has no such season";
                }
                else
                {
                    check.Status = beyond ? "different" : "ok";
                    check.Note = beyond ? $"TMDB has more than {ours} episodes in this season" : null;
                }
            }
            catch (Exception ex)
            {
                check.Status = "unknown";
                check.Note = "Couldn't ask TMDB: " + ex.Message;
            }

            plan.Checks.Add(check);
        }

        plan.Ready = plan.Checks.Count > 0 && plan.Checks.All(c => c.Status == "ok");
        return plan;
    }

    private static async Task<bool> Has(IRemoteMetadataProvider<Episode, EpisodeInfo> tmdb, string tmdbId, int season, int episode, CancellationToken ct)
    {
        var r = await tmdb.GetMetadata(
            new EpisodeInfo
            {
                SeriesProviderIds = new Dictionary<string, string> { ["Tmdb"] = tmdbId },
                ParentIndexNumber = season,
                IndexNumber = episode,
            },
            ct).ConfigureAwait(false);
        return r.HasMetadata;
    }

    /// <summary>
    /// Records the layout: the shows are combined into the main one, each gets its season (kept through the moves),
    /// specials their season-0 numbers; then the main show is identified on TMDB. Nothing moves yet: "Move folders"
    /// then "Rename files" lay it out (preview first, undo in the history).
    /// </summary>
    public NestApplyResult Apply(NestApplyRequest request, IFileSystem fileSystem)
    {
        var result = new NestApplyResult();
        var chosen = request.Members.Where(m => m.Season != null).ToList();
        var items = chosen.Select(m => (Member: m, Item: Guid.TryParse(m.ItemId, out var g) ? _library.GetItemById(g) as Series : null)).ToList();
        foreach (var missing in items.Where(x => x.Item == null))
        {
            result.Errors.Add($"Not found (moved or removed?): {missing.Member.Name}");
        }

        items = items.Where(x => x.Item != null).ToList();
        if (items.Count == 0)
        {
            return result;
        }

        if (items.Count > 1)
        {
            result.Combined = _service.CombineSeries(items.Select(x => x.Member.ItemId), request.MainItemId);
        }

        foreach (var (m, item) in items)
        {
            // the season: for the plan now (per show) and on its folder, which follows the folder into the show
            _service.SetSeasonOverride(item!, m.Season);
            _service.SetFolderRule(item!.Path.TrimEnd('/'), "season", m.Season);

            if (m.Season == 0 && m.FirstEpisode is int first)
            {
                // specials continue each other: this show's episodes, in their order, from its first number on
                var eps = item.GetRecursiveChildren(i => i is Episode).OfType<Episode>()
                    .Where(e => !string.IsNullOrEmpty(e.Path))
                    .OrderBy(e => e.IndexNumber ?? int.MaxValue).ThenBy(e => e.Path, StringComparer.Ordinal)
                    .ToList();
                var n = first;
                foreach (var e in eps)
                {
                    if (_service.SetFolderRule(e.Path, "season", 0, n))
                    {
                        result.EpisodeNumbers++;
                    }

                    n++;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(request.TmdbId) && Guid.TryParse(request.MainItemId, out var mainId) && _library.GetItemById(mainId) is Series main)
        {
            var job = IdentifyQueue.Start(
                new IdentifyJobRequest
                {
                    Type = "series",
                    Items = new List<IdentifyJobRequestItem>
                    {
                        new()
                        {
                            ItemId = request.MainItemId,
                            Path = main.Path,
                            Name = main.Name,
                            Result = new RemoteSearchResult
                            {
                                Name = string.IsNullOrWhiteSpace(request.TmdbName) ? main.Name : request.TmdbName,
                                ProductionYear = request.TmdbYear,
                                SearchProviderName = "TheMovieDb",
                                ProviderIds = new Dictionary<string, string> { ["Tmdb"] = request.TmdbId.Trim() },
                            },
                        },
                    },
                },
                _service,
                _library,
                _providers,
                fileSystem,
                _logger);
            result.IdentifyJobId = job.Id;
        }

        _logger.LogInformation("Curator: collection {Collection} -> one show with seasons ({Count} shows, {Eps} special numbers, TMDB {Tmdb})",
            request.CollectionId, items.Count, result.EpisodeNumbers, request.TmdbId);
        return result;
    }

    /// <summary>
    /// A folder name for sorting with its numbers in order ("Gintama S10" after "Gintama S05"): breaks ties between
    /// entries aired the same day - several seasons matched to the same entry show the same name and date.
    /// </summary>
    private static string Natural(string path) =>
        Regex.Replace(System.IO.Path.GetFileName(path.TrimEnd('/')), @"\d+", d => d.Value.PadLeft(6, '0'));

    private static string KindOf(Series s)
    {
        var text = (s.Name ?? string.Empty) + " " + System.IO.Path.GetFileName(s.Path.TrimEnd('/'));
        return MovieName.IsMatch(text) ? "movie" : SpecialName.IsMatch(text) ? "special" : "tv";
    }

    private static int EpisodeCount(Series s) =>
        s.GetRecursiveChildren(i => i is Episode).Count(i => !string.IsNullOrEmpty(i.Path));
}

public class NestCheckRequest
{
    [JsonPropertyName("collectionId")] public string CollectionId { get; set; } = string.Empty;

    [JsonPropertyName("tmdbId")] public string? TmdbId { get; set; }

    /// <summary>Your choices to check (empty = the proposal).</summary>
    [JsonPropertyName("members")] public List<NestMember>? Members { get; set; }

    [JsonPropertyName("mainItemId")] public string? MainItemId { get; set; }
}
