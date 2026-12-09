using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MovieCurator.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MovieCurator.Curator;

public class PlanOptions
{
    /// <summary>"movies" or "series".</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "movies";

    [JsonPropertyName("rename")] public bool Rename { get; set; } = true;

    /// <summary>Series only: move/rename episodes into season folders.</summary>
    [JsonPropertyName("episodes")] public bool Episodes { get; set; }

    [JsonPropertyName("nfo")] public bool Nfo { get; set; } = true;

    [JsonPropertyName("lockNfo")] public bool LockNfo { get; set; } = true;

    /// <summary>
    /// Move items out of collection / container folders to the library root: movies in "Rush Hour 1-3/" and
    /// shows inside "Fate Series/" each get their own top-level folder.
    /// </summary>
    [JsonPropertyName("flatten")] public bool Flatten { get; set; } = true;

    /// <summary>"Move up" button: only take nested items out of their parent folder (no renames, NFOs, extras, trash).</summary>
    [JsonPropertyName("moveUp")] public bool MoveUp { get; set; }

    /// <summary>
    /// "move": only put things in the right place (new folders, up, Specials, Movies, group with, merges) - no renames.
    /// "rename": only apply the naming rules (folder / file / episode names, NFOs, titles) - nothing changes place.
    /// Empty: both.
    /// </summary>
    [JsonPropertyName("mode")] public string? Mode { get; set; }

    /// <summary>Plan only these items (comma-separated ids; a show brings its combined folders): refreshing one row.</summary>
    [JsonPropertyName("ids")] public string? Ids { get; set; }

    /// <summary>Run only the actions of these lines (folder / file paths): "▶ Execute" / "Apply actions".</summary>
    [JsonPropertyName("paths")] public List<string>? Paths { get; set; }

    internal HashSet<Guid>? OnlyIds => string.IsNullOrWhiteSpace(Ids) ? null
        : Ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToHashSet();

    public bool IsSeries => string.Equals(Type, "series", StringComparison.OrdinalIgnoreCase);
}

public class PlanOp
{
    /// <summary>The folder / file whose action caused this change (a line in the tree): lets one line run on its own.</summary>
    [JsonPropertyName("source")] public string? Source { get; set; }

    /// <summary>mkdir | move | dirmove | rmdir | nfo | display</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("from")] public string From { get; set; } = string.Empty;

    [JsonPropertyName("to")] public string To { get; set; } = string.Empty;

    [JsonPropertyName("note")] public string? Note { get; set; }

    [JsonPropertyName("itemId")] public string? ItemId { get; set; }

    [JsonIgnore] public string? Content { get; set; }

    /// <summary>Change log only: an NFO's text before it was corrected (undo puts it back).</summary>
    [JsonPropertyName("before")] public string? Before { get; set; }
}

/// <summary>Preview of what would change for one movie or one series.</summary>
public class ItemPlan
{
    [JsonPropertyName("kind")] public string Kind { get; set; } = "movie"; // movie | series

    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    /// <summary>Names of the Jellyfin collections (box sets) this item is in.</summary>
    [JsonPropertyName("collections")] public List<string> Collections { get; set; } = new();

    /// <summary>Collection name -> its Jellyfin id and whether it has a poster (for the collection frame).</summary>
    [JsonPropertyName("collectionInfo")] public Dictionary<string, CollectionInfo> CollectionInfo { get; set; } = new();

    /// <summary>Movie: video file. Series: series folder.</summary>
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;

    /// <summary>Library folder it lives in, so the UI can show short relative paths.</summary>
    [JsonPropertyName("root")] public string Root { get; set; } = string.Empty;

    [JsonPropertyName("jellyfinName")] public string JellyfinName { get; set; } = string.Empty;

    [JsonPropertyName("originalTitle")] public string? OriginalTitle { get; set; }

    [JsonPropertyName("year")] public int? Year { get; set; }

    /// <summary>Plot / description from Jellyfin.</summary>
    [JsonPropertyName("overview")] public string? Overview { get; set; }

    [JsonPropertyName("providerIds")] public Dictionary<string, string> ProviderIds { get; set; } = new();

    /// <summary>Folder name.</summary>
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;

    [JsonPropertyName("fileName")] public string FileName { get; set; } = string.Empty;

    /// <summary>New Jellyfin display title from the display template (null = unchanged).</summary>
    [JsonPropertyName("displayName")] public string? DisplayName { get; set; }

    [JsonPropertyName("titleSource")] public string TitleSource { get; set; } = "metadata"; // metadata | custom | filename

    [JsonPropertyName("layout")] public string Layout { get; set; } = string.Empty; // loose | single | shared | series

    [JsonPropertyName("suspicious")] public bool Suspicious { get; set; }

    /// <summary>The user confirmed this identification ("Looks right"); it's no longer flagged as suspicious.</summary>
    [JsonPropertyName("verified")] public bool Verified { get; set; }

    /// <summary>Jellyfin's "Lock this item" flag: refreshes won't change its metadata.</summary>
    [JsonPropertyName("locked")] public bool Locked { get; set; }

    /// <summary>Title/year guessed from the file or folder name, used for "Suggest matches".</summary>
    [JsonPropertyName("guessName")] public string GuessName { get; set; } = string.Empty;

    [JsonPropertyName("guessYear")] public int? GuessYear { get; set; }

    [JsonPropertyName("finalPath")] public string FinalPath { get; set; } = string.Empty;

    /// <summary>Series: episode files found / episodes that can't be renamed (no season or episode number).</summary>
    [JsonPropertyName("episodeCount")] public int EpisodeCount { get; set; }

    [JsonPropertyName("episodesSkipped")] public int EpisodesSkipped { get; set; }

    /// <summary>Series: the season number used in episode names, and where it came from (custom | jellyfin | name | default).</summary>
    [JsonPropertyName("season")] public int? Season { get; set; }

    /// <summary>Series: episode files Jellyfin has no season number for (they go to <see cref="Season"/>).</summary>
    [JsonPropertyName("unplacedEpisodes")] public int UnplacedEpisodes { get; set; }

    [JsonPropertyName("seasonSource")] public string? SeasonSource { get; set; }

    /// <summary>Series: Jellyfin's seasons (of every folder in a group), in season order.</summary>
    [JsonPropertyName("seasons")] public List<SeasonCard> Seasons { get; set; } = new();

    /// <summary>Series: its season subfolders, with the season number each one becomes.</summary>
    [JsonPropertyName("seasonFolders")] public List<SeasonFolderInfo> SeasonFolders { get; set; } = new();

    /// <summary>Series: unnumbered videos directly in the series folder (movies / specials).</summary>
    [JsonPropertyName("looseVideos")] public List<LooseVideoInfo> LooseVideos { get; set; } = new();

    /// <summary>The item's folder tree (subfolders, any depth) with what happens to each.</summary>
    [JsonPropertyName("tree")] public List<TreeNode> Tree { get; set; } = new();

    /// <summary>The folder the tree is of (show folder / the movie's own folder).</summary>
    [JsonPropertyName("treeRoot")] public string? TreeRoot { get; set; }

    /// <summary>Series: every folder in this group ("auto" = same IDs, "manual" = combined by you); empty when alone.</summary>
    [JsonPropertyName("members")] public List<GroupMember> Members { get; set; } = new();

    [JsonPropertyName("groupKind")] public string? GroupKind { get; set; }

    /// <summary>Series: you detached this folder from its automatic group.</summary>
    [JsonPropertyName("detached")] public bool Detached { get; set; }

    /// <summary>Series: no episode files at all (a leftover folder); its plan clears it out.</summary>
    [JsonPropertyName("empty")] public bool Empty { get; set; }

    /// <summary>Series: this folder is a group folder (the curator's index of shows grouped together).</summary>
    [JsonPropertyName("groupFolder")] public bool GroupFolder { get; set; }

    /// <summary>Series: this folder only holds other shows (e.g. "Fate Series/Fate Zero/…"); their folder names.</summary>
    [JsonPropertyName("containerShows")] public List<string> ContainerShows { get; set; } = new();

    /// <summary>Series: other folders Jellyfin identified as the same show; their episodes merge into this one.</summary>
    [JsonPropertyName("mergedFolders")] public List<string> MergedFolders { get; set; } = new();

    /// <summary>Series: Jellyfin's season/episode numbering is inconsistent, so episodes are left alone.</summary>
    [JsonPropertyName("seasonConflict")] public bool SeasonConflict { get; set; }

    [JsonPropertyName("ops")] public List<PlanOp> Ops { get; set; } = new();

    [JsonPropertyName("warnings")] public List<string> Warnings { get; set; } = new();
}

/// <summary>One folder inside a group of series folders shown as one show.</summary>
public class GroupMember
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;

    [JsonPropertyName("jellyfinName")] public string JellyfinName { get; set; } = string.Empty;

    [JsonPropertyName("originalTitle")] public string? OriginalTitle { get; set; }

    [JsonPropertyName("year")] public int? Year { get; set; }

    [JsonPropertyName("providerIds")] public Dictionary<string, string> ProviderIds { get; set; } = new();

    [JsonPropertyName("episodeCount")] public int EpisodeCount { get; set; }

    /// <summary>Season this folder's episodes become (from its name, a value you set, or Jellyfin).</summary>
    [JsonPropertyName("season")] public int? Season { get; set; }

    [JsonPropertyName("isMain")] public bool IsMain { get; set; }

    [JsonPropertyName("locked")] public bool Locked { get; set; }

    [JsonPropertyName("guessName")] public string GuessName { get; set; } = string.Empty;

    [JsonPropertyName("guessYear")] public int? GuessYear { get; set; }

    [JsonPropertyName("kind")] public string Kind { get; set; } = "series";
}

/// <summary>A Jellyfin season of a show: number, title, artwork, episode count.</summary>
public class SeasonCard
{
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    /// <summary>The show (folder) this season belongs to (grouped shows have several).</summary>
    [JsonPropertyName("seriesItemId")] public string SeriesItemId { get; set; } = string.Empty;

    [JsonPropertyName("index")] public int? Index { get; set; }

    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    [JsonPropertyName("overview")] public string? Overview { get; set; }

    [JsonPropertyName("episodeCount")] public int EpisodeCount { get; set; }

    /// <summary>Season folder on disk (empty when Jellyfin made the season from episode numbers only).</summary>
    [JsonPropertyName("path")] public string? Path { get; set; }

    [JsonPropertyName("hasImage")] public bool HasImage { get; set; }

    /// <summary>The title was set by hand (Name field locked).</summary>
    [JsonPropertyName("nameLocked")] public bool NameLocked { get; set; }
}

/// <summary>A subfolder of a series folder (usually one season).</summary>
public class SeasonFolderInfo
{
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;

    [JsonPropertyName("videoCount")] public int VideoCount { get; set; }

    /// <summary>Season it becomes (null = unknown, please set one).</summary>
    [JsonPropertyName("season")] public int? Season { get; set; }

    /// <summary>custom | jellyfin | name | unset</summary>
    [JsonPropertyName("seasonSource")] public string SeasonSource { get; set; } = "unset";

    /// <summary>season | show</summary>
    [JsonPropertyName("action")] public string Action { get; set; } = "season";
}

/// <summary>A video directly in a series folder that Jellyfin couldn't number (often a movie or special).</summary>
public class CollectionInfo
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;

    [JsonPropertyName("hasImage")] public bool HasImage { get; set; }
}

/// <summary>A folder in an item's folder tree, with what happens to it.</summary>
public class TreeNode
{
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;

    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    [JsonPropertyName("depth")] public int Depth { get; set; }

    [JsonPropertyName("videoCount")] public int VideoCount { get; set; }

    /// <summary>stay | season | show | up | episode | extras | movies | into</summary>
    [JsonPropertyName("action")] public string Action { get; set; } = "stay";

    /// <summary>true when you chose the action (false = the curator's suggestion / default).</summary>
    [JsonPropertyName("chosen")] public bool Chosen { get; set; }

    [JsonPropertyName("season")] public int? Season { get; set; }

    [JsonPropertyName("target")] public string? Target { get; set; }

    /// <summary>Its own title (season folder of a grouped show).</summary>
    [JsonPropertyName("title")] public string? Title { get; set; }

    [JsonPropertyName("children")] public List<TreeNode> Children { get; set; } = new();
}

/// <summary>One entry of a folder listing ("📂 Open").</summary>
public class FolderEntry
{
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;

    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;

    [JsonPropertyName("isDir")] public bool IsDir { get; set; }

    [JsonPropertyName("videoCount")] public int VideoCount { get; set; }

    [JsonPropertyName("action")] public string Action { get; set; } = "stay";

    [JsonPropertyName("chosen")] public bool Chosen { get; set; }

    [JsonPropertyName("target")] public string? Target { get; set; }

    /// <summary>Episode number in use: yours, Jellyfin's, or read from the file name.</summary>
    [JsonPropertyName("episode")] public int? Episode { get; set; }

    /// <summary>custom | jellyfin | name | none</summary>
    [JsonPropertyName("episodeSource")] public string EpisodeSource { get; set; } = "none";

    [JsonPropertyName("itemId")] public string? ItemId { get; set; }

    /// <summary>Jellyfin item type of a video (Movie, Episode...).</summary>
    [JsonPropertyName("itemType")] public string? ItemType { get; set; }
}

public class LooseVideoInfo
{
    [JsonPropertyName("path")] public string Path { get; set; } = string.Empty;

    /// <summary>leave | movies</summary>
    [JsonPropertyName("action")] public string Action { get; set; } = "leave";
}

/// <summary>One folder change ("Adjust folders" run) in the undo history.</summary>
public class HistoryEntry
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;

    /// <summary>Local time of the run (ISO, no zone).</summary>
    [JsonPropertyName("time")] public string Time { get; set; } = string.Empty;

    [JsonPropertyName("undone")] public bool Undone { get; set; }

    [JsonPropertyName("total")] public int Total { get; set; }

    [JsonPropertyName("kinds")] public Dictionary<string, int> Kinds { get; set; } = new();

    [JsonPropertyName("items")] public List<string> Items { get; set; } = new();

    [JsonPropertyName("ops")] public List<PlanOp> Ops { get; set; } = new();
}

/// <summary>Library scan state for the "Scan library" button.</summary>
public class ScanStatus
{
    /// <summary>Folder changes made since the last scan (when scanning after each change is off).</summary>
    [JsonPropertyName("pending")] public int Pending { get; set; }

    [JsonPropertyName("scanning")] public bool Scanning { get; set; }

    /// <summary>A full scan of all libraries is running (otherwise Jellyfin is only picking up reported changes).</summary>
    [JsonPropertyName("full")] public bool Full { get; set; }

    /// <summary>Scan automatically after each folder change.</summary>
    [JsonPropertyName("auto")] public bool Auto { get; set; }

    [JsonPropertyName("lastScan")] public string? LastScan { get; set; }
}

public class ApplyResult
{
    [JsonPropertyName("done")] public int Done { get; set; }

    [JsonPropertyName("errors")] public List<string> Errors { get; set; } = new();

    [JsonPropertyName("log")] public string? Log { get; set; }
}

/// <summary>Plans and applies a tidy folder layout for movies and series, inside Jellyfin.</summary>
public class CuratorService
{
    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv", ".ts", ".webm", ".flv", ".mpg", ".mpeg" };

    private static readonly HashSet<string> SubExt = new(StringComparer.OrdinalIgnoreCase)
        { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".sup" };

    /// <summary>Audio files: an OP / ED as audio is a theme song (Jellyfin's theme-music folder).</summary>
    private static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wav", ".wma" };

    private static readonly HashSet<string> SidecarExt = new(SubExt, StringComparer.OrdinalIgnoreCase)
        { ".nfo", ".jpg", ".jpeg", ".png", ".webp", ".tbn" };

    /// <summary>For movies, a match from these is usually wrong (anime plugins grabbing live-action films).</summary>
    private static readonly string[] AnimeProviders = { "AniList", "AniDB", "AniSearch", "MyAnimeList" };

    private static readonly string[] SeriesIdProviders = { "Tmdb", "Tvdb", "Imdb", "AniList", "AniDB", "AniSearch", "MyAnimeList" };

    private static readonly Regex IdTag = new(@"\[(imdbid|tmdbid|tvdbid|anidbid)-[^\]]+\]", RegexOptions.IgnoreCase);

    private static readonly Regex Brackets = new(
        @"\[[^\]]*\]|【[^】]*】|\((?:\d{3,4}p|4k|x26[45]|hevc|bd|web(?:-?dl|rip)?|bluray)[^)]*\)",
        RegexOptions.IgnoreCase);

    private static readonly (string Pattern, string Suffix)[] LangHints =
    {
        ("cht|big5|繁|traditional|zh-?tw|zh-?hant", ".zh-TW"),
        ("chs|gb|简|simplified|chinese|chi|zh|中文", ".zh"),
        ("eng|english|en", ".en"),
        ("jpn|japanese|ja|jp", ".ja"),
        ("nl|dut|dutch", ".nl"),
    };

    private static readonly Dictionary<char, char> Illegal = new()
    {
        [':'] = '：', ['/'] = '／', ['\\'] = '＼', ['?'] = '？', ['*'] = '＊',
        ['"'] = '”', ['<'] = '＜', ['>'] = '＞', ['|'] = '｜',
    };

    public const string DefaultMovieFolder = "{originalTitle} ({year})";
    /// <summary>Default series layout: "Series/Season 1 - Season title/1：Series title - 01.mkv".</summary>
    public const string DefaultSeriesFolder = "{originalTitle}";
    public const string DefaultSeasonFolder = "Season {season} - {seasonTitle}";
    public const string DefaultEpisodeFile = "{season}:{title} - {episode:00}";

    private readonly ILibraryManager _library;
    private readonly ILogger _logger;

    public CuratorService(ILibraryManager library, ILibraryMonitor monitor, ILogger logger)
    {
        _library = library;
        _monitor = monitor;
        _logger = logger;
    }

    private readonly ILibraryMonitor _monitor;

    private static Configuration.PluginConfiguration Config => Plugin.Instance!.Configuration;

    private static string LogDir => System.IO.Path.Combine(Plugin.Instance!.DataFolderPath, "logs");

    /// <summary>The configured Specials folder (bonus material outside the libraries), or null when not used / missing.</summary>
    private static string? SpecialsRoot =>
        string.IsNullOrWhiteSpace(Config.SpecialsFolder) || !Directory.Exists(Config.SpecialsFolder.Trim())
            ? null : Config.SpecialsFolder.Trim().TrimEnd('/');

    /// <summary>Bonus folders without videos (soundtracks, scans, fonts...): moved to the Specials folder too, when set.</summary>
    private static readonly Regex BonusNoVideo = new(
        @"^(ost( disc \d+)?|soundtracks?|cds?|special cds?|drama cds?|scans|bluray scans|bd scans|audio dramas?|end ?cards|fonts|menus?|subs?|subtitles|字幕.*)$",
        RegexOptions.IgnoreCase);

    /// <summary>Leftover files of removed empty folders go here (never deleted; undo moves them back).</summary>
    private static string TrashDir => System.IO.Path.Combine(Plugin.Instance!.DataFolderPath, "trash");

    // ------------------------------------------------------------------ name helpers
    private static string CleanSpaces(string s)
    {
        s = s.Contains(' ') ? Regex.Replace(s, @"\s+", " ") : Regex.Replace(s, @"[ _.]+", " ");
        return Regex.Replace(s.Trim(), @"(\s+-+)+$", string.Empty).Trim(); // keeps "-Take On Me-"
    }

    private static string CleanName(string name)
    {
        var c = CleanSpaces(Brackets.Replace(name, " "));
        return c.Length > 0 ? c : name;
    }

    public static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(Illegal.TryGetValue(ch, out var r) ? r : ch);
        }

        return sb.ToString().Trim().TrimEnd('.');
    }

    /// <summary>"Deadpool.2016.720p.BluRay.x264-[YTS.AG]" -> ("Deadpool", 2016).</summary>
    public static (string Name, int? Year) GuessFromName(params string[] candidates)
    {
        foreach (var c in candidates)
        {
            var clean = Regex.Replace(Brackets.Replace(IdTag.Replace(c, string.Empty), string.Empty), @"[._\s]+", " ").Trim();
            var m = Regex.Match(clean, @"^(.+?)[\s(]+((?:19|20)\d\d)(?!\d)");
            if (m.Success && m.Groups[1].Value.Trim().Length > 0)
            {
                return (CleanSpaces(m.Groups[1].Value), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
            }
        }

        return (CleanName(candidates[0]), null);
    }

    private static string BaseKey(string name) => CleanSpaces(Brackets.Replace(name, " ")).ToLowerInvariant();

    private static string LangSuffix(string name)
    {
        var low = name.ToLowerInvariant();
        foreach (var (pattern, suffix) in LangHints)
        {
            if (Regex.IsMatch(low, $"(^|[^a-z])({pattern})([^a-z]|$)"))
            {
                return suffix;
            }
        }

        return string.Empty;
    }

    private static bool IsJunk(string path)
    {
        var n = System.IO.Path.GetFileName(path);
        return n.StartsWith('.') || path.Contains("__MACOSX", StringComparison.Ordinal);
    }

    private static bool IsVideo(string f) => VideoExt.Contains(System.IO.Path.GetExtension(f)) && !IsJunk(f);

    private static bool HasVideosBelow(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(IsVideo);

    private static bool IsUnder(string path, string dir) =>
        path.StartsWith(dir.TrimEnd('/') + "/", StringComparison.Ordinal);

    private static List<string> Sidecars(string video, IEnumerable<string> siblings)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(video);
        return siblings.Where(f =>
        {
            var n = System.IO.Path.GetFileName(f);
            return f != video && SidecarExt.Contains(System.IO.Path.GetExtension(f))
                && n.StartsWith(stem, StringComparison.Ordinal) && n.Length > stem.Length
                && (n[stem.Length] == '.' || n[stem.Length] == '-');
        }).ToList();
    }

    /// <summary>Subfolder names that mean "part of this show" rather than "another show".</summary>
    private static readonly Regex SeasonLike = new(
        @"^(season|series|s|staffel|saison|temporada)\s*\d+\b|^\d+(st|nd|rd|th)\s+season\b|^specials?$|^第\s*\S+\s*[期季]$|^\d{1,2}$"
        + @"|^(extras?|bonus|ova|ovas|oad|nced|ncop|nc|menu|bd extras|bluray extras|featurettes|trailers|other|subs?|subtitles|theme-music|backdrops|interviews)$",
        RegexOptions.IgnoreCase);

    private static readonly HashSet<string> GenericWords = new(StringComparer.Ordinal)
        { "series", "collection", "movies", "movie", "the", "season", "complete", "saga", "franchise" };

    /// <summary>
    /// A container folder holds no videos itself, only 2+ subfolders with videos whose names look like separate
    /// shows (not "Season 1", "S2", "Specials", "OVA"…). Returns those subfolders, or null.
    /// </summary>
    /// <summary>Folder names Jellyfin itself reads as extras (key: name, value: kept as is).</summary>
    private static readonly Dictionary<string, bool> JellyfinExtras = new(StringComparer.OrdinalIgnoreCase)
    {
        ["extras"] = true, ["trailers"] = true, ["other"] = true, ["behind the scenes"] = true, ["deleted scenes"] = true,
        ["featurettes"] = true, ["interviews"] = true, ["scenes"] = true, ["shorts"] = true, ["clips"] = true, ["samples"] = true,
        ["theme-music"] = true, ["backdrops"] = true,
    };

    /// <summary>Which Jellyfin extras folder a bonus folder belongs in: promos -> trailers/, creditless OP/ED -> other/, rest -> extras/.</summary>
    private static string ExtrasFolderFor(string name)
    {
        if (JellyfinExtras.ContainsKey(name))
        {
            return name;
        }

        return Regex.IsMatch(name, @"^(cms?|pvs?|trailers?|teasers?|promos?)$", RegexOptions.IgnoreCase) ? "trailers"
            : Regex.IsMatch(name, @"^(nc|nced|ncop|creditless|op|ed|ops|eds|op ?& ?ed|opening|ending)s?$", RegexOptions.IgnoreCase) ? "backdrops"
            : "extras";
    }

    /// <summary>A show's "Specials" folder: Jellyfin reads it as season 0, so it stays inside the show.</summary>
    private static readonly Regex SpecialsName = new(@"^specials?$", RegexOptions.IgnoreCase);

    /// <summary>Specials / OVAs among a release folder's files: "..._-_13_(OVA)_...", "SP01", "Special 2".</summary>
    private static readonly Regex SpecialFile = new(@"(?<![a-z0-9])(ova|oad|sp\d{0,2}|specials?)(?![a-z])", RegexOptions.IgnoreCase);

    /// <summary>Bonus videos among a release folder's files: openings / endings (OP01, ED, NCOP), previews, CMs, menus, trailers.</summary>
    private static readonly Regex BonusFile = new(
        @"(?<![a-z0-9])(nc)?(op|ed)\d{0,2}[a-z]?(v\d)?(?![a-z0-9])|(?<![a-z0-9])(ncop|nced|creditless|pv\d*|cm\d*|menu\d*|preview|trailer|teaser)(?![a-z])",
        RegexOptions.IgnoreCase);

    /// <summary>A release checksum ("[ED9EA2FF]", "(7ED86936)"): never part of the name ("ED" in it isn't an ending).</summary>
    private static readonly Regex Checksum = new(@"[\[\(][0-9a-f]{8}[\]\)]", RegexOptions.IgnoreCase);

    /// <summary>
    /// Where a file of a folder merged into its show goes: an episode into the show folder, a special / OVA into its
    /// Specials/ (season 0), and a bonus video (OP / ED / PV / CM / menu) into the show's extras (or the Specials folder
    /// outside the library, when one is set). Posters, thumbnails and subtitles carry the same name, so they follow.
    /// </summary>
    private static string MergeDir(string showDir, string file, string fromFolder)
    {
        var name = Checksum.Replace(System.IO.Path.GetFileNameWithoutExtension(file), " ");
        if (BonusFile.IsMatch(name))
        {
            // Jellyfin's extras folders: trailers, extras, and OP / ED as theme songs (audio) or theme videos (video)
            var kind = Regex.IsMatch(name, @"(?<![a-z0-9])(pv\d*|cm\d*|preview|trailer|teaser)(?![a-z])", RegexOptions.IgnoreCase) ? "trailers"
                : Regex.IsMatch(name, @"(?<![a-z0-9])menu\d*(?![a-z])", RegexOptions.IgnoreCase) ? "extras"
                : AudioExt.Contains(System.IO.Path.GetExtension(file)) ? "theme-music"
                : "backdrops";
            return SpecialsRoot is { } root
                ? System.IO.Path.Combine(root, Safe(System.IO.Path.GetFileName(showDir)), fromFolder)
                : System.IO.Path.Combine(showDir, kind);
        }

        return SpecialFile.IsMatch(name) ? System.IO.Path.Combine(showDir, "Specials") : showDir;
    }

    /// <summary>Subfolder names that hold a movie, not a season ("The Movie", "劇場版", "Gekijouban").</summary>
    private static readonly Regex MovieLike = new(@"\b(the movie|movie|film|gekijou?ban)\b|劇場版|剧场版", RegexOptions.IgnoreCase);

    private static int VideoCount(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count(IsVideo);

    /// <summary>Each season is its own show (default) instead of season folders inside one show.</summary>
    private static bool Flat => !string.Equals(Config.SeriesLayout, "nested", StringComparison.OrdinalIgnoreCase);

    /// <summary>Subfolders that belong to a show but are never a show of their own.</summary>
    private static readonly Regex ExtrasLike = new(
        @"^(extras?|bonus|sps?|cms?|pvs?|menus?|nced|ncop|nc|creditless|bd extras|bluray extras|featurettes|trailers?|teasers?|promos?|others?|misc|subs?|subtitles|scans|cds?)$",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// Subfolders to move out as separate shows, or null. Nested layout: a folder with no videos of its own whose 2+
    /// subfolders look like separate shows (not "Season 1", "S2", "Specials"…). Flat layout: any 2+ video subfolders
    /// (seasons included) except extras, since every season is its own show.
    /// </summary>
    private static List<string>? ContainerChildren(string dir)
    {
        var kids = Directory.GetDirectories(dir)
            .Where(d => !IsJunk(d) && HasVideosBelow(d) && !ExtrasLike.IsMatch(System.IO.Path.GetFileName(d).Trim())
                && !SpecialsName.IsMatch(System.IO.Path.GetFileName(d).Trim()))
            .Where(d => (FolderRuleFor(d) is not { } r || r.Action == "show") && !KeptSeason(d)) // kept here (Stay, a season.nfo...)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToList();
        if (kids.Count < 2)
        {
            return null;
        }

        if (Flat)
        {
            // a season / show folder holds several episodes; one-video folders (e.g. "S01 E01/") are episode folders
            var shows = kids.Where(k => VideoCount(k) >= 2).ToList();
            return shows.Count >= 2 ? shows : null;
        }

        if (Directory.EnumerateFiles(dir).Any(IsVideo) || kids.Any(k => SeasonLike.IsMatch(System.IO.Path.GetFileName(k).Trim())))
        {
            return null;
        }

        return kids;
    }

    private static IEnumerable<string> Words(string s) =>
        Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0 && !GenericWords.Contains(w));

    private static bool SharesWord(string a, string b)
    {
        var wa = Words(a).ToList();
        var wb = Words(b).ToList();
        return wa.Any(x => wb.Contains(x) || (x.Length >= 3 && wb.Any(y => y.Length >= 3 && (y.Contains(x, StringComparison.Ordinal) || x.Contains(y, StringComparison.Ordinal)))));
    }

    /// <summary>"Fate Series" + "1. Fate Zero [BD]" -> "Fate Zero"; "Date A Live" + "Movie" -> "Date A Live - Movie".</summary>
    private static string FlattenName(string container, string child)
    {
        var c = CleanName(Regex.Replace(child, @"^\s*\d{1,2}\s*[.)\-]\s*", string.Empty));
        c = Regex.Replace(c, @"_+", " ").Trim(' ', '-', '.'); // "[Hi10]_Highschool_DxD_BorN_[BD]" -> "Highschool DxD BorN"
        c = Regex.Replace(c, @"\s{2,}", " ");
        if (c.Length == 0)
        {
            c = child;
        }

        if (!SharesWord(container, c))
        {
            c = CleanName(container) + " - " + c;
        }

        return Safe(c);
    }

    private static readonly string[] KnownIdProviders =
        { "Tmdb", "Tvdb", "Imdb", "AniList", "AniDB", "AniSearch", "MyAnimeList", "Kitsu", "TvRage", "TmdbCollection", "Zap2It", "Tvcom" };

    /// <summary>
    /// One spelling per provider: Jellyfin reads an NFO's &lt;uniqueid type="anilist"&gt; back as "anilist", while the
    /// AniList plugin (and a fresh match) uses "AniList". Treated as different keys, a show re-created from its NFO
    /// (after its folder was renamed: new path = new item) lost its verified mark and looked "not identified / no NFO".
    /// </summary>
    private static string CanonicalId(string key) =>
        KnownIdProviders.FirstOrDefault(p => string.Equals(p, key, StringComparison.OrdinalIgnoreCase)) ?? key;

    private static Dictionary<string, string> Ids(BaseItem item) =>
        CanonicalIds(item.ProviderIds);

    private static Dictionary<string, string> CanonicalIds(IEnumerable<KeyValuePair<string, string>> ids) =>
        ids.Where(kv => !string.IsNullOrEmpty(kv.Value))
            .GroupBy(kv => CanonicalId(kv.Key), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Keys for custom names. Series keys are prefixed: TMDB movie and TV IDs are different number spaces.</summary>
    private static IEnumerable<string> OverrideKeys(BaseItem item)
    {
        var prefix = item is Series ? "tv-" : string.Empty;
        foreach (var provider in new[] { "Tmdb", "Imdb", "Tvdb" })
        {
            if (item.ProviderIds.TryGetValue(provider, out var v) && !string.IsNullOrEmpty(v))
            {
                yield return prefix + provider.ToLowerInvariant() + ":" + v;
            }
        }

        yield return "path:" + item.Path;
    }

    // ------------------------------------------------------------------ "looks right" marks
    /// <summary>Identity of the current match: type + provider IDs (or the path when there are none).</summary>
    private static string Signature(BaseItem item)
    {
        var ids = Ids(item)
            .Where(kv => kv.Key != "TmdbCollection")
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key + "=" + kv.Value)
            .ToList();
        return (item is Series ? "series|" : "movie|") + (ids.Count > 0 ? string.Join("|", ids) : "path=" + item.Path);
    }

    /// <summary>A stored mark in today's spelling (marks saved before the provider names were made canonical).</summary>
    private static string NormalizeSignature(string sig)
    {
        var parts = sig.Split('|');
        if (parts.Length < 2 || parts[1].StartsWith("path=", StringComparison.Ordinal))
        {
            return sig;
        }

        var ids = CanonicalIds(parts.Skip(1)
            .Select(p => p.Split('=', 2))
            .Where(kv => kv.Length == 2)
            .Select(kv => new KeyValuePair<string, string>(kv[0], kv[1])));
        return parts[0] + "|" + string.Join("|", ids
            .Where(kv => kv.Key != "TmdbCollection")
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key + "=" + kv.Value));
    }

    private static (List<string> From, int Count, HashSet<string> Set)? _verifiedCache;

    private static HashSet<string> VerifiedSet()
    {
        var list = Config.Verified;
        if (_verifiedCache is { } c && ReferenceEquals(c.From, list) && c.Count == list.Count)
        {
            return c.Set;
        }

        var set = new HashSet<string>(list.Select(NormalizeSignature), StringComparer.Ordinal);
        _verifiedCache = (list, list.Count, set);
        return set;
    }

    /// <summary>
    /// The exact match, or one that only lost ids on the way (re-created from an older NFO that didn't keep e.g. TvRage):
    /// every id it has left is one of a verified mark's, with the same value. An id that wasn't in the mark (another
    /// source took over) still makes it unverified.
    /// </summary>
    private static bool IsVerified(BaseItem item)
    {
        var set = VerifiedSet();
        var sig = Signature(item);
        return set.Contains(sig) || set.Any(mark => Covers(mark, sig));
    }

    /// <summary>The (normalized) verified mark covers this signature: the same, or a superset of its ids (same values).</summary>
    private static bool Covers(string mark, string sig)
    {
        if (mark == sig)
        {
            return true;
        }

        var cut = sig.IndexOf('|', StringComparison.Ordinal);
        var kind = sig[..(cut + 1)];
        var parts = sig[(cut + 1)..].Split('|');
        if (parts[0].StartsWith("path=", StringComparison.Ordinal) || !mark.StartsWith(kind, StringComparison.Ordinal))
        {
            return false;
        }

        var ids = "|" + mark[kind.Length..] + "|";
        return !ids.StartsWith("|path=", StringComparison.Ordinal)
            && parts.All(p => ids.Contains("|" + p + "|", StringComparison.Ordinal));
    }

    /// <summary>Mark (or unmark) the current identification of these items as correct.</summary>
    public int SetVerified(IEnumerable<string> itemIds, bool verified)
    {
        var n = 0;
        foreach (var id in itemIds)
        {
            if (!Guid.TryParse(id, out var guid) || _library.GetItemById(guid) is not { } item)
            {
                continue;
            }

            var sig = Signature(item);
            Config.Verified.RemoveAll(v => Covers(NormalizeSignature(v), sig)); // incl. a mark it only matched as a subset
            if (verified)
            {
                Config.Verified.Add(sig);
            }

            n++;
        }

        _verifiedCache = null;
        Plugin.Instance!.SaveConfiguration();
        return n;
    }

    // ------------------------------------------------------------------ templates
    /// <summary>Values available to movie and series templates.</summary>
    private static Dictionary<string, object?> ItemTokens(BaseItem item) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["title"] = item.Name ?? string.Empty,
        ["originalTitle"] = string.IsNullOrWhiteSpace(item.OriginalTitle) ? item.Name ?? string.Empty : item.OriginalTitle,
        ["year"] = item.ProductionYear ?? item.PremiereDate?.Year, // a TMDB match can come with only its premiere date
        ["tmdb"] = item.ProviderIds.GetValueOrDefault("Tmdb"),
        ["imdb"] = item.ProviderIds.GetValueOrDefault("Imdb"),
        ["tvdb"] = item.ProviderIds.GetValueOrDefault("Tvdb"),
    };

    /// <summary>
    /// Fill a template. "{name}" inserts a value, "{name:00}" formats a number (zero-padded to 2 digits).
    /// Unknown tokens are left as typed so mistakes are visible in the preview.
    /// </summary>
    public static string Render(string template, IReadOnlyDictionary<string, object?> values)
    {
        var s = Regex.Replace(template, @"\{(\w+)(?::([^}]*))?\}", m =>
        {
            if (!values.TryGetValue(m.Groups[1].Value, out var v))
            {
                return m.Value;
            }

            var fmt = m.Groups[2].Success ? m.Groups[2].Value : null;
            return v switch
            {
                null => string.Empty,
                int i when fmt != null => i.ToString(fmt, CultureInfo.InvariantCulture),
                IFormattable f => f.ToString(fmt, CultureInfo.InvariantCulture),
                _ => v.ToString() ?? string.Empty,
            };
        });
        return ApplyRules(TidyEmpty(s));
    }

    /// <summary>Remove leftovers of missing values: "()", "[]", "[imdbid-]", dangling " - ".</summary>
    private static string TidyEmpty(string s)
    {
        s = Regex.Replace(s, @"\(\s*\)|\[\s*\]|\[(imdbid|tmdbid|tvdbid)-\]", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s{2,}", " ");
        s = Regex.Replace(s, @"^[\s\-–—_.]+|[\s\-–—_]+$", string.Empty);
        return s.Trim();
    }

    /// <summary>User regex find/replace rules, in order. Invalid or slow patterns are skipped.</summary>
    public static string ApplyRules(string s)
    {
        foreach (var rule in Config.CleanupRules.Where(r => !string.IsNullOrEmpty(r.Pattern)))
        {
            try
            {
                s = Regex.Replace(s, rule.Pattern, rule.Replacement ?? string.Empty, RegexOptions.None, TimeSpan.FromMilliseconds(500));
            }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
            {
                // broken rule: skip it (the settings page validates patterns before saving)
            }
        }

        return s.Trim();
    }

    private static string Or(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

    private sealed record Names(string Folder, string File, string? Display, string Source);

    private static string? CustomName(BaseItem item)
    {
        foreach (var key in OverrideKeys(item))
        {
            var o = Config.Overrides.FirstOrDefault(x => x.Key == key);
            if (o != null && !string.IsNullOrWhiteSpace(o.Name))
            {
                return Safe(o.Name.Trim());
            }
        }

        return null;
    }

    private static string? DisplayFor(BaseItem item, string template)
    {
        if (string.IsNullOrWhiteSpace(template) || string.IsNullOrWhiteSpace(item.Name))
        {
            return null;
        }

        var d = Render(template, ItemTokens(item));
        return d.Length > 0 ? d : null;
    }

    private static Names MovieNames(Movie item, string fallback)
    {
        var fromFile = Safe(ApplyRules(CleanName(IdTag.Replace(fallback, " "))));
        var display = DisplayFor(item, Config.DisplayTemplate);
        if (CustomName(item) is { } custom)
        {
            return new Names(custom, custom, display, "custom");
        }

        var identified = !string.IsNullOrWhiteSpace(item.Name)
            && (item.ProviderIds.ContainsKey("Tmdb") || item.ProviderIds.ContainsKey("Imdb"));
        if (!identified)
        {
            return new Names(fromFile, fromFile, null, "filename");
        }

        var tokens = ItemTokens(item);
        var folder = Safe(Render(Or(Config.FolderTemplate, DefaultMovieFolder), tokens));
        folder = folder.Length > 0 ? folder : fromFile;
        var file = string.IsNullOrWhiteSpace(Config.FileTemplate) ? folder : Safe(Render(Config.FileTemplate, tokens));
        return new Names(folder, file.Length > 0 ? file : folder, display, "metadata");
    }

    private static Names SeriesNames(Series item)
    {
        var fromFolder = Safe(ApplyRules(CleanName(IdTag.Replace(System.IO.Path.GetFileName(item.Path), " "))));
        var display = DisplayFor(item, Config.SeriesDisplayTemplate);
        if (CustomName(item) is { } custom)
        {
            return new Names(custom, custom, display, "custom");
        }

        if (string.IsNullOrWhiteSpace(item.Name) || !SeriesIdProviders.Any(Ids(item).ContainsKey))
        {
            return new Names(fromFolder, fromFolder, null, "filename");
        }

        var folder = Safe(Render(Or(Config.SeriesFolderTemplate, DefaultSeriesFolder), ItemTokens(item)));
        folder = folder.Length > 0 ? folder : fromFolder;
        return new Names(folder, folder, display, "metadata");
    }

    private static readonly Dictionary<string, int> RomanSeasons = new(StringComparer.Ordinal)
        { ["II"] = 2, ["III"] = 3, ["IV"] = 4, ["V"] = 5, ["VI"] = 6, ["VII"] = 7, ["VIII"] = 8 };

    private static readonly Dictionary<char, int> CjkDigits = new()
        { ['一'] = 1, ['二'] = 2, ['三'] = 3, ['四'] = 4, ['五'] = 5, ['六'] = 6, ['七'] = 7, ['八'] = 8, ['九'] = 9, ['十'] = 10 };

    /// <summary>Season number written in a title: "Season 2", "S2", "2nd Season", "第2期", "第二季", "Title II".</summary>
    public static int? SeasonFromName(params string?[] names)
    {
        foreach (var n in names.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            Match m;
            if ((m = Regex.Match(n!, @"\bseason\s*(\d{1,2})\b", RegexOptions.IgnoreCase)).Success
                || (m = Regex.Match(n!, @"\b(\d{1,2})(?:st|nd|rd|th)\s+season\b", RegexOptions.IgnoreCase)).Success
                || (m = Regex.Match(n!, @"(?<![A-Za-z])S(\d{1,2})(?![\dA-Za-z])")).Success
                || (m = Regex.Match(n!, @"第\s*(\d{1,2})\s*[期季]")).Success)
            {
                return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }

            if ((m = Regex.Match(n!, @"第([一二三四五六七八九十])[期季]")).Success)
            {
                return CjkDigits[m.Groups[1].Value[0]];
            }

            if ((m = Regex.Match(n!, @"\s(II|III|IV|V|VI|VII|VIII)(?=$|[\s:：\-])")).Success)
            {
                return RomanSeasons[m.Groups[1].Value];
            }
        }

        return null;
    }

    private static int? CustomSeason(BaseItem item)
    {
        foreach (var key in OverrideKeys(item))
        {
            var o = Config.Overrides.FirstOrDefault(x => x.Key == "season|" + key);
            if (o != null && int.TryParse(o.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                return n;
            }
        }

        return null;
    }

    /// <summary>Set (or clear with null) the season number used for a series' episode names.</summary>
    public void SetSeasonOverride(BaseItem item, int? season)
    {
        var keys = OverrideKeys(item).Select(k => "season|" + k).ToList();
        Config.Overrides.RemoveAll(o => keys.Contains(o.Key));
        if (season is int n)
        {
            Config.Overrides.AddRange(keys.Select(k => new NameOverride { Key = k, Name = n.ToString(CultureInfo.InvariantCulture) }));
        }

        Plugin.Instance!.SaveConfiguration();
    }

    public void SetOverride(BaseItem item, string? name)
    {
        var keys = OverrideKeys(item).ToList();
        Config.Overrides.RemoveAll(o => keys.Contains(o.Key));
        if (!string.IsNullOrWhiteSpace(name))
        {
            Config.Overrides.AddRange(keys.Select(k => new NameOverride { Key = k, Name = name.Trim() }));
        }

        Plugin.Instance!.SaveConfiguration();
    }

    /// <summary>
    /// Season of an episode. Jellyfin's number is trusted when it's 0 (specials) or 2+. When it's 1 or missing,
    /// anime split into one folder per season usually reports "1" for every folder, so the folder's own hint wins:
    /// a season you set for that folder, else a season written in its name ("Season 2", "2nd Season", "第2期"),
    /// else Jellyfin's 1, else 1.
    /// </summary>
    private static (int Season, string Source) SeasonFor(Episode e, int? custom, int? fromName)
    {
        if (e.ParentIndexNumber is int pn && pn != 1)
        {
            return (pn, "jellyfin");
        }

        if (custom is int c)
        {
            return (c, "custom");
        }

        if (fromName is int n)
        {
            return (n, "name");
        }

        return e.ParentIndexNumber is int one ? (one, "jellyfin") : (1, "default");
    }

    /// <summary>Season title from Jellyfin (e.g. from TMDB/TVDB); empty when it's just "Season 2" / "Specials".</summary>
    private static string SeasonTitle(Episode e)
    {
        var name = e.Season?.Name?.Trim() ?? string.Empty;
        return Regex.IsMatch(name, @"^(season\s*\d+|specials?|シーズン\s*\d+|第\s*\d+\s*[季期])$", RegexOptions.IgnoreCase)
            ? string.Empty
            : name;
    }

    // ------------------------------------------------------------------ planning (shared)
    private sealed class Ctx
    {
        public HashSet<string> Taken { get; } = new(StringComparer.Ordinal);

        public bool IsTaken(string p) => Taken.Contains(p) || File.Exists(p) || Directory.Exists(p);

        /// <summary>The line (folder / file) being planned: stamped on the changes it causes.</summary>
        public string? Source { get; set; }

        /// <summary>Episode numbers read from file names, for episodes Jellyfin couldn't number (path -> number).</summary>
        public Dictionary<string, int> EpNo { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Jellyfin's episode number, else the one read from the file name.</summary>
    private static int? EpNumber(Ctx ctx, Episode e) =>
        FolderRuleFor(e.Path ?? string.Empty)?.Episode
        ?? e.IndexNumber
        ?? (ctx.EpNo.TryGetValue(e.Path ?? string.Empty, out var n) ? n : null);

    private static readonly Regex TrailingEpisode = new(@"(?:^|\s)-\s*(?<n>\d{1,4})(?:v\d)?$", RegexOptions.IgnoreCase);

    private static readonly Regex EpMarker = new(
        @"\bS\d{1,2}\s*E(?<n>\d{1,4})(?!\d)|\bEp?(?:isode)?\.?\s*(?<n>\d{1,4})(?!\d)|#(?<n>\d{1,4})(?!\d)"
        + @"|第\s*(?<n>\d{1,4})\s*[話话集章回]|(?:OVA|OAD)\s*-?\s*(?<n>\d{1,3})(?!\d)",
        RegexOptions.IgnoreCase);

    /// <summary>Bonus clips (creditless OP/ED, specials, promos): never given an episode number from the name.</summary>
    private static readonly Regex EpBonus = new(
        @"\b(?:NC)?(?:OP|ED)\s*\d*\b|\bNC\b|\b(?:SP|PV|CM|Menu|Preview|Trailer|Teaser|Special|Extra)s?\s*\d*\b",
        RegexOptions.IgnoreCase);

    private static readonly Regex EpNoise = new(
        @"\[[^\]]*\]|\((?!\s*\d{1,4}\s*\))[^)]*\)|【[^】]*】|(?i)\b(\d{3,4}p|[xh]\.?26[45]|hevc|avc|av1|10-?bit|hi10p?|flac|aac\d?(\.\d)?|ddp?\d(\.\d)?|bd(rip)?|web(-?dl|rip)?|dual[- ]audio)\b");

    /// <summary>
    /// Fills <see cref="Ctx.EpNo"/> for episodes without a Jellyfin number, from their file names
    /// ("[Hakata-ramen] City Hunter 2 01 [1080p].mkv" -> 1). Per folder: the text all files share at the start
    /// (the show title, "City Hunter 2") is ignored, then an "E01" / "第01話" / " - 01" marker or the first plain
    /// number is the episode. A folder whose numbers would collide is left alone.
    /// </summary>
    private static void FillEpisodeNumbers(Ctx ctx, IEnumerable<Episode> episodes)
    {
        foreach (var folder in episodes.Where(e => !string.IsNullOrEmpty(e.Path)).GroupBy(e => System.IO.Path.GetDirectoryName(e.Path)!))
        {
            var clean = folder.ToDictionary(
                e => e.Path!,
                e => CleanSpaces(Regex.Replace(EpNoise.Replace(System.IO.Path.GetFileNameWithoutExtension(e.Path!), " "), @"[._]+", " ")),
                StringComparer.Ordinal);
            var prefix = clean.Count >= 2 ? CommonWordPrefix(clean.Values.ToList()) : string.Empty;
            var parsed = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in folder.Where(e => e.IndexNumber == null))
            {
                // "<title> - 01" / "<title> - 01v2" at the very end: that number is the episode (the clearest pattern, so first)
                var tail = TrailingEpisode.Match(clean[e.Path!]);
                if (tail.Success && int.TryParse(tail.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var tn) && tn > 0
                    && !(tail.Groups["n"].Value.Length == 4 && tn is >= 1900 and <= 2099))
                {
                    parsed[e.Path!] = tn;
                    continue;
                }

                var rest = clean[e.Path!];
                rest = rest.Length > prefix.Length ? rest.Substring(prefix.Length) : rest;
                var m = EpMarker.Match(rest);
                if (!m.Success)
                {
                    // a plain number only counts in a folder of several files (whose shared title was cut off above),
                    // and not for bonus clips or a season tag ("S2")
                    if (clean.Count < 2 || EpBonus.IsMatch(rest))
                    {
                        continue;
                    }

                    m = Regex.Match(rest, @"(?<![\d.])(?<!\bS)(?<n>\d{1,4})(?![\d.])", RegexOptions.IgnoreCase);
                }

                var v = m.Groups["n"].Value;
                if (m.Success && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                    && n > 0 && !(v.Length == 4 && n is >= 1900 and <= 2099))
                {
                    parsed[e.Path!] = n;
                }
            }

            // only trust the result when every number in the folder (Jellyfin's and ours) is distinct
            var all = folder.Where(e => e.IndexNumber != null).Select(e => e.IndexNumber!.Value).Concat(parsed.Values).ToList();
            if (all.Count == all.Distinct().Count())
            {
                foreach (var kv in parsed)
                {
                    ctx.EpNo[kv.Key] = kv.Value;
                }
            }
        }
    }

    /// <summary>Longest start shared by all names, cut back to a whole word ("City Hunter 2 0" -> "City Hunter 2 ").</summary>
    private static string CommonWordPrefix(List<string> names)
    {
        var a = names[0];
        var len = a.Length;
        foreach (var b in names.Skip(1))
        {
            var i = 0;
            while (i < len && i < b.Length && char.ToLowerInvariant(a[i]) == char.ToLowerInvariant(b[i]))
            {
                i++;
            }

            len = i;
        }

        var cut = a.Substring(0, len);
        if (len < a.Length && !char.IsWhiteSpace(a[len]) && a[len] != '-')
        {
            var sp = cut.LastIndexOfAny(new[] { ' ', '-' });
            cut = sp >= 0 ? cut.Substring(0, sp + 1) : string.Empty;
        }

        return cut;
    }

    private HashSet<string> LibraryRoots() => _library.GetVirtualFolders()
        .SelectMany(f => f.Locations)
        .Select(l => l.TrimEnd('/'))
        .ToHashSet(StringComparer.Ordinal);

    private static string RootOf(string dir, IEnumerable<string> roots) =>
        roots.Where(r => dir == r || IsUnder(dir, r)).OrderByDescending(r => r.Length).FirstOrDefault() ?? string.Empty;

    private static bool Move(ItemPlan p, Ctx ctx, string src, string dst, string kind, string? note = null)
    {
        if (src == dst)
        {
            return true;
        }

        var caseOnly = string.Equals(src, dst, StringComparison.OrdinalIgnoreCase);
        if (ctx.IsTaken(dst) && !caseOnly)
        {
            p.Warnings.Add($"Skipped, target already exists: {dst}");
            return false;
        }

        ctx.Taken.Add(dst);
        p.Ops.Add(new PlanOp { Kind = kind, From = src, To = dst, Note = note, Source = ctx.Source });
        return true;
    }

    private static void MkDirs(ItemPlan p, Ctx ctx, string dir)
    {
        var missing = new Stack<string>();
        for (var d = dir; !string.IsNullOrEmpty(d) && !Directory.Exists(d) && !ctx.Taken.Contains(d); d = System.IO.Path.GetDirectoryName(d))
        {
            missing.Push(d);
        }

        while (missing.Count > 0)
        {
            MkDir(p, ctx, missing.Pop());
        }
    }

    private static void MkDir(ItemPlan p, Ctx ctx, string dir)
    {
        if (!Directory.Exists(dir) && ctx.Taken.Add(dir))
        {
            p.Ops.Add(new PlanOp { Kind = "mkdir", To = dir, Source = ctx.Source });
        }
    }

    private static void AddDisplayOp(ItemPlan p, BaseItem item, string? display)
    {
        if (display != null && display != item.Name)
        {
            p.DisplayName = display;
            p.Ops.Add(new PlanOp { Kind = "display", From = item.Name ?? string.Empty, To = display, ItemId = p.ItemId });
        }
    }

    public List<ItemPlan> BuildPlan(PlanOptions opt)
    {
        // a show folder "moved into another show" was the old way of grouping (now: collections); such leftover choices
        // would move a show folder back inside another one, so they go
        var roots = LibraryRoots();
        if (Config.FolderRules.RemoveAll(r => r.Action == "into" && roots.Contains(System.IO.Path.GetDirectoryName(r.Path) ?? string.Empty)) > 0)
        {
            Plugin.Instance!.SaveConfiguration();
        }

        var plans = BuildPlanCore(opt);
        AttachCollections(plans);
        return plans;
    }

    /// <summary>Tags each plan with the collections its item (or any of its grouped folders) is in.</summary>
    private void AttachCollections(List<ItemPlan> plans)
    {
        var map = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        var info = new Dictionary<string, CollectionInfo>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var boxes = _library.GetItemList(new InternalItemsQuery { IncludeItemTypes = new[] { BaseItemKind.BoxSet }, Recursive = true }).OfType<BoxSet>();
            foreach (var box in boxes)
            {
                info[box.Name ?? string.Empty] = new CollectionInfo { Id = box.Id.ToString("N"), HasImage = box.HasImage(ImageType.Primary) };
                foreach (var child in box.GetLinkedChildren())
                {
                    var key = child.Id.ToString("N");
                    if (!map.TryGetValue(key, out var names))
                    {
                        map[key] = names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                    }

                    names.Add(box.Name ?? string.Empty);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Curator: could not read collections");
            return;
        }

        foreach (var p in plans)
        {
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in p.Members.Select(m => m.ItemId).Append(p.ItemId))
            {
                if (map.TryGetValue(id, out var n))
                {
                    names.UnionWith(n);
                }
            }

            p.Collections = names.Where(x => x.Length > 0).ToList();
            p.CollectionInfo = p.Collections.Where(info.ContainsKey).ToDictionary(c => c, c => info[c]);
        }
    }

    /// <summary>Rename-only: drops the moves to another place, and the new folders only those needed.</summary>
    private static List<PlanOp> RenameOnly(List<PlanOp> ops)
    {
        var kept = ops.Where(x => x.Kind != "mkdir" && (x.Note == null || !PlaceNotes.Contains(x.Note))).ToList();
        var needed = ops.Where(x => x.Kind == "mkdir" && kept.Any(k => k.Kind != "rmdir" && (k.To == x.To || IsUnder(k.To, x.To)))).ToList();
        return ops.Where(x => kept.Contains(x) || needed.Contains(x)).ToList();
    }

    /// <summary>Notes of the changes that move things to another place (Move folders), not just rename them.</summary>
    private static readonly HashSet<string> PlaceNotes = new(StringComparer.Ordinal)
    {
        "flatten", "if empty after flatten", "group with", "to Specials", "to Movies library", "extras", "merged into extras",
        "to curator trash", "empty show", "to trash", "group folder", "split", "new show",
    };

    private List<ItemPlan> BuildPlanCore(PlanOptions opt)
    {
        if (opt.Mode is "move" or "rename" && !opt.MoveUp)
        {
            var move = opt.Mode == "move";
            var o = new PlanOptions
            {
                Type = opt.Type, LockNfo = opt.LockNfo,
                Rename = !move && opt.Rename, Episodes = !move && opt.Episodes, Nfo = !move && opt.Nfo,
                Flatten = move && opt.Flatten,
            };
            var list = opt.IsSeries ? BuildSeriesPlan(o) : BuildMoviePlan(o);
            foreach (var p in list)
            {
                // moving keeps the episode-numbering NFOs (S2E5...): the season folder a video lands in needs its right number
                p.Ops = move
                    ? p.Ops.Where(x => x.Kind is not ("nfo" or "display") || (x.Kind == "nfo" && x.Note is { } nn && Regex.IsMatch(nn, @"^S\d+E\d+"))).ToList()
                    : RenameOnly(p.Ops);
                if (opt.Paths is { Count: > 0 } lines)
                {
                    // "▶ Execute" / "Apply actions": only the changes those lines cause
                    var set = lines.Select(l => l.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
                    p.Ops = p.Ops.Where(x => x.Source != null
                        && (set.Contains(x.Source) || (!move && set.Any(l => IsUnder(x.Source, l))))).ToList();
                }
            }

            return list;
        }

        if (!opt.MoveUp)
        {
            return opt.IsSeries ? BuildSeriesPlan(opt) : BuildMoviePlan(opt);
        }

        // move up only: plan without renames / NFOs, keep just the items that leave a parent folder, and
        // drop their other changes (extras, Movies library, trash) - those stay for Adjust folders
        var plain = new PlanOptions { Type = opt.Type, Rename = false, Episodes = false, Nfo = false, LockNfo = opt.LockNfo, Flatten = true };
        var plans = opt.IsSeries ? BuildSeriesPlan(plain) : BuildMoviePlan(plain);
        var other = new HashSet<string>(StringComparer.Ordinal) { "extras", "merged into extras", "to Movies library", "to curator trash", "empty show", "to Specials", "group with" };
        foreach (var p in plans)
        {
            p.Ops = p.Ops.Any(o => o.Note == "flatten")
                ? p.Ops.Where(o => o.Kind is not ("nfo" or "display") && (o.Note == null || !other.Contains(o.Note))).ToList()
                : new List<PlanOp>();
        }

        return plans;
    }

    // ------------------------------------------------------------------ movies
    private List<Movie> Movies() =>
        _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Movie },
                Recursive = true,
                IsVirtualItem = false,
            })
            .OfType<Movie>()
            .Where(m => !string.IsNullOrEmpty(m.Path) && File.Exists(m.Path))
            .OrderBy(m => m.Path, StringComparer.Ordinal)
            .ToList();

    private List<ItemPlan> BuildMoviePlan(PlanOptions opt)
    {
        var roots = LibraryRoots();
        var ctx = new Ctx();
        var plans = new List<ItemPlan>();

        var only = opt.OnlyIds;
        foreach (var group in Movies().GroupBy(m => System.IO.Path.GetDirectoryName(m.Path)!)
            .Where(g => only == null || g.Any(m => only.Contains(m.Id))))
        {
            var dir = group.Key;
            var siblings = Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal).ToList();
            string layout;
            if (roots.Contains(dir))
            {
                layout = "loose";
            }
            else if (siblings.Count(IsVideo) == 1 && !Directory.GetDirectories(dir).Where(d => !IsJunk(d)).Any(HasVideosBelow))
            {
                layout = "single";
            }
            else
            {
                layout = "shared"; // several movies in one folder -> each gets its own subfolder
            }

            var root = RootOf(dir, roots);
            foreach (var movie in group)
            {
                try
                {
                    var plan = PlanMovie(movie, dir, siblings, layout, opt, ctx, root);
                    plan.Root = root;
                    plans.Add(plan);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Curator: could not plan {Path}", movie.Path);
                }
            }
        }

        return plans;
    }

    private static ItemPlan PlanMovie(Movie m, string dir, List<string> siblings, string layout, PlanOptions opt, Ctx ctx, string root)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(m.Path);
        var names = MovieNames(m, layout == "single" ? System.IO.Path.GetFileName(dir) : stem);
        var title = names.Folder;
        var ids = Ids(m);
        var p = new ItemPlan
        {
            Kind = "movie",
            ItemId = m.Id.ToString("N"),
            Path = m.Path,
            JellyfinName = m.Name,
            OriginalTitle = m.OriginalTitle,
            Year = m.ProductionYear,
            Overview = m.Overview,
            ProviderIds = ids,
            Title = title,
            FileName = names.File,
            TitleSource = names.Source,
            Layout = layout,
            Verified = IsVerified(m),
            Suspicious = !IsVerified(m) && (!(ids.ContainsKey("Tmdb") || ids.ContainsKey("Imdb")) || AnimeProviders.Any(ids.ContainsKey)),
            Locked = m.IsLocked,
        };
        (p.GuessName, p.GuessYear) = layout == "single"
            ? GuessFromName(stem, System.IO.Path.GetFileName(dir))
            : GuessFromName(stem);

        // "delete": the movie's folder (or the file with its sidecars) goes to the trash next to the library
        var trashPath = layout == "single" ? dir : m.Path;
        ctx.Source = trashPath;
        if (FolderRuleFor(trashPath)?.Action == "trash" && root.Length > 0)
        {
            var bin = TrashFor(trashPath, root);
            MkDirs(p, ctx, System.IO.Path.GetDirectoryName(bin)!);
            if (layout == "single")
            {
                Move(p, ctx, dir, bin, "dirmove", "to trash");
            }
            else
            {
                foreach (var f in new[] { m.Path }.Concat(Sidecars(m.Path, siblings)))
                {
                    Move(p, ctx, f, System.IO.Path.Combine(System.IO.Path.GetDirectoryName(bin)!, System.IO.Path.GetFileName(f)), "move", "to trash");
                }
            }

            p.Warnings.Add("Deleted: moves to _curator_trash next to the library (undo brings it back; empty that folder yourself).");
            p.TreeRoot = layout == "single" ? dir : null;
            return p;
        }

        ctx.Source = null;

        // 0. display title shown in Jellyfin
        AddDisplayOp(p, m, names.Display);

        // 1. where the movie's folder ends up
        string target, final;
        var flattenFrom = (string?)null; // collection folder this movie leaves when flattening
        if (layout == "single")
        {
            target = dir;
            var parent = System.IO.Path.GetDirectoryName(dir)!;
            var newParent = opt.Flatten && root.Length > 0 && parent != root && !IsGroupFolder(parent) ? root : parent;
            flattenFrom = newParent != parent ? parent : null;
            final = opt.Rename || flattenFrom != null
                ? System.IO.Path.Combine(newParent, opt.Rename ? title : System.IO.Path.GetFileName(dir))
                : dir;
        }
        else
        {
            var baseDir = opt.Flatten && layout == "shared" && root.Length > 0 ? root : dir;
            flattenFrom = baseDir != dir ? dir : null;
            var existing = Directory.GetDirectories(dir).Where(d =>
            {
                var k = BaseKey(IdTag.Replace(System.IO.Path.GetFileName(d), string.Empty));
                return k == BaseKey(stem) || k == BaseKey(title);
            }).ToList();
            if (existing.Count == 1 && !Directory.GetFiles(existing[0]).Any(IsVideo))
            {
                target = existing[0];
                final = opt.Rename || flattenFrom != null
                    ? System.IO.Path.Combine(baseDir, opt.Rename ? title : System.IO.Path.GetFileName(existing[0]))
                    : target;
            }
            else
            {
                target = final = System.IO.Path.Combine(baseDir, title);
                if (Directory.Exists(target) && Directory.GetFiles(target).Any(IsVideo))
                {
                    p.Warnings.Add($"Skipped: folder '{title}' already holds another video (duplicate or wrong match?)");
                    p.FinalPath = m.Path;
                    return p;
                }

                MkDir(p, ctx, target);
            }
        }

        // 2. video + sidecars with the same name
        var newStem = opt.Rename ? names.File : stem;
        var handled = new List<string> { m.Path };
        handled.AddRange(Sidecars(m.Path, siblings));
        foreach (var f in handled)
        {
            var name = System.IO.Path.GetFileName(f);
            Move(p, ctx, f, System.IO.Path.Combine(target, newStem + name.Substring(stem.Length)), "move");
        }

        // 3. subtitles that don't match the video (safe only in a one-movie folder)
        if (opt.Rename && layout == "single")
        {
            PlanOrphanSubs(p, ctx, dir, target, handled, names.File, m.ProductionYear);
        }

        // 3b. moves chosen per folder / file inside the movie's own folder
        if (layout == "single")
        {
            ApplyManualRules(p, ctx, dir, System.IO.Path.GetFileName(final), root, root, new List<string>(), new HashSet<string>(StringComparer.Ordinal),
                path => path == m.Path);
            p.TreeRoot = dir;
            p.Tree = BuildTree(dir, 1, null);
        }

        // 4. folder rename (and/or move up out of a collection folder)
        if (final != target)
        {
            Move(p, ctx, target, final, "dirmove",
                System.IO.Path.GetDirectoryName(final) != System.IO.Path.GetDirectoryName(target) ? "flatten" : null);
        }

        // 4b. the collection folder goes once it's empty (checked when applying, so the last movie out removes it)
        if (flattenFrom != null)
        {
            p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = flattenFrom, Note = "if empty after flatten" });
        }

        p.FinalPath = System.IO.Path.Combine(final, newStem + System.IO.Path.GetExtension(m.Path));

        // 5. NFO so the identification lives next to the file
        if (opt.Nfo)
        {
            var hasNfo = File.Exists(System.IO.Path.Combine(dir, stem + ".nfo"))
                || (layout == "single" && siblings.Any(f => f.EndsWith(".nfo", StringComparison.OrdinalIgnoreCase)));
            if (!(ids.ContainsKey("Tmdb") || ids.ContainsKey("Imdb")))
            {
                p.Warnings.Add("No NFO: not identified yet (fix the match first)");
            }
            else if (!hasNfo)
            {
                p.Ops.Add(new PlanOp
                {
                    Kind = "nfo",
                    To = System.IO.Path.Combine(final, newStem + ".nfo"),
                    Note = opt.LockNfo ? "locked" : null,
                    Content = NfoXml("movie", m, names.Display ?? m.Name ?? string.Empty, ids, opt.LockNfo),
                });
            }
        }

        return p;
    }

    private static void PlanOrphanSubs(ItemPlan p, Ctx ctx, string dir, string target, List<string> handled, string title, int? movieYear)
    {
        var subs = Directory.GetFiles(dir)
            .Where(f => SubExt.Contains(System.IO.Path.GetExtension(f)) && !handled.Contains(f) && !IsJunk(f))
            .ToList();
        foreach (var sub in Directory.GetDirectories(dir).Where(d => !IsJunk(d) && !HasVideosBelow(d)))
        {
            subs.AddRange(Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories)
                .Where(f => SubExt.Contains(System.IO.Path.GetExtension(f)) && !IsJunk(f)));
        }

        var year = movieYear?.ToString(CultureInfo.InvariantCulture);
        foreach (var s in subs.OrderBy(x => x, StringComparer.Ordinal))
        {
            var name = System.IO.Path.GetFileName(s);
            if (name.StartsWith(title, StringComparison.Ordinal))
            {
                continue;
            }

            var years = Regex.Matches(name, @"(?<!\d)(19\d\d|20\d\d)(?!\d)").Select(x => x.Value).ToList();
            if (year != null && years.Count > 0 && !years.Contains(year))
            {
                p.Warnings.Add($"Subtitle looks like another movie ({years[0]}), left alone: {name}");
                continue;
            }

            var ext = System.IO.Path.GetExtension(s).ToLowerInvariant();
            var baseName = title + LangSuffix(name);
            var dst = System.IO.Path.Combine(target, baseName + ext);
            for (var n = 2; ctx.IsTaken(dst); n++)
            {
                dst = System.IO.Path.Combine(target, $"{baseName}.{n}{ext}");
            }

            Move(p, ctx, s, dst, "move", "subtitle");
        }
    }

    // ------------------------------------------------------------------ series
    /// <summary>One season-folder source: a Jellyfin series folder and its episodes with their season numbers.</summary>
    private sealed record SeasonSource(Series Series, string Dir, List<(Episode Episode, int Season)> Episodes);

    /// <summary>Folders in the same parent that Jellyfin identified as the same show (same TVDB/TMDB/IMDb ID).</summary>
    private static string SeriesPath(BaseItem s) => s.Path.TrimEnd('/');

    private static SeriesGroup? ManualGroup(BaseItem s) =>
        Config.SeriesGroups.FirstOrDefault(g => g.Paths.Contains(SeriesPath(s)));

    private static string IdentityKey(Series s)
    {
        if (Flat)
        {
            return "id:" + s.Id.ToString("N"); // every folder is its own show
        }

        if (ManualGroup(s) is { } manual)
        {
            return "manual:" + manual.Id;
        }

        if (Config.DetachedSeries.Contains(SeriesPath(s)))
        {
            return "id:" + s.Id.ToString("N");
        }

        var parent = System.IO.Path.GetDirectoryName(s.Path.TrimEnd('/')) ?? string.Empty;
        foreach (var provider in new[] { "Tvdb", "Tmdb", "Imdb" })
        {
            if (s.ProviderIds.TryGetValue(provider, out var v) && !string.IsNullOrEmpty(v))
            {
                return parent + "|" + provider + ":" + v;
            }
        }

        return "id:" + s.Id.ToString("N");
    }

    private List<ItemPlan> BuildSeriesPlan(PlanOptions opt)
    {
        var roots = LibraryRoots();
        var ctx = new Ctx();
        var plans = new List<ItemPlan>();

        var series = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Series },
                Recursive = true,
            })
            .OfType<Series>()
            .Where(s => !string.IsNullOrEmpty(s.Path) && Directory.Exists(s.Path))
            .OrderBy(s => s.Path, StringComparer.Ordinal)
            .ToList();

        var seasonsBySeries = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Season },
                Recursive = true,
            })
            .OfType<Season>()
            .GroupBy(s => s.SeriesId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // one row refreshed: only its group (same-ID folders shown as one) is planned, and only its episodes loaded
        var only = opt.OnlyIds;
        var wanted = only == null ? null
            : series.GroupBy(IdentityKey).Where(g => g.Any(s => only.Contains(s.Id))).SelectMany(g => g.Select(s => s.Id)).ToHashSet();
        if (wanted != null)
        {
            series = series.Where(s => wanted.Contains(s.Id)).ToList();
        }

        var episodesBySeries = _library.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                Recursive = true,
                IsVirtualItem = false,
                AncestorIds = wanted?.ToArray() ?? Array.Empty<Guid>(),
            })
            .OfType<Episode>()
            .Where(e => !string.IsNullOrEmpty(e.Path) && File.Exists(e.Path))
            .GroupBy(e => e.SeriesId)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.Path, StringComparer.Ordinal).ToList());

        var moviesRoot = _library.GetVirtualFolders()
            .Where(f => string.Equals(f.CollectionType?.ToString(), "movies", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => f.Locations)
            .Select(l => l.TrimEnd('/'))
            .FirstOrDefault();

        foreach (var group in series.GroupBy(IdentityKey))
        {
            var members = group.ToList();
            try
            {
                var plan = PlanSeries(members, episodesBySeries, opt, ctx, moviesRoot);
                plan.Seasons = SeasonCards(members, seasonsBySeries, episodesBySeries);
                plan.Root = RootOf(plan.Path, roots);
                plans.Add(plan);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Curator: could not plan series {Path}", members[0].Path);
            }
        }

        return plans;
    }

    /// <summary>Jellyfin's season entries for these show folders, with episode counts and artwork info.</summary>
    private static List<SeasonCard> SeasonCards(List<Series> members, Dictionary<Guid, List<Season>> seasonsBySeries, Dictionary<Guid, List<Episode>> episodesBySeries)
    {
        var cards = new List<SeasonCard>();
        foreach (var m in members)
        {
            var eps = episodesBySeries.GetValueOrDefault(m.Id) ?? new List<Episode>();
            foreach (var season in seasonsBySeries.GetValueOrDefault(m.Id) ?? new List<Season>())
            {
                var count = eps.Count(e => e.SeasonId == season.Id);
                if (count == 0)
                {
                    continue; // no episode files: a "missing season" placeholder or an empty leftover
                }

                cards.Add(new SeasonCard
                {
                    ItemId = season.Id.ToString("N"),
                    SeriesItemId = m.Id.ToString("N"),
                    Index = season.IndexNumber,
                    Name = season.Name ?? string.Empty,
                    Overview = season.Overview,
                    EpisodeCount = count,
                    Path = string.IsNullOrEmpty(season.Path) ? null : season.Path.TrimEnd('/'),
                    HasImage = season.HasImage(ImageType.Primary),
                    NameLocked = season.LockedFields.Contains(MetadataField.Name),
                });
            }
        }

        return cards.OrderBy(c => c.Index ?? int.MaxValue).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
    }

    private static ItemPlan PlanSeries(List<Series> members, Dictionary<Guid, List<Episode>> episodesBySeries, PlanOptions opt, Ctx ctx, string? moviesRoot)
    {
        // The folder that stays: one already named as the template wants, else the one without a season in its name,
        // else the lowest season / shortest name. Other folders of the same show are merged into it.
        var mainPath = members.Count > 1 ? ManualGroup(members[0])?.MainPath : null;
        var s = members
            .OrderByDescending(m => mainPath != null && SeriesPath(m) == mainPath)
            .ThenByDescending(m => System.IO.Path.GetFileName(m.Path.TrimEnd('/')) == SeriesNames(m).Folder)
            .ThenBy(m => SeasonFromName(System.IO.Path.GetFileName(m.Path.TrimEnd('/'))) ?? 0)
            .ThenBy(m => m.Path.Length)
            .First();
        var others = members.Where(m => m != s).ToList();

        var dir = s.Path.TrimEnd('/');
        var names = SeriesNames(s);
        var ids = Ids(s);
        var allEpisodes = members.SelectMany(m => episodesBySeries.GetValueOrDefault(m.Id) ?? new List<Episode>()).ToList();
        FillEpisodeNumbers(ctx, allEpisodes);
        var p = new ItemPlan
        {
            Kind = "series",
            ItemId = s.Id.ToString("N"),
            Path = dir,
            JellyfinName = s.Name,
            OriginalTitle = s.OriginalTitle,
            Year = s.ProductionYear,
            Overview = s.Overview,
            ProviderIds = ids,
            Title = names.Folder,
            FileName = names.Folder,
            TitleSource = names.Source,
            Layout = "series",
            Verified = IsVerified(s),
            Suspicious = !IsVerified(s) && !SeriesIdProviders.Any(ids.ContainsKey),
            Locked = s.IsLocked,
            EpisodeCount = allEpisodes.Count,
            MergedFolders = others.Select(o => o.Path.TrimEnd('/')).ToList(),
        };
        (p.GuessName, p.GuessYear) = GuessFromName(System.IO.Path.GetFileName(dir));
        p.Detached = Config.DetachedSeries.Contains(dir);
        if (members.Count > 1)
        {
            p.GroupKind = ManualGroup(s) != null ? "manual" : "auto";
            p.Members = members
                .OrderByDescending(m => m == s)
                .ThenBy(m => SeasonFromName(System.IO.Path.GetFileName(SeriesPath(m))) ?? 0)
                .ThenBy(m => SeriesPath(m), StringComparer.Ordinal)
                .Select(m =>
                {
                    var eps = episodesBySeries.GetValueOrDefault(m.Id) ?? new List<Episode>();
                    var hint = SeasonFromName(System.IO.Path.GetFileName(SeriesPath(m)));
                    var guess = GuessFromName(System.IO.Path.GetFileName(SeriesPath(m)));
                    return new GroupMember
                    {
                        ItemId = m.Id.ToString("N"),
                        Path = SeriesPath(m),
                        JellyfinName = m.Name ?? string.Empty,
                        OriginalTitle = m.OriginalTitle,
                        Year = m.ProductionYear,
                        ProviderIds = Ids(m),
                        EpisodeCount = eps.Count,
                        Season = eps.Count > 0 ? SeasonFor(eps[0], CustomSeason(m), hint).Season : hint,
                        IsMain = m == s,
                        Locked = m.IsLocked,
                        GuessName = guess.Name,
                        GuessYear = guess.Year,
                    };
                })
                .ToList();
        }

        // a grouped show (its season folders kept by you) keeps its own folder name; its seasons get theirs
        var final = opt.Rename && !GroupedShow(dir) ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dir)!, names.Folder) : dir;
        p.FinalPath = final;
        p.TreeRoot = dir;

        // "delete": the whole show folder goes to the trash next to the library (nothing else changes this run)
        ctx.Source = dir;
        // "split into shows": every season folder becomes a show of its own at the library root (grouping = a collection)
        if (FolderRuleFor(dir)?.Action == "split")
        {
            PlanSplit(p, ctx, dir);
            return p;
        }

        if (IsGroupFolder(dir))
        {
            PlanGroupFolder(p, ctx, dir); // the group folder has no NFO / artwork of its own; its seasons carry theirs
        }

        if (FolderRuleFor(dir)?.Action == "trash")
        {
            var bin = TrashFor(dir, System.IO.Path.GetDirectoryName(dir)!);
            MkDirs(p, ctx, System.IO.Path.GetDirectoryName(bin)!);
            Move(p, ctx, dir, bin, "dirmove", "to trash");
            p.Warnings.Add("Deleted: the folder moves to _curator_trash next to the library (undo brings it back; empty that folder yourself).");
            p.Tree = BuildTree(dir, 1, null);
            return p;
        }


        ctx.Source = null;

        // empty show (no episode files, no videos at all): clear the leftover folder out. Its files (artwork, NFO)
        // go to the curator's trash folder - logged like every change, so Undo / Rewind brings them back.
        if (members.Count == 1 && allEpisodes.Count == 0 && VideoCount(dir) == 0)
        {
            p.Empty = true;
            var trash = System.IO.Path.Combine(TrashDir, $"{Safe(System.IO.Path.GetFileName(dir))}-{s.Id:N}");
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
            {
                var dst = System.IO.Path.Combine(trash, System.IO.Path.GetRelativePath(dir, f));
                MkDirs(p, ctx, System.IO.Path.GetDirectoryName(dst)!);
                Move(p, ctx, f, dst, "move", "to curator trash");
            }

            foreach (var sub in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            {
                p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = sub, Note = "empty show" });
            }

            p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = dir, Note = "empty show" });
            p.Warnings.Add("No episode files in this folder: it gets removed (leftover artwork / NFO go to the curator's trash; Undo brings them back).");
            return p;
        }

        // 0. container folder ("Fate Series/" holding Fate Zero, UBW…): move each show up to the library root.
        //    After the rescan each is identified on its own; shows that turn out to be the same are then merged
        //    (as seasons) by the same-ID merge below. Nothing else is done to the container itself.
        if (members.Count == 1 && ContainerChildren(dir) is { } kids)
        {
            p.ContainerShows = kids.Select(k => System.IO.Path.GetFileName(k)).ToList();
            p.Tree = BuildTree(dir, 1, d => kids.Contains(d) && opt.Flatten && FolderRuleFor(d) == null
                ? new TreeNode { Action = "show" } : null);
            if (opt.Flatten)
            {
                var parentDir = System.IO.Path.GetDirectoryName(dir)!;
                foreach (var kid in kids)
                {
                    ctx.Source = kid;
                    var name = FlattenName(System.IO.Path.GetFileName(dir), System.IO.Path.GetFileName(kid));
                    Move(p, ctx, kid, System.IO.Path.Combine(parentDir, name), "dirmove", "flatten");
                }

                p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = dir, Note = "if empty after flatten" });
                var leftovers = Directory.GetFiles(dir).Where(f => !IsJunk(f)).Select(System.IO.Path.GetFileName).ToList();
                if (leftovers.Count > 0)
                {
                    p.Warnings.Add($"'{System.IO.Path.GetFileName(dir)}' keeps {leftovers.Count} file(s) ({string.Join(", ", leftovers.Take(3))}), so it stays; delete it by hand afterwards.");
                }

                p.Warnings.Add($"Container folder: its {kids.Count} shows move up and become separate shows. After the library scan, "
                    + "identify each one; shows that turn out to be the same are then combined here as seasons.");
                return p;
            }

            p.Warnings.Add($"This folder holds {kids.Count} separate shows ({string.Join(", ", p.ContainerShows.Take(3))}…). "
                + "Jellyfin treats them as one show; turn on 'Flatten collection folders' to split them.");
        }

        // 1. display title
        AddDisplayOp(p, s, names.Display);

        // 2. season of every episode, per source folder (each folder can carry its own "Season 2" hint)
        var sources = new List<SeasonSource>();
        foreach (var m in members)
        {
            var mDir = m.Path.TrimEnd('/');
            // the season set on this folder first (per path: seasons of one show can share their ids, so an id-keyed
            // override would give them all the same number), then the one set per show
            var folderSeason = FolderRuleFor(mDir) is { Action: "season", Season: int fsn } ? fsn : (int?)null;
            var custom = folderSeason ?? CustomSeason(m);
            var hint = members.Count > 1
                ? SeasonFromName(System.IO.Path.GetFileName(mDir))
                : SeasonFromName(m.Name, System.IO.Path.GetFileName(mDir), m.OriginalTitle);
            var rawEps = episodesBySeries.GetValueOrDefault(m.Id) ?? new List<Episode>();

            // subfolders of this series folder: their season numbers, or "separate show" (moved out)
            var subSeasons = new Dictionary<string, (int? Season, string Source)>(StringComparer.Ordinal);
            var excludedDirs = new List<string>();
            var subs = Directory.GetDirectories(mDir).Where(d => !IsJunk(d) && HasVideosBelow(d)).OrderBy(d => d, StringComparer.Ordinal).ToList();
            // one folder per episode ("Arcane Season 1/S01 E01/"): 2+ subfolders holding a single (non-bonus, non-movie) video each
            var episodeFolderCount = subs.Count(d =>
            {
                var n = System.IO.Path.GetFileName(d).Trim();
                return VideoCount(d) == 1 && !ExtrasLike.IsMatch(n) && !JellyfinExtras.ContainsKey(n) && !MovieLike.IsMatch(n);
            });
            // the show's only video folder, nothing next to it ("Highschool DxD/[Hi10]_Highschool_DxD_[BD_1080p]/"):
            // a release folder, so its videos belong in the show folder itself
            var wrapper = subs.Count == 1 && !Directory.EnumerateFiles(mDir).Any(IsVideo);
            foreach (var sub in subs)
            {
                ctx.Source = sub;
                var inSub = rawEps.Where(e => IsUnder(e.Path, sub)).ToList();
                var fs = FolderSeason(sub, inSub);
                var rule = FolderRuleFor(sub);
                var subName = System.IO.Path.GetFileName(sub).Trim();
                var action = rule?.Action is "show" or "movies" or "extras" or "episode" or "into" or "newshow" or "trash" ? rule.Action
                    : rule != null ? "season"
                    : ExtrasLike.IsMatch(subName) || JellyfinExtras.ContainsKey(subName) ? "extras"
                    : SpecialsName.IsMatch(subName) ? "season" // Specials/ = season 0, stays in the show
                    : VideoCount(sub) == 1 && MovieLike.IsMatch(subName) ? "movies"
                    : VideoCount(sub) == 1 && episodeFolderCount >= 2 ? "episode"
                    : Flat && wrapper && !MovieLike.IsMatch(subName) && !KeptSeason(sub) ? "episode"
                    : Flat && !ExtrasLike.IsMatch(subName) && VideoCount(sub) >= 2 && !KeptSeason(sub) ? "show"
                    : "season";
                string? showTarget = null;
                if (action == "show")
                {
                    showTarget = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(mDir)!, FlattenName(System.IO.Path.GetFileName(mDir), subName));
                    if (string.Equals(showTarget, mDir, StringComparison.OrdinalIgnoreCase))
                    {
                        action = "episode"; // "its own show" would be this very show: merge its videos into it instead
                    }
                }
                subSeasons[sub] = fs;
                p.SeasonFolders.Add(new SeasonFolderInfo
                {
                    Path = sub,
                    VideoCount = Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories).Count(IsVideo),
                    Season = fs.Season,
                    SeasonSource = fs.Source,
                    Action = action,
                });
                if (action is "into" or "newshow" or "trash")
                {
                    // moved by ApplyManualRules below
                }
                else if (action == "show")
                {
                    excludedDirs.Add(sub);
                    Move(p, ctx, sub, showTarget!, "dirmove", "flatten");
                }
                else if (action == "episode")
                {
                    // the videos, subtitles and thumbnails move up into the show folder (specials / OVAs into its
                    // Specials/, OP / ED / PVs into its extras); the emptied folder goes
                    excludedDirs.Add(sub); // renamed on the next Adjust folders, once Jellyfin has rescanned them
                    foreach (var f in Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories).Where(f => !IsJunk(f)).OrderBy(x => x, StringComparer.Ordinal))
                    {
                        var into = MergeDir(mDir, f, subName);
                        var dst = System.IO.Path.Combine(into, System.IO.Path.GetFileName(f));
                        if (File.Exists(dst) || ctx.Taken.Contains(dst))
                        {
                            p.Warnings.Add($"Not moved up, a file with that name is already there: {System.IO.Path.GetRelativePath(mDir, f)}");
                            continue;
                        }

                        if (into != mDir)
                        {
                            MkDirs(p, ctx, into);
                        }

                        Move(p, ctx, f, dst, "move", "flatten");
                    }

                    foreach (var d in Directory.GetDirectories(sub, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                    {
                        p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = d, Note = "if empty after flatten" });
                    }

                    p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = sub, Note = "if empty after flatten" });
                }
                else if (action == "extras")
                {
                    // bonus content (NCOP/NCED, CMs, PVs, menus, trailers): not episodes. Jellyfin shows a show's extras only
                    // from its own folder names (extras/, trailers/, other/ ...), so other names are moved into one of those.
                    excludedDirs.Add(sub);
                    var specials = SpecialsRoot;
                    var target = specials != null
                        ? System.IO.Path.Combine(specials, Safe(System.IO.Path.GetFileName(string.IsNullOrEmpty(p.FinalPath) ? mDir : p.FinalPath)), subName) // out of the library
                        : System.IO.Path.Combine(mDir, ExtrasFolderFor(subName));
                    if (specials != null)
                    {
                        MkDirs(p, ctx, System.IO.Path.GetDirectoryName(target)!);
                    }

                    if (target != sub)
                    {
                        if (!Directory.Exists(target) && !ctx.Taken.Contains(target))
                        {
                            Move(p, ctx, sub, target, "dirmove", "extras");
                        }
                        else
                        {
                            foreach (var f in Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
                            {
                                var dst = System.IO.Path.Combine(target, System.IO.Path.GetRelativePath(sub, f));
                                MkDirs(p, ctx, System.IO.Path.GetDirectoryName(dst)!);
                                Move(p, ctx, f, dst, "move", "extras");
                            }

                            foreach (var d in Directory.GetDirectories(sub, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
                            {
                                p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = d, Note = "merged into extras" });
                            }

                            p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = sub, Note = "merged into extras" });
                        }
                    }
                }
                else if (action == "movies" && moviesRoot != null)
                {
                    // a movie kept in its own subfolder ("5. Shakugan no Shana: The Movie/"): the whole folder goes to Movies
                    excludedDirs.Add(sub);
                    var name = Safe(CleanName(Regex.Replace(subName, @"^\d+\s*[.\-_)]\s*", string.Empty)));
                    Move(p, ctx, sub, System.IO.Path.Combine(moviesRoot, name), "dirmove", "to Movies library");
                }
                else if (action == "movies")
                {
                    p.Warnings.Add("No Movies library found to move videos into.");
                }
            }

            // soundtracks, scans, fonts...: no videos, so not in the panel; with a Specials folder they leave the library too
            if (SpecialsRoot is { } bonusRoot)
            {
                ctx.Source = null;
                foreach (var d in Directory.GetDirectories(mDir).Where(d => !IsJunk(d) && !HasVideosBelow(d)
                    && BonusNoVideo.IsMatch(System.IO.Path.GetFileName(d).Trim())).OrderBy(d => d, StringComparer.Ordinal))
                {
                    var dst = System.IO.Path.Combine(bonusRoot, Safe(System.IO.Path.GetFileName(string.IsNullOrEmpty(p.FinalPath) ? mDir : p.FinalPath)), System.IO.Path.GetFileName(d));
                    if (Directory.Exists(dst) || ctx.Taken.Contains(dst))
                    {
                        p.Warnings.Add($"Not moved to Specials, already there: {System.IO.Path.GetFileName(d)}/");
                        continue;
                    }

                    ctx.Source = d;
                    MkDirs(p, ctx, System.IO.Path.GetDirectoryName(dst)!);
                    Move(p, ctx, d, dst, "dirmove", "to Specials");
                }
            }

            if (p.SeasonFolders.Count < 2 && members.Count == 1 && !p.SeasonFolders.Any(f => f.Action != "season"))
            {
                // (kept: the folder tree shows every subfolder)
            }

            // unnumbered videos directly in the series folder (movies / specials): leave, or move to the Movies library
            var excludedFiles = new HashSet<string>(StringComparer.Ordinal);
            // a show folder holding just one video is usually a movie / OVA, whatever number Jellyfin read from its
            // name ("City Hunter - 357 Magnum" -> S03E57), so it gets the choice too
            var singleVideo = VideoCount(mDir) == 1;
            foreach (var e in rawEps.Where(e => System.IO.Path.GetDirectoryName(e.Path) == mDir && (singleVideo || EpNumber(ctx, e) == null)))
            {
                ctx.Source = e.Path;
                var action = FolderRuleFor(e.Path)?.Action == "movies" ? "movies" : "leave";
                p.LooseVideos.Add(new LooseVideoInfo { Path = e.Path, Action = action });
                if (action == "movies" && moviesRoot != null)
                {
                    excludedFiles.Add(e.Path);
                    var stem = System.IO.Path.GetFileNameWithoutExtension(e.Path);
                    var movieDir = System.IO.Path.Combine(moviesRoot, Safe(CleanName(stem)));
                    MkDir(p, ctx, movieDir);
                    foreach (var f in new[] { e.Path }.Concat(Sidecars(e.Path, Directory.GetFiles(mDir))))
                    {
                        Move(p, ctx, f, System.IO.Path.Combine(movieDir, System.IO.Path.GetFileName(f)), "move", "to Movies library");
                    }
                }
                else if (action == "movies")
                {
                    p.Warnings.Add("No Movies library found to move videos into.");
                }
            }

            ctx.Source = null;

            // moves chosen per folder / file at any depth (first-level folders' other actions are handled above)
            var memberDir = mDir;
            ApplyManualRules(p, ctx, mDir, System.IO.Path.GetFileName(string.IsNullOrEmpty(p.FinalPath) ? mDir : p.FinalPath),
                System.IO.Path.GetDirectoryName(dir)!, moviesRoot, excludedDirs, excludedFiles,
                path => Directory.Exists(path) && System.IO.Path.GetDirectoryName(path) == memberDir
                    && FolderRuleFor(path)?.Action is not ("into" or "newshow" or "trash"));

            var eps = rawEps
                .Where(e => !excludedFiles.Contains(e.Path) && !excludedDirs.Any(d => IsUnder(e.Path, d)))
                .Select(e =>
                {
                    // a season set by hand wins over Jellyfin's guess (which reads "Bleep - 20-21 (Movie)" as season 20):
                    // the file's own, then its show folder's
                    if (FolderRuleFor(e.Path) is { Season: int fileSeason })
                    {
                        return (e, fileSeason);
                    }

                    var sub = subSeasons.Keys.FirstOrDefault(d => IsUnder(e.Path, d));
                    if (sub != null && subSeasons[sub].Season is int fs && subSeasons[sub].Source is "custom" or "name" or "jellyfin")
                    {
                        // a subfolder decides its episodes' season, unless Jellyfin says 2+ for the episode itself
                        return (e, e.ParentIndexNumber is int pn && pn != 1 && subSeasons[sub].Source != "custom" ? pn : fs);
                    }

                    return (e, folderSeason ?? SeasonFor(e, custom, hint).Season);
                })
                .ToList();
            sources.Add(new SeasonSource(m, mDir, eps));

            var unplaced = eps.Select(x => x.e).Where(e => e.ParentIndexNumber is null).ToList();
            p.UnplacedEpisodes += unplaced.Count;
            if (m == s && unplaced.Count > 0)
            {
                (var season, var source) = SeasonFor(unplaced[0], custom, hint);
                p.Season = season;
                p.SeasonSource = source;
            }
        }

        // 2. episodes -> "<series>/<season folder>/<episode name>", merging the other folders of the same show
        // Grouped folders, or a series whose subfolders you numbered, are laid out as "<series>/<season folder>/".
        // File names only change when "Rename episodes" is on.
        var hasFolderRules = sources.Any(src => Config.FolderRules.Any(r => IsUnder(r.Path, src.Dir)));
        if (opt.Episodes || others.Count > 0 || hasFolderRules)
        {
            PlanEpisodes(p, ctx, s, dir, sources, names.Folder, opt.Episodes);
        }

        // 3. series folder rename (after episode moves, which use the old path)
        if (final != dir)
        {
            Move(p, ctx, dir, final, "dirmove");
        }

        // folder tree of the main folder: first-level folders show the action planned above (yours or the suggestion)
        p.Tree = BuildTree(dir, 1, d =>
        {
            var rule = FolderRuleFor(d);
            if (p.SeasonFolders.FirstOrDefault(f => f.Path == d) is { } sf)
            {
                return new TreeNode { Action = sf.Action, Season = sf.Season, Chosen = rule != null, Target = rule?.Target };
            }

            var bonus = SpecialsRoot != null && !HasVideosBelow(d) && BonusNoVideo.IsMatch(System.IO.Path.GetFileName(d).Trim());
            return new TreeNode
            {
                Action = rule?.Action is { } a && a != "leave" ? a : bonus ? "extras" : "stay",
                Chosen = rule != null,
                Season = rule?.Season,
                Target = rule?.Target,
            };
        });

        // 4. tvshow.nfo
        if (opt.Nfo)
        {
            var hasNfo = File.Exists(System.IO.Path.Combine(dir, "tvshow.nfo"));
            if (!SeriesIdProviders.Any(ids.ContainsKey))
            {
                p.Warnings.Add("No NFO: not identified yet (fix the match first)");
            }
            else if (!hasNfo)
            {
                p.Ops.Add(new PlanOp
                {
                    Kind = "nfo",
                    To = System.IO.Path.Combine(final, "tvshow.nfo"),
                    Note = opt.LockNfo ? "locked" : null,
                    Content = NfoXml("tvshow", s, names.Display ?? s.Name ?? string.Empty, ids, opt.LockNfo),
                });
            }
        }

        return p;
    }

    /// <summary>A season was set by hand for this video: on the file itself or on one of its folders.</summary>
    private static bool ExplicitSeason(string path)
    {
        if (FolderRuleFor(path) is { Season: not null })
        {
            return true;
        }

        for (var d = System.IO.Path.GetDirectoryName(path); !string.IsNullOrEmpty(d) && d != "/"; d = System.IO.Path.GetDirectoryName(d))
        {
            if (FolderRuleFor(d) is { Action: "season", Season: not null })
            {
                return true;
            }
        }

        return false;
    }

    private static void PlanEpisodes(ItemPlan p, Ctx ctx, Series s, string dir, List<SeasonSource> sources, string seriesFolder, bool renameFiles)
    {
        var all = sources.SelectMany(x => x.Episodes.Select(e => (x.Dir, e.Episode, e.Season))).ToList();
        // a show whose episodes sit in subfolders (seasons grouped into one folder) keeps season folders even in the
        // "each season its own show" layout - otherwise every season would be poured into the show folder
        var seasonFolders = !Flat || sources.Count > 1
            || all.Any(x => System.IO.Path.GetDirectoryName(x.Episode.Path) != x.Dir && IsUnder(x.Episode.Path, x.Dir));
        var seasonTpl = !seasonFolders ? string.Empty : Or(Config.SeasonFolderTemplate, DefaultSeasonFolder); // empty = episodes directly in the show folder
        var episodeTpl = !seasonFolders ? Or(Config.FlatEpisodeTemplate, "{title} - {episode:00}") : Or(Config.EpisodeTemplate, DefaultEpisodeFile);
        var numbered = all.Where(x => EpNumber(ctx, x.Episode).HasValue && IsUnder(x.Episode.Path, x.Dir)).ToList();
        p.EpisodesSkipped = all.Count - numbered.Count;
        if (p.EpisodesSkipped > 0)
        {
            p.Warnings.Add($"{p.EpisodesSkipped} episode file(s) left as they are: Jellyfin has no episode number for them "
                + "(or they sit outside the series folder).");
        }

        // Safety: several Jellyfin season folders ending up as the same season number, or two files with the same
        // season+episode, would give wrong or colliding names. Leave the episodes of such a show alone.
        // (specials from several sources - OVA series - all belong in season 0: only colliding numbers count there)
        // seasons set by hand (on the file or its folder) are meant: only guessed numbering is checked here
        var mergedSeasons = numbered.Where(x => !ExplicitSeason(x.Episode.Path)).GroupBy(x => x.Season)
            .Where(g => g.Key != 0 && g.Select(x => x.Episode.SeasonId).Distinct().Count() > 1).Select(g => g.Key).ToList();
        var duplicates = numbered.GroupBy(x => (x.Season, EpNumber(ctx, x.Episode))).Count(g => g.Count() > 1);
        if (mergedSeasons.Count > 0 || duplicates > 0)
        {
            p.SeasonConflict = true;
            p.Warnings.Add("Episodes not renamed: the season numbering looks wrong"
                + (mergedSeasons.Count > 0 ? $" (several season folders would all be season {string.Join("/", mergedSeasons)})" : string.Empty)
                + (duplicates > 0 ? $" ({duplicates} season+episode numbers used by more than one file)" : string.Empty)
                + ". Fix the match or set the season per folder; the folder name and NFO can still be applied.");
            return;
        }

        var pad = numbered.Any(x => (x.Episode.IndexNumberEnd ?? EpNumber(ctx, x.Episode)) >= 100) ? "000" : "00";
        var moved = new HashSet<string>(StringComparer.Ordinal);
        var destDirs = new HashSet<string>(StringComparer.Ordinal);
        // season folders with their own title (grouped show): renamed in place to the title, episodes "<title> - 01"
        var titled = new Dictionary<string, (string Title, int Season)>(StringComparer.Ordinal);
        var pendingNfos = new List<PlanOp>();
        var claimedSubs = new HashSet<string>(StringComparer.Ordinal);
        var grouped = GroupedShow(dir);

        foreach (var (srcDir, e, season) in numbered)
        {
            ctx.Source = e.Path;
            var number = EpNumber(ctx, e)!.Value;
            // a number set by hand is one episode (Jellyfin's "20-21" guess from the name doesn't apply to it)
            var end = FolderRuleFor(e.Path)?.Episode == null && e.IndexNumberEnd is int x && x > number ? x : (int?)null;
            var tokens = ItemTokens(s);
            tokens["series"] = seriesFolder;
            tokens["seriesTitle"] = s.Name ?? string.Empty;
            tokens["season"] = season;
            tokens["episode"] = number;
            tokens["episodeEnd"] = end;
            tokens["episodes"] = "E" + number.ToString(pad, CultureInfo.InvariantCulture)
                + (end is int en ? "-E" + en.ToString(pad, CultureInfo.InvariantCulture) : string.Empty);
            // no real title (sources without episode data name it after the show or its file): leave it out of the name
            var epTitle = (e.Name ?? string.Empty).Trim();
            var fileStem = System.IO.Path.GetFileNameWithoutExtension(e.Path);
            if (string.Equals(epTitle, s.Name?.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(epTitle, fileStem, StringComparison.OrdinalIgnoreCase)
                || string.Equals(epTitle, s.OriginalTitle?.Trim(), StringComparison.OrdinalIgnoreCase)
                || Regex.IsMatch(epTitle, @"^(episode|ep\.?|第)\s*\d+\s*(話)?$", RegexOptions.IgnoreCase))
            {
                epTitle = string.Empty;
            }

            // very long titles (several segment titles joined) would make the file name too long for the file system
            if (epTitle.Length > 80)
            {
                var cut = epTitle.LastIndexOf(' ', 80);
                epTitle = epTitle[..(cut > 40 ? cut : 80)].TrimEnd(' ', '+', '/', '／', '-', ',', '&') + "…";
            }

            tokens["episodeTitle"] = epTitle;
            // a merged folder's Jellyfin season title is just its folder name, so only use it inside the main folder
            var seasonTitle = srcDir == dir ? SeasonTitle(e) : string.Empty;
            // Jellyfin names a season after its folder when it can't read one ("Himouto! Umaru-chan - Season 2"): not a title
            if (seasonTitle == System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(e.Path)))
            {
                seasonTitle = string.Empty;
            }

            tokens["seasonTitle"] = seasonTitle;
            var stem = System.IO.Path.GetFileNameWithoutExtension(e.Path);

            // season 0 is always "Specials" (Jellyfin's name for it), whatever the season folder template says
            var seasonName = string.IsNullOrWhiteSpace(seasonTpl) ? string.Empty : season == 0 ? "Specials" : Safe(Render(seasonTpl, tokens));
            var seasonDir = seasonName.Length == 0 ? dir : System.IO.Path.Combine(dir, seasonName);
            var epTpl = episodeTpl;
            var top = IsUnder(e.Path, dir) && System.IO.Path.GetDirectoryName(e.Path) != dir
                ? System.IO.Path.Combine(dir, System.IO.Path.GetRelativePath(dir, e.Path).Split('/')[0]) : null;
            // grouped show: every season folder you kept has a title - yours, else its current folder name (never "Season N")
            var own = top == null ? null
                : FolderRuleFor(top)?.Title is { Length: > 0 } typed ? typed
                : grouped && KeptSeason(top) ? OldShowTitle(top) ?? OrderPrefix.Replace(System.IO.Path.GetFileName(top), string.Empty).Trim()
                : null;
            if (seasonFolders && top != null && !string.IsNullOrEmpty(own))
            {
                // stays in its folder (renamed after the loop); its episodes are named after the season's own title
                titled[top] = (own, season);
                seasonDir = System.IO.Path.GetDirectoryName(e.Path)!;
                tokens["title"] = own;
                epTpl = Or(Config.FlatEpisodeTemplate, "{title} - {episode:00}");
            }

            destDirs.Add(seasonDir);
            var newStem = renameFiles ? Safe(Render(epTpl, tokens)) : stem;
            if (newStem.Length == 0)
            {
                continue;
            }

            var oldDir = System.IO.Path.GetDirectoryName(e.Path)!;
            // Jellyfin couldn't read this episode's number (or read another): tell it with an episode NFO next to the video
            var nfoAt = System.IO.Path.Combine(seasonDir, newStem + ".nfo");
            // (also when only moving: Jellyfin reads the number as soon as the file lands in its season folder)
            var oldNfo = System.IO.Path.Combine(oldDir, stem + ".nfo");
            if ((e.IndexNumber != number || (e.ParentIndexNumber ?? season) != season) && !ctx.Taken.Contains(nfoAt))
            {
                if (!File.Exists(oldNfo) && !File.Exists(nfoAt))
                {
                    ctx.Taken.Add(nfoAt);
                    // written after the video's own move below (nfo ops run in order)
                    pendingNfos.Add(new PlanOp { Kind = "nfo", To = nfoAt, Note = $"S{season}E{number}", Content = EpisodeNfo(season, number, end), Source = e.Path });
                }
                else if (File.Exists(oldNfo) && FixedEpisodeNfo(oldNfo, season, number, end) is { } fixedNfo)
                {
                    // its own NFO (moved along with it) says another number: corrected after the move
                    pendingNfos.Add(new PlanOp { Kind = "nfo", To = nfoAt, Note = $"S{season}E{number} (fixed)", Content = fixedNfo, Source = e.Path });
                }
            }

            if (oldDir == seasonDir && stem == newStem)
            {
                p.Ops.AddRange(pendingNfos);
                pendingNfos.Clear();
                continue; // already tidy
            }

            MkDir(p, ctx, seasonDir);
            var files = new List<string> { e.Path };
            files.AddRange(Sidecars(e.Path, Directory.GetFiles(oldDir)));
            foreach (var f in files)
            {
                var dst = System.IO.Path.Combine(seasonDir, newStem + System.IO.Path.GetFileName(f).Substring(stem.Length));
                if (Move(p, ctx, f, dst, "move"))
                {
                    moved.Add(f);
                }
            }

            // subtitles named after another release ("…H.264-EniaHD.ass" next to "…HEVC-TEPES.mkv"): matched by the
            // episode number, only when exactly one video in that folder has it; their language tag (.sc / .en) stays
            var sameNumber = numbered.Count(x => System.IO.Path.GetDirectoryName(x.Episode.Path) == oldDir && EpNumber(ctx, x.Episode) == number && x.Season == season);
            if (sameNumber == 1)
            {
                foreach (var sub in Directory.GetFiles(oldDir).Where(f => SubExt.Contains(System.IO.Path.GetExtension(f)) && !IsJunk(f)
                    && !files.Contains(f) && !claimedSubs.Contains(f) && !moved.Contains(f)).OrderBy(f => f, StringComparer.Ordinal))
                {
                    var (subSeason, subEpisode) = SubtitleEpisode(sub);
                    if (subEpisode != number || (subSeason is int ss && ss != season))
                    {
                        continue;
                    }

                    claimedSubs.Add(sub);
                    var dst = System.IO.Path.Combine(seasonDir, newStem + SubtitleTag(sub) + System.IO.Path.GetExtension(sub));
                    if (Move(p, ctx, sub, dst, "move", "subtitle by episode number"))
                    {
                        moved.Add(sub);
                    }
                }
            }

            p.Ops.AddRange(pendingNfos);
            pendingNfos.Clear();
        }

        ctx.Source = null;

        // folders that end up completely empty are removed, including merged series folders (undo recreates them)
        foreach (var src in sources)
        {
            var candidates = Directory.GetDirectories(src.Dir, "*", SearchOption.AllDirectories).ToList();
            if (src.Dir != dir)
            {
                candidates.Add(src.Dir);
            }

            foreach (var sub in candidates.OrderByDescending(d => d.Length))
            {
                var isDestination = destDirs.Any(d => d == sub || IsUnder(d, sub));
                var leftovers = Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories).Where(f => !moved.Contains(f));
                if (!isDestination && !leftovers.Any() && !ctx.Taken.Contains(sub))
                {
                    p.Ops.Add(new PlanOp { Source = ctx.Source, Kind = "rmdir", To = sub, Note = "empty after moves" });
                }
            }
        }

        foreach (var other in sources.Where(x => x.Dir != dir))
        {
            var left = Directory.EnumerateFiles(other.Dir, "*", SearchOption.AllDirectories).Count(f => !moved.Contains(f));
            if (left > 0)
            {
                p.Warnings.Add($"'{System.IO.Path.GetFileName(other.Dir)}' keeps {left} other file(s) (artwork, extras...), so that folder stays.");
            }
        }

        // titled season folders: renamed to their title (after the episode renames inside them), plus a season.nfo
        // with the season number - a titled folder has no "Season N" for Jellyfin to read the order from
        if (renameFiles)
        {
            foreach (var (folder, info) in titled.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                // "2. Himouto! Umaru-chan S": the leading number is the season Jellyfin reads (and sorts the folders on disk)
                ctx.Source = folder;
                var bin = System.IO.Path.Combine(TrashDir, $"{Safe(System.IO.Path.GetFileName(folder))}-{DateTime.UtcNow:yyyyMMddHHmmss}");
                // its leftover tvshow.nfo (it used to be a show) would let Jellyfin take it for a separate show again
                var oldShow = System.IO.Path.Combine(folder, "tvshow.nfo");
                if (File.Exists(oldShow))
                {
                    MkDirs(p, ctx, bin);
                    Move(p, ctx, oldShow, System.IO.Path.Combine(bin, "tvshow.nfo"), "move", "old show NFO");
                }

                // a season.nfo with another title is replaced (the old one goes to the trash too)
                var oldSeason = System.IO.Path.Combine(folder, "season.nfo");
                var writeSeason = !File.Exists(oldSeason);
                if (!writeSeason && NfoTitle(oldSeason) != info.Title)
                {
                    MkDirs(p, ctx, bin);
                    Move(p, ctx, oldSeason, System.IO.Path.Combine(bin, "season.nfo"), "move", "old season NFO");
                    writeSeason = true;
                }

                var named = System.IO.Path.Combine(dir, Safe($"{info.Season}. {OrderPrefix.Replace(info.Title, string.Empty)}"));
                if (named != folder)
                {
                    Move(p, ctx, folder, named, "dirmove");
                }

                if (writeSeason)
                {
                    var nfo = System.IO.Path.Combine(named, "season.nfo");
                    p.Ops.Add(new PlanOp { Kind = "nfo", To = nfo, Note = "season " + info.Season, Content = SeasonNfo(info.Title, info.Season), Source = folder });
                }
            }

            ctx.Source = null;
        }
    }

    // ------------------------------------------------------------------ NFO
    private static string NfoXml(string root, BaseItem item, string title, Dictionary<string, string> ids, bool lockData)
    {
        var x = new XElement(root, new XElement("title", title));
        if (!string.IsNullOrEmpty(item.OriginalTitle))
        {
            x.Add(new XElement("originaltitle", item.OriginalTitle));
        }

        if (!string.IsNullOrEmpty(item.ForcedSortName))
        {
            x.Add(new XElement("sorttitle", item.ForcedSortName));
        }

        if (!string.IsNullOrEmpty(item.Tagline))
        {
            x.Add(new XElement("tagline", item.Tagline));
        }

        if (item.ProductionYear is int y)
        {
            x.Add(new XElement("year", y));
        }

        if (!string.IsNullOrEmpty(item.Overview))
        {
            x.Add(new XElement("plot", item.Overview));
        }

        // the rest of the picked source's metadata, so the NFO alone rebuilds the item (Jellyfin reads these tags back)
        if (item.CommunityRating is float rating)
        {
            x.Add(new XElement("rating", rating.ToString("0.#", CultureInfo.InvariantCulture)));
        }

        if (!string.IsNullOrEmpty(item.OfficialRating))
        {
            x.Add(new XElement("mpaa", item.OfficialRating));
        }

        if (item.PremiereDate is DateTime premiered)
        {
            x.Add(new XElement("premiered", premiered.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        if (item.EndDate is DateTime ended)
        {
            x.Add(new XElement("enddate", ended.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        if (item is Series { Status: { } status })
        {
            x.Add(new XElement("status", status.ToString()));
        }

        foreach (var g in item.Genres ?? Array.Empty<string>())
        {
            x.Add(new XElement("genre", g));
        }

        foreach (var s in item.Studios ?? Array.Empty<string>())
        {
            x.Add(new XElement("studio", s));
        }

        foreach (var t in item.Tags ?? Array.Empty<string>())
        {
            x.Add(new XElement("tag", t));
        }

        if (lockData)
        {
            x.Add(new XElement("lockdata", "true"));
        }

        var first = true;
        ids = CanonicalIds(ids);

        // every id goes in (TvRage, AniSearch, Kitsu...): a show re-created from this NFO (renamed folder = new item)
        // must come back with the same ids, or it no longer matches its verified mark
        var order = new[] { "Tmdb", "Tvdb", "Imdb", "AniList", "AniDB" };
        foreach (var provider in order.Concat(ids.Keys.Where(k => k != "TmdbCollection" && !order.Contains(k)).OrderBy(k => k, StringComparer.Ordinal)))
        {
            if (ids.TryGetValue(provider, out var v))
            {
                var uid = new XElement("uniqueid", new XAttribute("type", provider.ToLowerInvariant()), v);
                if (first && provider is "Tmdb" or "Tvdb" or "Imdb")
                {
                    uid.Add(new XAttribute("default", "true"));
                    first = false;
                }

                x.Add(uid);
                if (provider is "Tmdb" or "Tvdb" or "Imdb")
                {
                    x.Add(new XElement(provider.ToLowerInvariant() + "id", v));
                }
            }
        }

        if (ids.TryGetValue("TmdbCollection", out var coll))
        {
            x.Add(new XElement("tmdbcollectionid", coll));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), x).Declaration + "\n" + x + "\n";
    }

    // ------------------------------------------------------------------ per-folder rules inside a series
    private static FolderRule? FolderRuleFor(string path) => Config.FolderRules.FirstOrDefault(r => r.Path == path);

    /// <summary>"Delete": where it goes - "_curator_trash" next to the library folder (same drive, so instant; undo brings it back).</summary>
    private static string TrashFor(string path, string libraryRoot)
    {
        var drive = System.IO.Path.GetDirectoryName(libraryRoot.TrimEnd('/')) ?? libraryRoot;
        return System.IO.Path.Combine(drive, "_curator_trash", System.IO.Path.GetRelativePath(drive, path));
    }

    /// <summary>A group folder (the curator's index): only groups shows / movies, no metadata of its own.</summary>
    private static bool IsGroupFolder(string dir) => FolderRuleFor(dir)?.Action == "group";

    private static readonly HashSet<string> MetaExt = new(StringComparer.OrdinalIgnoreCase) { ".nfo", ".jpg", ".jpeg", ".png", ".webp", ".svg", ".gif", ".tbn" };

    /// <summary>
    /// Group folder: its own NFO / artwork go to the curator's trash (Jellyfin must not see a show there), and each
    /// subfolder becomes a show of its own: named by its title (yours, else its old show NFO's name, else the folder
    /// name without a "1." order prefix - which Jellyfin would read as a season number), its season.nfo removed.
    /// </summary>
    private static void PlanGroupFolder(ItemPlan p, Ctx ctx, string dir)
    {
        p.GroupFolder = true;
        var meta = Directory.GetFiles(dir).Where(f => !IsJunk(f) && MetaExt.Contains(System.IO.Path.GetExtension(f))).OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (meta.Count == 0)
        {
            return;
        }

        var bin = System.IO.Path.Combine(TrashDir, $"{Safe(System.IO.Path.GetFileName(dir))}-group-{DateTime.UtcNow:yyyyMMddHHmmss}");
        MkDirs(p, ctx, bin);
        foreach (var f in meta)
        {
            Move(p, ctx, f, System.IO.Path.Combine(bin, System.IO.Path.GetFileName(f)), "move", "group folder");
        }
    }

    /// <summary>
    /// Split a show into shows: each subfolder with videos moves to the library root, named by its title (yours, else its
    /// old show NFO's name, else the folder name without a "1." prefix), its season.nfo to the trash; the parent's own
    /// NFO / artwork go to the trash and the emptied parent folder is removed. Identify each afterwards.
    /// </summary>
    private static void PlanSplit(ItemPlan p, Ctx ctx, string dir)
    {
        var root = System.IO.Path.GetDirectoryName(dir)!;
        var bin = System.IO.Path.Combine(TrashDir, $"{Safe(System.IO.Path.GetFileName(dir))}-split-{DateTime.UtcNow:yyyyMMddHHmmss}");
        var children = Directory.GetDirectories(dir).Where(d => !IsJunk(d) && HasVideosBelow(d)).OrderBy(d => d, StringComparer.Ordinal).ToList();
        var titles = children.ToDictionary(c => c, c => Safe(FolderRuleFor(c)?.Title is { Length: > 0 } typed ? typed
            : OldShowTitle(c) ?? OrderPrefix.Replace(System.IO.Path.GetFileName(c), string.Empty).Trim()), StringComparer.Ordinal);

        // a show named like the folder itself ("Himouto! Umaru-chan"): the folder steps aside first
        var from = dir;
        if (titles.Values.Any(x => System.IO.Path.Combine(root, x) == dir))
        {
            from = dir + " (splitting)";
            ctx.Source = dir;
            Move(p, ctx, dir, from, "dirmove", "split");
            ctx.Taken.Remove(dir);
        }

        foreach (var child in children)
        {
            ctx.Source = child;
            var now = System.IO.Path.Combine(from, System.IO.Path.GetFileName(child));
            if (File.Exists(System.IO.Path.Combine(child, "season.nfo")))
            {
                var childBin = System.IO.Path.Combine(bin, Safe(System.IO.Path.GetFileName(child)));
                MkDirs(p, ctx, childBin);
                Move(p, ctx, System.IO.Path.Combine(now, "season.nfo"), System.IO.Path.Combine(childBin, "season.nfo"), "move", "split");
            }

            var target = System.IO.Path.Combine(root, titles[child]);
            if (target == dir)
            {
                // free again once the folder stepped aside (Move would see it as taken now)
                ctx.Taken.Add(target);
                p.Ops.Add(new PlanOp { Kind = "dirmove", From = now, To = target, Note = "split", Source = child });
            }
            else
            {
                Move(p, ctx, now, target, "dirmove", "split");
            }
        }

        ctx.Source = dir;
        var meta = Directory.GetFiles(dir).Where(f => !IsJunk(f) && MetaExt.Contains(System.IO.Path.GetExtension(f))).ToList();
        if (meta.Count > 0)
        {
            MkDirs(p, ctx, bin);
            foreach (var f in meta)
            {
                Move(p, ctx, System.IO.Path.Combine(from, System.IO.Path.GetFileName(f)), System.IO.Path.Combine(bin, System.IO.Path.GetFileName(f)), "move", "split");
            }
        }

        p.Ops.Add(new PlanOp { Source = dir, Kind = "rmdir", To = from, Note = "if empty after flatten" });
        ctx.Source = null;
        p.Tree = BuildTree(dir, 1, null);
        p.Warnings.Add("Split into shows: on 📁 Move folders each subfolder becomes a show of its own in the library. After the scan, identify each one and "
            + "put them in one collection (📚 Add to collection) - the curator then shows them together in one frame.");
    }

    /// <summary>"Each season its own show" layout, but this folder holds season folders you chose to keep (grouped show).</summary>
    private static bool GroupedShow(string dir) =>
        Flat && Directory.GetDirectories(dir).Any(KeptSeason);

    /// <summary>A season folder kept inside its show: you chose Stay, or it has a season.nfo (written by ✏ Rename).</summary>
    private static bool KeptSeason(string dir) =>
        FolderRuleFor(dir) is { Action: "season" } || (FolderRuleFor(dir) == null && File.Exists(System.IO.Path.Combine(dir, "season.nfo")));

    /// <summary>The name in a season folder's leftover tvshow.nfo (from when it was a show of its own): its exact title.</summary>
    private static string? OldShowTitle(string dir)
    {
        var f = System.IO.Path.Combine(dir, "tvshow.nfo");
        if (!File.Exists(f))
        {
            return null;
        }

        try
        {
            var x = XDocument.Load(f).Root;
            var name = x?.Element("originaltitle")?.Value?.Trim();
            return string.IsNullOrEmpty(name) ? x?.Element("title")?.Value?.Trim() : name;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? NfoTitle(string file)
    {
        try
        {
            return File.Exists(file) ? XDocument.Load(file).Root?.Element("title")?.Value?.Trim() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static readonly Regex SubLang = new(@"\.(?<t>[A-Za-z]{2,3}(?:[-_][A-Za-z]{2,4})?|forced|sdh|default)$", RegexOptions.IgnoreCase);

    /// <summary>A subtitle's language / flag tag(s) at the end of its name (".sc", ".en", ".zh-Hans", ".forced"), kept on rename.</summary>
    private static string SubtitleTag(string file)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(file);
        var tags = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            var m = SubLang.Match(stem);
            if (!m.Success)
            {
                break;
            }

            tags.Insert(0, "." + m.Groups["t"].Value);
            stem = stem.Substring(0, m.Index);
        }

        return string.Concat(tags);
    }

    /// <summary>Season / episode a subtitle file is for, read from its name ("S01E01", "- 01").</summary>
    private static (int? Season, int? Episode) SubtitleEpisode(string file)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(file);
        var se = Regex.Match(name, @"\bS(?<s>\d{1,2})\s*E(?<e>\d{1,4})(?!\d)", RegexOptions.IgnoreCase);
        if (se.Success)
        {
            return (int.Parse(se.Groups["s"].Value, CultureInfo.InvariantCulture), int.Parse(se.Groups["e"].Value, CultureInfo.InvariantCulture));
        }

        var stem = name.Substring(0, name.Length - SubtitleTag(file).Length);
        var clean = CleanSpaces(Regex.Replace(EpNoise.Replace(stem, " "), @"[._]+", " "));
        var m = TrailingEpisode.Match(clean);
        if (!m.Success)
        {
            m = EpMarker.Match(clean);
        }

        return m.Success && int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? (null, n) : (null, null);
    }

    /// <summary>An episode NFO with just its season / episode number (the rest still comes from the metadata source).</summary>
    /// <summary>
    /// An episode NFO with the right season / episode, keeping the rest of it (title, plot...); null when it already says
    /// so. One that can't be read is replaced by a plain numbering NFO.
    /// </summary>
    private static string? FixedEpisodeNfo(string path, int season, int episode, int? episodeEnd)
    {
        try
        {
            var doc = XDocument.Load(path);
            var root = doc.Root;
            if (root == null)
            {
                return EpisodeNfo(season, episode, episodeEnd);
            }

            string? Get(string n) => root.Element(n)?.Value.Trim();
            if (Get("season") == season.ToString(CultureInfo.InvariantCulture) && Get("episode") == episode.ToString(CultureInfo.InvariantCulture))
            {
                return null;
            }

            root.SetElementValue("season", season);
            root.SetElementValue("episode", episode);
            root.SetElementValue("episodenumberend", episodeEnd);
            return (doc.Declaration?.ToString() + "\n" + root).TrimStart('\n');
        }
        catch (Exception)
        {
            return EpisodeNfo(season, episode, episodeEnd);
        }
    }

    private static string EpisodeNfo(int season, int episode, int? episodeEnd) =>
        new XDocument(new XElement("episodedetails",
            new XElement("season", season),
            new XElement("episode", episode),
            episodeEnd is int en ? new XElement("episodenumberend", en) : null)).ToString();

    /// <summary>A season folder's season.nfo: its number (for the order) and title, locked.</summary>
    private static string SeasonNfo(string title, int? season) =>
        new XDocument(new XElement("season",
            new XElement("title", title),
            season is int n ? new XElement("seasonnumber", n) : null,
            new XElement("lockdata", "true"))).ToString();

    /// <summary>A folder that exists, or a new one whose parent exists ("group into new folder").</summary>
    private static bool NewOrExistingDir(string path) =>
        Directory.Exists(path) || (System.IO.Path.GetDirectoryName(path) is { } parent && Directory.Exists(parent));

    /// <summary>
    /// After a move: your choices for things inside the moved folder move with it (season / episode numbers...); the
    /// moved item's own one-off move is done, so it's cleared - except "group with", which becomes an explicit Stay so the
    /// folder isn't split out of its new show again.
    /// </summary>
    private static bool FollowMove(PlanOp op)
    {
        if (string.IsNullOrEmpty(op.From) || string.IsNullOrEmpty(op.To))
        {
            return false;
        }

        var changed = false;
        foreach (var r in Config.FolderRules.ToList())
        {
            if (r.Path == op.From)
            {
                if (op.Note == "group with")
                {
                    // it becomes a season of the group (Jellyfin: folders inside a show are its seasons), titled after the show it was
                    Config.FolderRules.Remove(r);
                    Config.FolderRules.RemoveAll(x => x.Path == op.To);
                    Config.FolderRules.Add(new FolderRule { Path = op.To, Action = "season", Season = r.Season, Episode = r.Episode, Title = r.Title });

                }
                else if (op.Note is "flatten" or "to Specials" or "to Movies library" or "to trash" or "extras" or "merged into extras" or "split" or "new show")
                {
                    Config.FolderRules.Remove(r); // its one-off move is done
                }
                else
                {
                    r.Path = op.To; // just renamed (Rename files): the choices (Stay, S#, title, E#) go with it
                }

                changed = true;
            }
            else if (IsUnder(r.Path, op.From))
            {
                r.Path = op.To + r.Path.Substring(op.From.Length);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// The item now: by id, else by its path - followed through the moves / renames logged since (an earlier job in the
    /// queue may have renamed it) - waiting up to ~2 minutes for Jellyfin to list it at that path.
    /// </summary>
    public async Task<BaseItem?> FindItem(string? id, string? path, CancellationToken ct)
    {
        if (Guid.TryParse(id, out var g) && _library.GetItemById(g) is { } byId && (string.IsNullOrEmpty(byId.Path) || Directory.Exists(byId.Path) || File.Exists(byId.Path)))
        {
            return byId;
        }

        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var now = FollowMoves(path.TrimEnd('/'));
        if (!Directory.Exists(now) && !File.Exists(now))
        {
            return null;
        }

        _monitor.ReportFileSystemChanged(now);
        for (var i = 0; i < 60; i++)
        {
            if (_library.FindByPath(now, null) is { } byPath && !byPath.IsVirtualItem)
            {
                return byPath;
            }

            await Task.Delay(2000, ct).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>Where a path is now, after the folder changes in the history (oldest first; undone ones skipped).</summary>
    private static string FollowMoves(string path)
    {
        if (!Directory.Exists(LogDir))
        {
            return path;
        }

        foreach (var log in Directory.GetFiles(LogDir, "apply-*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            List<PlanOp>? ops;
            try
            {
                ops = JsonSerializer.Deserialize<List<PlanOp>>(File.ReadAllText(log));
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var op in ops ?? new List<PlanOp>())
            {
                if (op.Kind is not ("move" or "dirmove") || string.IsNullOrEmpty(op.From))
                {
                    continue;
                }

                if (path == op.From)
                {
                    path = op.To;
                }
                else if (IsUnder(path, op.From))
                {
                    path = op.To + path.Substring(op.From.Length);
                }
            }
        }

        return path;
    }

    /// <summary>
    /// After folder changes (with "tell Jellyfin right away" on): wait until Jellyfin lists the moved / renamed shows and
    /// movies at their new paths, so the next queued job and the reloaded list see the new state (up to ~2 minutes).
    /// </summary>
    private async Task WaitForJellyfin(IEnumerable<PlanOp> done, Action<int, int, string>? report)
    {
        if (!Config.ScanAfterChanges)
        {
            return;
        }

        var roots = LibraryRoots();
        var targets = done
            .Where(o => o.Kind is "dirmove" or "move" && !string.IsNullOrEmpty(o.To) && roots.Contains(System.IO.Path.GetDirectoryName(o.To) ?? string.Empty)
                || (o.Kind == "move" && IsVideo(o.To) && roots.Any(r => IsUnder(o.To, r)) && o.Note == "to Movies library"))
            .Select(o => o.To)
            .Where(p => Directory.Exists(p) || File.Exists(p))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (targets.Count == 0)
        {
            return;
        }

        // a movie's item path is its video file, not its folder: a folder counts once Jellyfin lists it or a video in it
        bool Listed(string p) => _library.FindByPath(p, null) is not null
            || (Directory.Exists(p) && Directory.EnumerateFiles(p).Where(IsVideo).Any(f => _library.FindByPath(f, false) is not null));

        for (var i = 0; i < 60; i++)
        {
            var missing = targets.Count(p => !Listed(p));
            if (missing == 0)
            {
                return;
            }

            report?.Invoke(targets.Count - missing, targets.Count, $"waiting for Jellyfin to pick up {missing} folder(s)…");
            await Task.Delay(2000).ConfigureAwait(false);
        }

        _logger.LogWarning("Curator: Jellyfin hasn't listed all moved folders yet (gave up waiting after 2 minutes)");
    }

    private static readonly Regex OrderPrefix = new(@"^\d+\s*[.\-_)]\s*");

    /// <summary>
    /// The moves you chose per folder / file inside <paramref name="itemDir"/> (any depth), like moving them by hand:
    /// up one level, to the library root as its own show, into another show ("group with"), to Specials, to Movies.
    /// Paths inside something that already moves are skipped (they travel with it).
    /// </summary>
    private static void ApplyManualRules(ItemPlan p, Ctx ctx, string itemDir, string ownerName, string libraryRoot, string? moviesRoot,
        List<string> excludedDirs, HashSet<string> excludedFiles, Func<string, bool> handledElsewhere)
    {
        var rules = Config.FolderRules
            .Where(r => IsUnder(r.Path, itemDir) && r.Action is "up" or "extras" or "movies" or "show" or "into" or "trash" or "newshow")
            .Where(r => !handledElsewhere(r.Path) && !excludedFiles.Contains(r.Path) && (Directory.Exists(r.Path) || File.Exists(r.Path)))
            .OrderBy(r => r.Path.Length)
            .ToList();
        foreach (var r in rules)
        {
            ctx.Source = r.Path;
            if (excludedDirs.Any(d => IsUnder(r.Path, d)))
            {
                continue; // moves along with a folder above it
            }

            var isDir = Directory.Exists(r.Path);
            var name = System.IO.Path.GetFileName(r.Path);
            var parent = System.IO.Path.GetDirectoryName(r.Path)!;
            var specials = SpecialsRoot;
            string? dst = r.Action switch
            {
                "up" => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(parent)!, name),
                "trash" => TrashFor(r.Path, libraryRoot),
                "newshow" => string.IsNullOrEmpty(r.Target) || !NewOrExistingDir(r.Target) ? null : System.IO.Path.Combine(r.Target, name),
                "show" => System.IO.Path.Combine(libraryRoot, name),
                "into" => string.IsNullOrEmpty(r.Target) || !NewOrExistingDir(r.Target) || IsUnder(r.Target, r.Path) ? null
                    : System.IO.Path.Combine(r.Target, name),
                "extras" => specials != null
                    ? System.IO.Path.Combine(specials, Safe(ownerName), System.IO.Path.GetRelativePath(itemDir, r.Path))
                    : System.IO.Path.Combine(itemDir, "extras", name),
                "movies" => moviesRoot == null ? null
                    : isDir ? System.IO.Path.Combine(moviesRoot, Safe(CleanName(OrderPrefix.Replace(name, string.Empty))))
                    : System.IO.Path.Combine(moviesRoot, Safe(CleanName(System.IO.Path.GetFileNameWithoutExtension(name))), name),
                _ => null,
            };
            if (dst == null)
            {
                p.Warnings.Add($"Can't apply \"{r.Action}\" to {name}: " + (r.Action == "movies" ? "no Movies library" : "the target folder is missing"));
                continue;
            }

            var note = r.Action switch
            {
                "up" or "show" => "flatten",
                "into" => "group with",
                "trash" => "to trash",
                "newshow" => "new show",
                "extras" => specials != null ? "to Specials" : "extras",
                _ => "to Movies library",
            };
            MkDirs(p, ctx, System.IO.Path.GetDirectoryName(dst)!);
            if (isDir)
            {
                if (Move(p, ctx, r.Path, dst, "dirmove", note))
                {
                    excludedDirs.Add(r.Path);
                }
            }
            else
            {
                var dstDir = System.IO.Path.GetDirectoryName(dst)!;
                foreach (var f in new[] { r.Path }.Concat(Sidecars(r.Path, Directory.GetFiles(parent))))
                {
                    Move(p, ctx, f, System.IO.Path.Combine(dstDir, System.IO.Path.GetFileName(f)), "move", note);
                }

                excludedFiles.Add(r.Path);
            }
        }

        ctx.Source = null;
    }

    /// <summary>The subfolders of <paramref name="dir"/> (any depth, up to 4 levels) with what happens to each.</summary>
    private static List<TreeNode> BuildTree(string dir, int depth, Func<string, TreeNode?>? firstLevel)
    {
        var nodes = new List<TreeNode>();
        if (depth > 4)
        {
            return nodes;
        }

        foreach (var d in Directory.GetDirectories(dir).Where(d => !IsJunk(d)).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var node = firstLevel?.Invoke(d);
            if (node == null)
            {
                var rule = FolderRuleFor(d);
                node = new TreeNode
                {
                    Action = rule?.Action is { } a && a != "leave" ? a : "stay",
                    Chosen = rule != null,
                    Season = rule?.Season,
                    Target = rule?.Target,
                };
            }

            node.Title ??= FolderRuleFor(d)?.Title;
            node.Path = d;
            node.Name = System.IO.Path.GetFileName(d);
            node.Depth = depth;
            node.VideoCount = VideoCount(d);
            node.Children = BuildTree(d, depth + 1, null);
            nodes.Add(node);
        }

        return nodes;
    }

    /// <summary>"📂 Open": a folder's subfolders and videos, with each one's action and episode number.</summary>
    public List<FolderEntry> ListFolder(string path)
    {
        path = path.TrimEnd('/');
        if (!LibraryRoots().Any(r => path == r || IsUnder(path, r)) || !Directory.Exists(path))
        {
            return new List<FolderEntry>();
        }

        var list = new List<FolderEntry>();
        foreach (var d in Directory.GetDirectories(path).Where(d => !IsJunk(d)).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var rule = FolderRuleFor(d);
            list.Add(new FolderEntry
            {
                Path = d, Name = System.IO.Path.GetFileName(d), IsDir = true, VideoCount = VideoCount(d),
                Action = rule?.Action is { } a && a != "leave" ? a : "stay", Chosen = rule != null, Target = rule?.Target,
            });
        }

        var files = Directory.GetFiles(path).Where(f => !IsJunk(f) && IsVideo(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var items = files.ToDictionary(f => f, f => _library.FindByPath(f, false), StringComparer.Ordinal);
        var ctx = new Ctx();
        FillEpisodeNumbers(ctx, items.Values.OfType<Episode>());
        foreach (var f in files)
        {
            var rule = FolderRuleFor(f);
            var item = items[f];
            var e = new FolderEntry
            {
                Path = f, Name = System.IO.Path.GetFileName(f), VideoCount = 1,
                Action = rule?.Action is { } a && a != "leave" ? a : "stay", Chosen = rule != null && rule.Action != "leave", Target = rule?.Target,
                ItemId = item?.Id.ToString("N"),
                ItemType = item?.GetType().Name,
            };
            if (rule?.Episode is int own)
            {
                (e.Episode, e.EpisodeSource) = (own, "custom");
            }
            else if (item is Episode ep && ep.IndexNumber is int jf)
            {
                (e.Episode, e.EpisodeSource) = (jf, "jellyfin");
            }
            else if (ctx.EpNo.TryGetValue(f, out var parsed))
            {
                (e.Episode, e.EpisodeSource) = (parsed, "name");
            }

            list.Add(e);
        }

        return list;
    }

    /// <summary>Save what to do with a subfolder (season number / separate show) or a loose video (Movies library).</summary>
    public bool SetFolderRule(string path, string action, int? season, int? episode = null, string? target = null, string? title = null)
    {
        path = path.TrimEnd('/');
        var roots = LibraryRoots();
        if (!roots.Any(r => IsUnder(path, r)) || !(Directory.Exists(path) || File.Exists(path)))
        {
            return false;
        }

        target = target?.TrimEnd('/');
        if (action is "into" or "newshow" && (string.IsNullOrEmpty(target) || !NewOrExistingDir(target) || !roots.Any(r => IsUnder(target, r))
            || target == path || IsUnder(target, path)))
        {
            return false;
        }

        Config.FolderRules.RemoveAll(r => r.Path == path);
        // "season" / "stay" is kept even without a number: it overrides an automatic suggestion ("separate show", "movie" ...)
        var automatic = (action == "leave" && episode == null) || action == "auto";
        if (!automatic)
        {
            Config.FolderRules.Add(new FolderRule
            {
                Path = path, Action = action == "stay" ? "season" : action, Season = season, Episode = episode,
                Target = action is "into" or "newshow" ? target : null,
                Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            });
        }

        Plugin.Instance!.SaveConfiguration();
        return true;
    }

    /// <summary>Season of a subfolder: your number, else Jellyfin's when it isn't 1, else a number in its name, else Jellyfin's 1.</summary>
    private static (int? Season, string Source) FolderSeason(string sub, IEnumerable<Episode> inSub)
    {
        if (FolderRuleFor(sub)?.Season is int custom)
        {
            return (custom, "custom");
        }

        var jf = inSub.Select(e => e.Season?.IndexNumber ?? e.ParentIndexNumber).FirstOrDefault(x => x != null);
        if (jf is int j && j != 1)
        {
            return (j, "jellyfin");
        }

        if (SeasonFromName(System.IO.Path.GetFileName(sub)) is int hint)
        {
            return (hint, "name");
        }

        return jf is int one ? (one, "jellyfin") : (null, "unset");
    }

    // ------------------------------------------------------------------ manual series grouping
    private List<Series> SeriesByIds(IEnumerable<string> itemIds) => itemIds
        .Select(id => Guid.TryParse(id, out var g) ? _library.GetItemById(g) as Series : null)
        .OfType<Series>()
        .ToList();

    private static void DropFromGroups(ICollection<string> paths)
    {
        foreach (var g in Config.SeriesGroups)
        {
            g.Paths.RemoveAll(paths.Contains);
            if (g.MainPath != null && paths.Contains(g.MainPath))
            {
                g.MainPath = null;
            }
        }

        Config.SeriesGroups.RemoveAll(g => g.Paths.Count < 2);
    }

    /// <summary>Combine these series folders into one show (any IDs). mainItemId picks the folder that is kept.</summary>
    public int CombineSeries(IEnumerable<string> itemIds, string? mainItemId)
    {
        var items = SeriesByIds(itemIds);
        var paths = items.Select(SeriesPath).Distinct().ToList();
        if (paths.Count < 2)
        {
            return 0;
        }

        DropFromGroups(paths);
        Config.DetachedSeries.RemoveAll(paths.Contains);
        var main = items.FirstOrDefault(i => i.Id.ToString("N") == mainItemId?.Replace("-", string.Empty, StringComparison.Ordinal));
        Config.SeriesGroups.Add(new SeriesGroup { Paths = paths, MainPath = main == null ? null : SeriesPath(main) });
        Plugin.Instance!.SaveConfiguration();
        return paths.Count;
    }

    /// <summary>Take one folder out of its group (manual or automatic); it becomes its own show.</summary>
    public void DetachSeries(string itemId)
    {
        var s = SeriesByIds(new[] { itemId }).FirstOrDefault();
        if (s == null)
        {
            return;
        }

        var path = SeriesPath(s);
        DropFromGroups(new List<string> { path });
        if (!Config.DetachedSeries.Contains(path))
        {
            Config.DetachedSeries.Add(path);
        }

        Plugin.Instance!.SaveConfiguration();
    }

    /// <summary>Forget manual grouping/detaching for these folders (back to automatic same-ID grouping).</summary>
    public void ResetSeriesGrouping(IEnumerable<string> itemIds)
    {
        var paths = SeriesByIds(itemIds).Select(SeriesPath).ToList();
        DropFromGroups(paths);
        Config.DetachedSeries.RemoveAll(paths.Contains);
        Plugin.Instance!.SaveConfiguration();
    }

    // ------------------------------------------------------------------ NFO maintenance for re-identify
    /// <summary>NFO files that describe this item: "&lt;video&gt;.nfo" / "movie.nfo" for a movie, "tvshow.nfo" for a series.</summary>
    private static List<string> NfoPaths(BaseItem item)
    {
        if (item is Series)
        {
            return new List<string> { System.IO.Path.Combine(item.Path.TrimEnd('/'), "tvshow.nfo") };
        }

        var dir = System.IO.Path.GetDirectoryName(item.Path) ?? string.Empty;
        return new List<string>
        {
            System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(item.Path) + ".nfo"),
            System.IO.Path.Combine(dir, "movie.nfo"),
        };
    }

    /// <summary>
    /// Remove the item's NFO before re-identifying: Jellyfin reads local NFOs first, so an NFO holding the old IDs
    /// would pull the item straight back to the old (wrong) match. Returns how many files were removed.
    /// </summary>
    /// <summary>Contents of the item's NFO files (path -> text), so a force stop can put them back.</summary>
    public Dictionary<string, string> BackupNfo(BaseItem item) =>
        NfoPaths(item).Where(File.Exists).ToDictionary(p => p, p => File.ReadAllText(p));

    /// <summary>Roll back: remove NFOs written since the backup, then write the backed-up ones again.</summary>
    public void RestoreNfo(BaseItem item, Dictionary<string, string> backup)
    {
        foreach (var path in NfoPaths(item).Where(p => File.Exists(p) && !backup.ContainsKey(p)))
        {
            File.Delete(path);
        }

        foreach (var (path, text) in backup)
        {
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
    }

    public int RemoveNfo(BaseItem item)
    {
        var n = 0;
        foreach (var path in NfoPaths(item).Where(File.Exists))
        {
            File.Delete(path);
            n++;
        }

        _logger.LogInformation("Curator: removed {Count} NFO file(s) for {Name} before re-identify", n, item.Name);
        return n;
    }

    /// <summary>Write a fresh NFO from the item's current metadata (after re-identify).</summary>
    public string WriteNfo(BaseItem item, bool lockData)
    {
        var path = NfoPaths(item)[0];
        var root = item is Series ? "tvshow" : "movie";
        var display = item is Series ? DisplayFor(item, Config.SeriesDisplayTemplate) : DisplayFor(item, Config.DisplayTemplate);
        File.WriteAllText(path, NfoXml(root, item, display ?? item.Name ?? string.Empty, Ids(item), lockData), new UTF8Encoding(false));
        return path;
    }

    // ------------------------------------------------------------------ lock
    /// <summary>Lock/unlock items. For a series, its seasons and episodes are locked too.</summary>
    public async Task<int> SetLocked(IEnumerable<string> itemIds, bool locked, CancellationToken ct)
    {
        var n = 0;
        foreach (var id in itemIds)
        {
            if (!Guid.TryParse(id, out var guid) || _library.GetItemById(guid) is not { } item)
            {
                continue;
            }

            if (item.IsLocked != locked)
            {
                item.IsLocked = locked;
                await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
            }

            // locking a show locks the show only: its seasons / episodes stay refreshable, or they'd never read their
            // numbers (episode NFOs) and titles. Unlocking also unlocks them (shows locked with the old behaviour).
            if (item is Series && !locked)
            {
                // a show's seasons / episodes (hundreds of writes for long shows): in the background, so the request
                // returns at once (a reverse proxy gives up after ~60 s)
                var showId = item.Id;
                _ = WorkQueue.Enqueue("lock-" + Guid.NewGuid().ToString("N"), async () =>
                {
                    try
                    {
                        foreach (var c in _library.GetItemList(new InternalItemsQuery { AncestorIds = new[] { showId }, Recursive = true })
                            .Where(c => c.IsLocked != locked))
                        {
                            c.IsLocked = locked;
                            await c.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Curator: locking the episodes of {Id} stopped", showId);
                    }
                });
            }

            n++;
        }

        _logger.LogInformation("Curator: {Action} {Count} item(s)", locked ? "locked" : "unlocked", n);
        return n;
    }

    // ------------------------------------------------------------------ apply / undo
    private static void Rename(string src, string dst, bool isDir)
    {
        if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase) && src != dst)
        {
            var tmp = src + ".curator_tmp"; // case-only rename on case-insensitive filesystems (exFAT)
            if (isDir) Directory.Move(src, tmp); else File.Move(src, tmp);
            src = tmp;
        }
        else if (File.Exists(dst) || Directory.Exists(dst))
        {
            throw new IOException($"Target exists: {dst}");
        }

        if (isDir) Directory.Move(src, dst); else File.Move(src, dst);
    }

    /// <summary>Set the title Jellyfin shows and lock (or unlock) the Name field so refreshes keep it.</summary>
    /// <summary>
    /// Set a season's title (locked, so refreshes keep it). An empty name unlocks it again so the metadata source's
    /// title comes back on the next refresh.
    /// </summary>
    public async Task<bool> SetSeasonName(string itemId, string? name, CancellationToken ct)
    {
        if (!Guid.TryParse(itemId, out var id) || _library.GetItemById(id) is not Season season)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            season.LockedFields = season.LockedFields.Where(f => f != MetadataField.Name).ToArray();
            await season.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
        }
        else
        {
            await SetDisplayName(itemId, name.Trim(), true, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Curator: season {Id} title set to {Name}", itemId, string.IsNullOrWhiteSpace(name) ? "(automatic)" : name);
        return true;
    }

    private async Task SetDisplayName(string? itemId, string name, bool lockName, CancellationToken ct)
    {
        if (!Guid.TryParse(itemId, out var id) || _library.GetItemById(id) is not { } item)
        {
            throw new InvalidOperationException("Item no longer in the library (it may have been re-added after a move).");
        }

        item.Name = name;
        var locked = item.LockedFields.Where(f => f != MetadataField.Name).ToList();
        if (lockName)
        {
            locked.Add(MetadataField.Name);
        }

        item.LockedFields = locked.ToArray();
        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
    }

    public async Task<ApplyResult> Apply(IReadOnlyCollection<string> itemIds, PlanOptions opt, CancellationToken ct, Action<int, int, string>? report = null)
    {
        var result = new ApplyResult();
        var log = new List<PlanOp>();
        var rulesChanged = false;
        var wanted = itemIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = BuildPlan(opt).Where(p => wanted.Contains(p.ItemId)).ToList();
        var total = selected.Sum(p => p.Ops.Count);
        var n = 0;
        report?.Invoke(0, total, "starting");
        foreach (var plan in selected)
        {
            foreach (var op in plan.Ops)
            {
                report?.Invoke(++n, total, $"{plan.Title}: {op.Kind} {System.IO.Path.GetFileName(op.To)}");
                string? before = null;
                try
                {
                    switch (op.Kind)
                    {
                        case "mkdir":
                            if (Directory.Exists(op.To)) continue;
                            Directory.CreateDirectory(op.To);
                            break;
                        case "move":
                            Rename(op.From, op.To, false);
                            rulesChanged |= FollowMove(op);
                            break;
                        case "dirmove":
                            Rename(op.From, op.To, true);
                            rulesChanged |= FollowMove(op);
                            break;
                        case "rmdir":
                            if (!Directory.Exists(op.To) || Directory.EnumerateFileSystemEntries(op.To).Any()) continue;
                            Directory.Delete(op.To);
                            break;
                        case "nfo":
                            // a correction ("S0E13 (fixed)") rewrites the episode NFO that moved along; others never overwrite
                            var fix = op.Note?.EndsWith("(fixed)", StringComparison.Ordinal) == true;
                            if (File.Exists(op.To) && !fix) continue;
                            before = fix && File.Exists(op.To) ? File.ReadAllText(op.To) : null;
                            File.WriteAllText(op.To, op.Content, new UTF8Encoding(false));
                            break;
                        case "display":
                            await SetDisplayName(op.ItemId, op.To, true, ct).ConfigureAwait(false);
                            break;
                    }

                    log.Add(new PlanOp { Kind = op.Kind, From = op.From, To = op.To, ItemId = op.ItemId, Note = op.Note, Before = before });
                    Touched(op);
                    result.Done++;
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"{op.Kind} {op.From} -> {op.To}: {ex.Message}");
                    _logger.LogError(ex, "Curator: {Kind} failed for {From}", op.Kind, op.From);
                }
            }
        }

        if (rulesChanged)
        {
            Plugin.Instance!.SaveConfiguration();
        }

        if (log.Count > 0)
        {
            Directory.CreateDirectory(LogDir);
            var path = System.IO.Path.Combine(LogDir, $"apply-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(log, new JsonSerializerOptions { WriteIndented = true }));
            PruneHistory();
            result.Log = path;
            _logger.LogInformation("Curator: applied {Count} changes, log {Log}", log.Count, path);
            ScanOrDefer(log.Count);
            await WaitForJellyfin(log, report).ConfigureAwait(false);
            if (opt.IsSeries)
            {
                UnlockEpisodesLater(selected.Select(p => string.IsNullOrEmpty(p.FinalPath) ? p.Path : p.FinalPath).ToList());
            }
        }

        return result;
    }

    /// <summary>
    /// Episodes Jellyfin re-creates under a locked show (moved / renamed files are new items) come back locked, and a
    /// locked episode is never refreshed: no number from its NFO, no title. A show's lock is meant for the show only,
    /// so a few minutes after a folder job (once Jellyfin has listed the new files) its seasons / episodes are unlocked.
    /// </summary>
    private void UnlockEpisodesLater(List<string> showPaths)
    {
        _ = WorkQueue.Enqueue("unlock-" + Guid.NewGuid().ToString("N"), async () =>
        {
            await Task.Delay(TimeSpan.FromMinutes(3)).ConfigureAwait(false);
            var n = 0;
            foreach (var path in showPaths.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.Ordinal))
            {
                try
                {
                    if (_library.FindByPath(path, true) is not Series show)
                    {
                        continue;
                    }

                    foreach (var c in _library.GetItemList(new InternalItemsQuery { AncestorIds = new[] { show.Id }, Recursive = true })
                        .Where(c => c.IsLocked && c is Season or Episode))
                    {
                        c.IsLocked = false;
                        await c.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
                        n++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Curator: could not unlock the episodes of {Path}", path);
                }
            }

            if (n > 0)
            {
                _logger.LogInformation("Curator: unlocked {Count} season(s) / episode(s) re-created under locked shows", n);
            }
        });
    }

    private static readonly Regex LogName = new(@"^apply-(\d{8})-(\d{6})$");

    private static string LogId(string file) => System.IO.Path.GetFileNameWithoutExtension(file);

    /// <summary>Folder-change history, newest first (as many as the "Undo history" setting keeps).</summary>
    public List<HistoryEntry> History()
    {
        var list = new List<HistoryEntry>();
        if (!Directory.Exists(LogDir))
        {
            return list;
        }

        foreach (var f in Directory.GetFiles(LogDir, "apply-*.*")
                     .Where(f => f.EndsWith(".json", StringComparison.Ordinal) || f.EndsWith(".undone", StringComparison.Ordinal))
                     .OrderByDescending(f => System.IO.Path.GetFileName(f), StringComparer.Ordinal))
        {
            List<PlanOp> ops;
            try
            {
                ops = JsonSerializer.Deserialize<List<PlanOp>>(File.ReadAllText(f)) ?? new();
            }
            catch (Exception)
            {
                continue; // unreadable log: skip it
            }

            var id = LogId(f);
            var m = LogName.Match(id);
            list.Add(new HistoryEntry
            {
                Id = id,
                Time = m.Success
                    ? DateTime.ParseExact(m.Groups[1].Value + m.Groups[2].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture).ToString("s", CultureInfo.InvariantCulture)
                    : File.GetLastWriteTime(f).ToString("s", CultureInfo.InvariantCulture),
                Undone = f.EndsWith(".undone", StringComparison.Ordinal),
                Total = ops.Count,
                Kinds = ops.GroupBy(o => o.Kind).ToDictionary(g => g.Key, g => g.Count()),
                // the folders this run touched (movie / series / season folder names), for a quick overview
                Items = ops.Where(o => o.Kind is "move" or "dirmove")
                    .Select(o => System.IO.Path.GetFileName(o.Kind == "dirmove" ? o.To : System.IO.Path.GetDirectoryName(o.To) ?? string.Empty))
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Distinct()
                    .Take(12)
                    .ToList(),
                Ops = ops.Take(300).ToList(),
            });
        }

        return list;
    }

    /// <summary>Undo the most recent folder change that hasn't been undone yet.</summary>
    public async Task<ApplyResult> UndoLast(CancellationToken ct, Action<int, int, string>? report = null)
    {
        var last = Directory.Exists(LogDir)
            ? Directory.GetFiles(LogDir, "apply-*.json").OrderBy(f => f, StringComparer.Ordinal).LastOrDefault()
            : null;
        if (last == null)
        {
            return new ApplyResult { Errors = { "Nothing to undo." } };
        }

        var lastTotal = CountOps(last);
        var lastN = 0;
        var reverted = Reversed(last);
        var result = await UndoLog(last, ct, text => report?.Invoke(++lastN, lastTotal, text)).ConfigureAwait(false);
        PruneHistory();
        ScanOrDefer(result.Done);
        await WaitForJellyfin(reverted, report).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Rewind to just before folder change <paramref name="id"/>: undo it and every applied change after it, newest first.
    /// </summary>
    public async Task<ApplyResult> Rewind(string id, CancellationToken ct, Action<int, int, string>? report = null)
    {
        if (!LogName.IsMatch(id ?? string.Empty) || !Directory.Exists(LogDir))
        {
            return new ApplyResult { Errors = { "Unknown history entry." } };
        }

        var logs = Directory.GetFiles(LogDir, "apply-*.json")
            .Where(f => string.CompareOrdinal(LogId(f), id) >= 0)
            .OrderByDescending(f => System.IO.Path.GetFileName(f), StringComparer.Ordinal)
            .ToList();
        var total = new ApplyResult();
        if (logs.Count == 0)
        {
            total.Errors.Add("Nothing to rewind: that change and everything after it are already undone.");
            return total;
        }

        var rewindTotal = logs.Sum(CountOps);
        var rewindN = 0;
        foreach (var log in logs)
        {
            var r = await UndoLog(log, ct, text => report?.Invoke(++rewindN, rewindTotal, text)).ConfigureAwait(false);
            total.Done += r.Done;
            total.Errors.AddRange(r.Errors);
        }

        total.Log = string.Join(", ", logs.Select(LogId));
        _logger.LogInformation("Curator: rewound {Count} folder change(s) back to before {Id}", logs.Count, id);
        PruneHistory();
        ScanOrDefer(total.Done);
        await WaitForJellyfin(logs.Select(l => l.Replace(".json", ".undone", StringComparison.Ordinal)).SelectMany(Reversed).ToList(), report).ConfigureAwait(false);
        return total;
    }

    /// <summary>A log's moves the other way round (what an undo of it does), for waiting on Jellyfin afterwards.</summary>
    private static List<PlanOp> Reversed(string file)
    {
        try
        {
            var ops = File.Exists(file) ? JsonSerializer.Deserialize<List<PlanOp>>(File.ReadAllText(file)) ?? new() : new();
            return ops.Where(o => o.Kind is "move" or "dirmove" && !string.IsNullOrEmpty(o.From))
                .Select(o => new PlanOp { Kind = o.Kind, From = o.To, To = o.From!, Note = o.Note }).ToList();
        }
        catch (Exception)
        {
            return new List<PlanOp>();
        }
    }

    /// <summary>Reverse one apply log (newest operation first) and mark it undone.</summary>
    private static int CountOps(string file)
    {
        try
        {
            return (JsonSerializer.Deserialize<List<PlanOp>>(File.ReadAllText(file)) ?? new()).Count;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private async Task<ApplyResult> UndoLog(string file, CancellationToken ct, Action<string>? onOp = null)
    {
        var result = new ApplyResult();
        var log = JsonSerializer.Deserialize<List<PlanOp>>(File.ReadAllText(file)) ?? new();
        foreach (var op in Enumerable.Reverse(log))
        {
            onOp?.Invoke("undo " + op.Kind + " " + System.IO.Path.GetFileName(op.To));
            try
            {
                switch (op.Kind)
                {
                    case "nfo":
                        if (op.Before != null)
                        {
                            File.WriteAllText(op.To, op.Before, new UTF8Encoding(false)); // a corrected NFO: back to what it said
                        }
                        else
                        {
                            File.Delete(op.To);
                        }

                        break;
                    case "move":
                        Rename(op.To, op.From, false);
                        break;
                    case "dirmove":
                        Rename(op.To, op.From, true);
                        break;
                    case "rmdir":
                        Directory.CreateDirectory(op.To);
                        break;
                    case "mkdir":
                        if (Directory.Exists(op.To) && !Directory.EnumerateFileSystemEntries(op.To).Any()) Directory.Delete(op.To);
                        break;
                    case "display":
                        await SetDisplayName(op.ItemId, op.From, false, ct).ConfigureAwait(false);
                        break;
                }

                Touched(op);
                result.Done++;
            }
            catch (Exception ex)
            {
                result.Errors.Add($"undo {op.Kind} {op.To}: {ex.Message}");
            }
        }

        File.Move(file, System.IO.Path.ChangeExtension(file, ".undone"));
        result.Log = file;
        return result;
    }

    /// <summary>
    /// Forget every folder change log (applied and undone): the history is empty and nothing can be undone any more.
    /// Files and folders stay as they are. Returns how many logs were removed.
    /// </summary>
    public int ClearHistory()
    {
        if (!Directory.Exists(LogDir))
        {
            return 0;
        }

        var n = 0;
        foreach (var f in Directory.GetFiles(LogDir, "apply-*.*"))
        {
            try
            {
                File.Delete(f);
                n++;
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Curator: could not delete apply log {File}", f);
            }
        }

        _logger.LogInformation("Curator: history cleared ({Count} change log(s) removed)", n);
        return n;
    }

    /// <summary>Keep only the newest UndoHistoryLimit apply logs (undone ones count too); -1 keeps everything.</summary>
    private void PruneHistory()
    {
        var limit = Config.UndoHistoryLimit;
        if (limit < 0 || !Directory.Exists(LogDir))
        {
            return;
        }

        var keep = Math.Max(1, limit);
        var old = Directory.GetFiles(LogDir, "apply-*.*")
            .Where(f => f.EndsWith(".json", StringComparison.Ordinal) || f.EndsWith(".undone", StringComparison.Ordinal))
            .OrderByDescending(f => System.IO.Path.GetFileName(f), StringComparer.Ordinal) // names are apply-yyyyMMdd-HHmmss
            .Skip(keep)
            .ToList();
        foreach (var f in old)
        {
            try
            {
                File.Delete(f);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Curator: could not delete old apply log {File}", f);
            }
        }

        if (old.Count > 0)
        {
            _logger.LogInformation("Curator: removed {Count} old apply log(s) (keeping {Keep})", old.Count, keep);
        }
    }

    // ------------------------------------------------------------------ library scan (automatic or on demand)
    private static int _pendingChanges;
    private static volatile bool _scanning;
    private static DateTime? _lastScan;

    /// <summary>Files / folders changed since Jellyfin was last told about them.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _changedPaths = new(StringComparer.Ordinal);

    /// <summary>Until when Jellyfin is (roughly) busy picking up reported changes: its monitor waits ~1 minute, then re-checks.</summary>
    private static DateTime _updatingUntil = DateTime.MinValue;

    public static ScanStatus GetScanStatus() => new()
    {
        Pending = _pendingChanges,
        Scanning = _scanning || DateTime.UtcNow < _updatingUntil,
        Full = _scanning,
        Auto = Config.ScanAfterChanges,
        LastScan = _lastScan?.ToString("o", CultureInfo.InvariantCulture),
    };

    private static void Touched(PlanOp op)
    {
        if (op.Kind is "display")
        {
            return; // database only
        }

        foreach (var p in new[] { op.From, op.To })
        {
            if (!string.IsNullOrEmpty(p))
            {
                _changedPaths[p] = 0;
            }
        }
    }

    /// <summary>
    /// Tells Jellyfin exactly which paths changed (as Sonarr / Radarr do via "Library/Media/Updated"): it re-checks only the
    /// nearest folder it knows for each (the show, or the library folder for moved show / movie folders) instead of
    /// scanning every library.
    /// </summary>
    private int ReportChanges()
    {
        var roots = LibraryRoots();
        var paths = _changedPaths.Keys.ToList();
        foreach (var p in paths)
        {
            _changedPaths.TryRemove(p, out _);
        }

        // a folder and everything below it is one report; skip the curator's own trash / log folders
        var report = paths.Where(p => roots.Any(r => IsUnder(p, r)))
            .Select(p => p.TrimEnd('/'))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p.Length)
            .ToList();
        var kept = new List<string>();
        foreach (var p in report)
        {
            if (!kept.Any(k => IsUnder(p, k)))
            {
                kept.Add(p);
            }
        }

        foreach (var p in kept)
        {
            try
            {
                _monitor.ReportFileSystemChanged(p);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Curator: could not report {Path} to Jellyfin", p);
            }
        }

        Interlocked.Exchange(ref _pendingChanges, 0);
        _lastScan = DateTime.UtcNow;
        _updatingUntil = DateTime.UtcNow.AddSeconds(kept.Count > 0 ? 75 : 0);
        _logger.LogInformation("Curator: reported {Count} changed path(s) to Jellyfin (no full library scan)", kept.Count);
        return kept.Count;
    }

    /// <summary>After folder changes: scan now, or (when automatic scanning is off) remember them for "Scan library".</summary>
    private void ScanOrDefer(int changes)
    {
        if (changes <= 0)
        {
            return;
        }

        if (Config.ScanAfterChanges)
        {
            ReportChanges();
        }
        else
        {
            var waiting = Interlocked.Add(ref _pendingChanges, changes);
            _logger.LogInformation("Curator: {Count} folder change(s) waiting for a library scan", waiting);
        }
    }

    /// <summary>"Scan" button: tell Jellyfin about the waiting changes only; a full scan of all libraries only when asked.</summary>
    public bool StartScan(bool full = false)
    {
        if (!full)
        {
            ReportChanges();
            return true;
        }

        if (_scanning)
        {
            return false;
        }

        _scanning = true;
        Interlocked.Exchange(ref _pendingChanges, 0);
        _changedPaths.Clear();
        _ = Task.Run(async () =>
        {
            try
            {
                await _library.ValidateMediaLibrary(new Progress<double>(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Curator: library scan failed");
            }
            finally
            {
                _scanning = false;
                _lastScan = DateTime.UtcNow;
            }
        });
        return true;
    }
}
