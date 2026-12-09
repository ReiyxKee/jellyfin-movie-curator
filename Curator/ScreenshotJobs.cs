using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MovieCurator.Curator;

public class ScreenshotJobRequest
{
    /// <summary>A series or a season: all its episodes.</summary>
    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    /// <summary>Where in each episode the frame is taken, in % of its length (Jellyfin's own Screen Grabber uses 10).</summary>
    [JsonPropertyName("percent")] public double Percent { get; set; } = 10;

    /// <summary>"missing": only episodes without an image; "all": replace every episode image.</summary>
    [JsonPropertyName("mode")] public string Mode { get; set; } = "missing";
}

public class ScreenshotJob
{
    [JsonPropertyName("id")] public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;

    [JsonPropertyName("itemId")] public string ItemId { get; set; } = string.Empty;

    [JsonPropertyName("total")] public int Total { get; set; }

    [JsonPropertyName("done")] public int Done { get; set; }

    [JsonPropertyName("saved")] public int Saved { get; set; }

    [JsonPropertyName("skipped")] public int Skipped { get; set; }

    [JsonPropertyName("current")] public string? Current { get; set; }

    [JsonPropertyName("errors")] public List<string> Errors { get; set; } = new();

    [JsonPropertyName("finished")] public bool Finished { get; set; }

    [JsonPropertyName("stopped")] public bool Stopped { get; set; }

    [JsonIgnore] public CancellationTokenSource Cancel { get; } = new();

    [JsonIgnore] public DateTime Created { get; } = DateTime.UtcNow;
}

/// <summary>
/// Episode thumbnails from the video itself: one frame per episode (ffmpeg, like Jellyfin's Screen Grabber), saved as the
/// episode's image. Runs on the server one episode at a time; the page polls it. One screenshot job runs at a time.
/// </summary>
public static class ScreenshotQueue
{
    private static readonly ConcurrentDictionary<string, ScreenshotJob> Jobs = new();
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    public static ScreenshotJob? Get(string id) => Jobs.TryGetValue(id, out var job) ? job : null;

    /// <summary>The running jobs (the page shows them again after it was closed / reloaded).</summary>
    public static List<ScreenshotJob> Running() => Jobs.Values.Where(j => !j.Finished).OrderBy(j => j.Created).ToList();

    public static ScreenshotJob? Stop(string id)
    {
        if (Get(id) is not { } job)
        {
            return null;
        }

        job.Stopped = true;
        job.Cancel.Cancel();
        return job;
    }

    public static ScreenshotJob? Start(
        ScreenshotJobRequest request,
        ILibraryManager library,
        IProviderManager providers,
        IMediaEncoder encoder,
        IMediaSourceManager mediaSources,
        ILogger logger)
    {
        if (!Guid.TryParse(request.ItemId, out var id) || library.GetItemById(id) is not ({ } parent and (Series or Season)))
        {
            return null;
        }

        var episodes = library.GetItemList(new InternalItemsQuery
            {
                AncestorIds = new[] { id },
                IncludeItemTypes = new[] { BaseItemKind.Episode },
                Recursive = true,
                IsVirtualItem = false,
            })
            .OfType<Episode>()
            .OrderBy(e => e.ParentIndexNumber ?? 0).ThenBy(e => e.IndexNumber ?? 0).ThenBy(e => e.SortName)
            .ToList();

        var percent = Math.Clamp(request.Percent, 1, 95);
        var replace = string.Equals(request.Mode, "all", StringComparison.OrdinalIgnoreCase);
        var job = new ScreenshotJob
        {
            Title = parent is Season s ? $"{s.SeriesName} · {s.Name}" : parent.Name,
            ItemId = id.ToString("N"),
            Total = episodes.Count,
        };
        Jobs[job.Id] = job;
        foreach (var old in Jobs.Values.Where(j => j.Finished && j.Created < DateTime.UtcNow.AddHours(-6)).ToList())
        {
            Jobs.TryRemove(old.Id, out _);
        }

        _ = Task.Run(async () =>
        {
            var ct = job.Cancel.Token;
            try
            {
                job.Current = "waiting for another screenshot job…";
                await OneAtATime.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    foreach (var ep in episodes)
                    {
                        ct.ThrowIfCancellationRequested();
                        job.Current = Label(ep);
                        try
                        {
                            if (!replace && ep.HasImage(ImageType.Primary))
                            {
                                job.Skipped++;
                            }
                            else if (await Grab(ep, percent, providers, encoder, mediaSources, ct).ConfigureAwait(false) is { } error)
                            {
                                job.Errors.Add($"{Label(ep)}: {error}");
                            }
                            else
                            {
                                job.Saved++;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            job.Errors.Add($"{Label(ep)}: {ex.Message}");
                            logger.LogWarning(ex, "Curator: screenshot failed for {Path}", ep.Path);
                        }

                        job.Done++;
                    }
                }
                finally
                {
                    OneAtATime.Release();
                }
            }
            catch (OperationCanceledException)
            {
                job.Stopped = true;
            }
            finally
            {
                job.Current = job.Stopped ? "stopped" : "done";
                job.Finished = true;
                logger.LogInformation(
                    "Curator: episode screenshots for {Title}: {Saved} saved, {Skipped} kept, {Errors} failed{Stopped}",
                    job.Title, job.Saved, job.Skipped, job.Errors.Count, job.Stopped ? " (stopped)" : string.Empty);
            }
        });

        return job;
    }

    private static string Label(Episode e) =>
        $"S{e.ParentIndexNumber ?? 0:00}E{e.IndexNumber ?? 0:00} {e.Name}".Trim();

    /// <summary>One frame at <paramref name="percent"/> of the episode, saved as its image. Null = done, else why not.</summary>
    private static async Task<string?> Grab(Episode ep, double percent, IProviderManager providers, IMediaEncoder encoder, IMediaSourceManager mediaSources, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(ep.Path) || !File.Exists(ep.Path))
        {
            return "video file not found";
        }

        var query = new MediaStreamQuery { ItemId = ep.Id, Index = ep.DefaultVideoStreamIndex };
        var video = mediaSources.GetMediaStreams(query).FirstOrDefault();
        if (video == null)
        {
            query.Type = MediaStreamType.Video;
            query.Index = null;
            video = mediaSources.GetMediaStreams(query).FirstOrDefault();
        }

        if (video == null)
        {
            return "no video stream (not scanned yet?)";
        }

        var offset = ep.RunTimeTicks is long ticks && ticks > 0
            ? TimeSpan.FromTicks((long)(ticks * percent / 100))
            : TimeSpan.FromSeconds(10);
        var source = new MediaSourceInfo { VideoType = ep.VideoType, IsoType = ep.IsoType, Protocol = ep.PathProtocol ?? MediaProtocol.File };

        var file = await encoder.ExtractVideoImage(ep.Path, ep.Container, source, video, ep.Video3DFormat, offset, ct).ConfigureAwait(false);
        try
        {
            var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            await using (stream.ConfigureAwait(false))
            {
                await providers.SaveImage(ep, stream, "image/jpeg", ImageType.Primary, null, ct).ConfigureAwait(false);
            }

            await ep.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
            return null;
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                // a temp file: left for Jellyfin's temp cleanup
            }
        }
    }
}
