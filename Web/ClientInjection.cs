using System.Text;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.MovieCurator.Web;

/// <summary>Registers the index.html middleware with Jellyfin's DI container.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
        => serviceCollection.AddTransient<IStartupFilter, ClientInjectionStartupFilter>();
}

/// <summary>Puts <see cref="ClientInjectionMiddleware"/> in front of Jellyfin's own pipeline (static files included).</summary>
public sealed class ClientInjectionStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.UseMiddleware<ClientInjectionMiddleware>();
        next(app);
    };
}

/// <summary>
/// Adds the Curator script tag to jellyfin-web's index.html as it is served: nothing on disk changes, and a Jellyfin
/// update keeps working (only the script itself depends on jellyfin-web's menu markup).
/// The script adds "Identify (Curator)" / "Season title (Curator)" to an item's ⋯ menu.
/// </summary>
public sealed class ClientInjectionMiddleware
{
    private readonly RequestDelegate _next;

    public ClientInjectionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, ILogger<ClientInjectionMiddleware> logger)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (!HttpMethods.IsGet(context.Request.Method)
            || !(path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase)))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // plain, full response to edit: no compression, no 304 (the browser may hold a copy without the tag)
        context.Request.Headers.Remove(HeaderNames.AcceptEncoding);
        context.Request.Headers.Remove(HeaderNames.IfNoneMatch);
        context.Request.Headers.Remove(HeaderNames.IfModifiedSince);

        var original = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await _next(context).ConfigureAwait(false);
            buffer.Position = 0;
            var html = context.Response.StatusCode == 200 && (context.Response.ContentType?.Contains("html", StringComparison.OrdinalIgnoreCase) ?? false)
                ? await new StreamReader(buffer, Encoding.UTF8).ReadToEndAsync().ConfigureAwait(false)
                : null;

            context.Response.Body = original;
            if (html == null)
            {
                buffer.Position = 0;
                await buffer.CopyToAsync(original).ConfigureAwait(false);
                return;
            }

            string patched;
            try
            {
                patched = IndexHtmlPatch.Transform(html);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Movie Curator: could not add the item menu script to index.html");
                patched = html; // the page as Jellyfin made it, never a broken one
            }

            var bytes = Encoding.UTF8.GetBytes(patched);
            context.Response.Headers.Remove(HeaderNames.ETag);
            context.Response.Headers.Remove(HeaderNames.LastModified);
            context.Response.Headers.Remove(HeaderNames.ContentEncoding);
            context.Response.Headers[HeaderNames.CacheControl] = "no-cache";
            context.Response.ContentLength = bytes.Length;
            await original.WriteAsync(bytes).ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = original;
        }
    }
}

public static class IndexHtmlPatch
{
    /// <summary>The script's own bytes, and a hash of them for its URL: any change gets a new URL, so no stale copy.</summary>
    internal static readonly byte[] Script = LoadScript();

    internal static readonly string ScriptHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Script))[..12].ToLowerInvariant();

    private static byte[] LoadScript()
    {
        using var stream = typeof(IndexHtmlPatch).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Web.client.js");
        if (stream == null)
        {
            return Array.Empty<byte>();
        }

        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public static string Transform(string html)
    {
        if (html.Contains("MovieCurator/ClientScript", StringComparison.Ordinal))
        {
            return html;
        }

        // relative to /web/index.html, so a base URL ("/jellyfin/web/") still works; ?v= changes with the script's contents
        var tag = $"<script defer src=\"../MovieCurator/ClientScript?v={ScriptHash}\"></script>";
        var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? html + tag : html.Insert(end, tag);
    }
}

/// <summary>Serves the injected script. Anonymous: a script tag can't send a token, and the file holds no data.</summary>
[ApiController]
[Route("MovieCurator")]
public class ClientScriptController : ControllerBase
{
    [HttpGet("ClientScript")]
    [AllowAnonymous]
    public ActionResult GetClientScript()
    {
        if (IndexHtmlPatch.Script.Length == 0)
        {
            return NotFound();
        }

        // the browser asks again each time (304 when unchanged), so a new build is picked up even from an old index.html
        Response.Headers.CacheControl = "no-cache";
        return File(IndexHtmlPatch.Script, "application/javascript; charset=utf-8", null, new Microsoft.Net.Http.Headers.EntityTagHeaderValue("\"" + IndexHtmlPatch.ScriptHash + "\""));
    }
}
