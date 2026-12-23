using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Halawa;

internal sealed partial class BonBonTransport : DelegatingHandler
{
    private readonly Uri origin = new($"https://{Guid.NewGuid():N}.invalid/");
    private readonly HttpClient web;
    private readonly CancellationTokenSource lifetime = new();
    private readonly BonBonProfile profile;
    private readonly BonBonSite sites;
    private readonly BrowserCachePolicy cachePolicy;
    private readonly Action<BonBonAction> action;
    private readonly ConcurrentDictionary<string, BonBonPageInfo> pages = new();
    private readonly Queue<string> pageOrder = new();
    private readonly Lock pageGate = new();
    private int pageRevision;
    public int PageRevision => Volatile.Read(ref pageRevision);
    private EditorReturn? preview;
    public volatile bool FollowInNewTab;
    public bool RevalidatePage { get => cachePolicy.Revalidate; set => cachePolicy.Revalidate = value; }

    public BonBonTransport(BonBonProfile profile, Action<BonBonAction> action)
        : this(profile, action, BrowserHttpCache.Shared, new BrowserCachePolicy()) { }

    private BonBonTransport(BonBonProfile profile, Action<BonBonAction> action, BrowserHttpCache cache, BrowserCachePolicy policy)
        : base(cache.Wrap(CreateHandler(redirects: false), policy))
    {
        cachePolicy = policy;
        web = new HttpClient(cache.Wrap(CreateHandler(redirects: true), policy)) { Timeout = TimeSpan.FromSeconds(20) };
        this.profile = profile;
        this.action = action;
        sites = new BonBonSite(web, lifetime.Token);
    }

    private static SocketsHttpHandler CreateHandler(bool redirects) => new()
    {
        AllowAutoRedirect = redirects,
        MaxAutomaticRedirections = 10,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    };

    public string Open(Uri address, bool source = false) => Route(source ? "source" : "read", address).AbsoluteUri;
    public void PrepareSite(Uri address) => _ = PrepareSiteAsync(address);

    private async Task PrepareSiteAsync(Uri address)
    {
        try { await sites.GetAsync(address, lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception) { /* The actual navigation will report any failure. */ }
    }
    public string OpenPreview(EditorReturn content)
    {
        Volatile.Write(ref preview, content);
        return Route("preview", content.Page).AbsoluteUri;
    }
    public bool IsEmptyNavigation(string message) => message.Contains(origin.Host, StringComparison.Ordinal) &&
        message.Contains("has no content to display", StringComparison.Ordinal);

    public Uri? ResolveLink(string? href)
    {
        if (!Uri.TryCreate(href, UriKind.Absolute, out var link))
            return null;
        return IsInternal(link) ? Address(href) : BonBonDocument.WebUri(link);
    }

    public async Task SaveAsync(Uri address, string destination, CancellationToken token)
    {
        using var response = await web.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                await response.Content.CopyToAsync(stream, token);
            File.Move(temporary, destination, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private Uri Route(string kind, Uri address, Uri? fallback = null)
    {
        var path = $"{kind}/{Uri.EscapeDataString(BonBonSite.WithoutFragment(address).AbsoluteUri)}";
        if (fallback is not null)
            path += "?fallback=" + Uri.EscapeDataString(BonBonSite.WithoutFragment(fallback).AbsoluteUri);
        return new Uri(origin, path + address.Fragment);
    }

    public BonBonPageInfo? Info(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var route) && IsInternal(route)
        ? pages.GetValueOrDefault(BonBonSite.WithoutFragment(route).AbsoluteUri) : null;

    public Uri? Address(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var route))
            return null;
        if (!IsInternal(route))
            return route;

        var actual = Info(url)?.Url ?? ParseRoute(route).Target;
        return actual is null ? null : new UriBuilder(actual) { Fragment = route.Fragment.TrimStart('#') }.Uri;
    }

    private bool IsInternal(Uri url) => url.Scheme == origin.Scheme && url.Host == origin.Host && url.Port == origin.Port;

    private static (string Kind, Uri? Target, Uri? Fallback) ParseRoute(Uri url)
    {
        var path = url.AbsolutePath.AsSpan();
        Span<Range> parts = stackalloc Range[3];
        if (path.Split(parts, '/') != 3 || !Uri.TryCreate(Uri.UnescapeDataString(path[parts[2]]), UriKind.Absolute, out var target))
            return default;

        Uri.TryCreate(url.Query.StartsWith("?fallback=", StringComparison.Ordinal) ? Uri.UnescapeDataString(url.Query.AsSpan(10)) : "",
            UriKind.Absolute, out var fallback);
        return (path[parts[1]].ToString(), BonBonDocument.WebUri(target), BonBonDocument.WebUri(fallback));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri is not { } route || !IsInternal(route))
            return await base.SendAsync(request, token);

        if (request.Method != HttpMethod.Get)
            return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);

        var (kind, target, fallback) = ParseRoute(route);
        try
        {
            if (kind is "follow" && target is not null && FollowInNewTab)
            {
                action(new BonBonAction(BonBonActionKind.OpenTab, target));
                return Empty();
            }
            if (kind is "pdf" && target is not null)
                return await PdfImageAsync(route, target, token);
            if (kind is "image" && target is not null)
                return await ImageAsync(target, token);
            if (kind is "download" && target is not null)
            {
                action(new BonBonAction(BonBonActionKind.Download, target));
                return Empty();
            }
            if (kind == "preview" && Volatile.Read(ref preview) is { Markdown: { } markdown } editor && target is not null)
                return await MarkdownPageAsync(route, target, target, editor.Title ?? target.Host, markdown, token);
            if (kind is "read" or "follow" or "source" && target is not null)
                return await ReadPageAsync(route, target, kind, fallback, token);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or TimeoutException or System.Text.Json.JsonException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            if (kind is "read" or "follow" or "source")
                action(new BonBonAction(BonBonActionKind.Error, target, error.Message));
            return Empty();
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    public async Task<Uri?> FindPublishedPostAsync(EditorReturn editor, CancellationToken token)
    {
        if (!editor.NewPost || string.IsNullOrEmpty(editor.Guid))
            return editor.Page;

        for (var attempt = 0; attempt < 7; attempt++)
        {
            try
            {
                using var response = await FetchAsync(editor.Page, token);
                if (response.IsSuccessStatusCode)
                {
                    var markdown = await BonBonDocument.ReadTextAsync(response.Content, 4_194_304, token);
                    var (body, fields) = BonBonDocument.SplitFrontMatter(markdown);
                    var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(BonBonDocument.MarkdownHtml(body, fields));
                    var links = document.QuerySelectorAll("a[href]").Where(link => link.TextContent.Trim() == "#")
                        .Select(link => BonBonDocument.Resolve(editor.Page, link.GetAttribute("href")))
                        .OfType<Uri>().Distinct().Take(24);
                    foreach (var link in links)
                    {
                        using var candidate = await FetchAsync(link, token);
                        if (!candidate.IsSuccessStatusCode)
                            continue;
                        var content = await BonBonDocument.ReadTextAsync(candidate.Content, 4_194_304, token);
                        if (BonBonDocument.SplitFrontMatter(content).Fields.GetValueOrDefault("guid") == editor.Guid)
                            return link;
                    }
                }
            }
            catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !token.IsCancellationRequested) { }
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
        return null;
    }

    private async Task<HttpResponseMessage> FetchAsync(Uri address, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("text/markdown, text/x-opml");
        return await web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }

    private async Task<HttpResponseMessage> ReadPageAsync(Uri route, Uri requested, string kind, Uri? fallback, CancellationToken token)
    {
        using var response = await FetchAsync(requested, token);
        if (!response.IsSuccessStatusCode)
        {
            if (fallback is not null && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                return await ReadPageAsync(route, fallback, kind, null, token);

            var reason = await ErrorMessageAsync(response, token);
            action(new BonBonAction(BonBonActionKind.Error, requested, reason));
            return Empty();
        }

        var actual = response.RequestMessage?.RequestUri ?? requested;
        var canonical = BonBonDocument.Resolve(actual, response.Content.Headers.ContentLocation?.OriginalString) ?? actual;
        var extension = Path.GetExtension(canonical.AbsolutePath);
        var media = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        var title = Uri.UnescapeDataString(canonical.Segments.LastOrDefault()?.TrimEnd('/') ?? "");
        if (title.Length == 0)
            title = actual.Host;

        if (kind == "source" || BonBonDocument.IsMarkdown(media, extension) || BonBonDocument.IsText(media, extension))
        {
            var source = await BonBonDocument.ReadTextAsync(response.Content, 4_194_304, token);
            if (kind != "source" && BonBonDocument.IsHtml(media, extension))
            {
                if (BonBonDocument.Alternate(source, actual) is { } alternate && alternate != actual)
                {
                    using var copy = await FetchAsync(alternate, token);
                    var copyActual = copy.RequestMessage?.RequestUri ?? alternate;
                    if (copy.IsSuccessStatusCode && BonBonDocument.IsMarkdown(
                            copy.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "", Path.GetExtension(copyActual.AbsolutePath)))
                    {
                        var markdown = await BonBonDocument.ReadTextAsync(copy.Content, 4_194_304, token);
                        var location = BonBonDocument.Resolve(copyActual, copy.Content.Headers.ContentLocation?.OriginalString) ?? copyActual;
                        return await MarkdownPageAsync(route, copyActual, location, title, markdown, token);
                    }
                }
                if (kind == "follow")
                {
                    if (fallback is not null)
                        return await ReadPageAsync(route, fallback, kind, null, token);
                    action(new BonBonAction(BonBonActionKind.OpenExternal, actual));
                    return Empty();
                }
            }
            if (kind != "source" && BonBonDocument.IsMarkdown(media, extension))
                return await MarkdownPageAsync(route, actual, canonical, title, source, token);

            if (fallback is not null)
                return await ReadPageAsync(route, fallback, kind, null, token);

            var html = BonBonDocument.Source(source);
            var plain = html;
            var info = new BonBonPageInfo(actual, title);
            if (kind != "source" && !BonBonDocument.IsHtml(media, extension))
                (html, info) = RenderWithHandler(route, requested, actual, response, media, extension, source, html, info, token);
            if (html == plain)
                html = BonBonSyntax.Source(source, BonBonSyntax.Language(extension, media), token);
            return await BuildAsync(route, info, html, token);
        }

        if (fallback is not null)
            return await ReadPageAsync(route, fallback, kind, null, token);

        if (media == "application/pdf" || extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return await PdfAsync(route, actual, title, response.Content, token);

        // A server can send an image as application/octet-stream or with no extension.
        await using (var stream = await response.Content.ReadAsStreamAsync(token))
        {
            var header = new byte[12];
            var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, token);
            if (BonBonDocument.ImageType(header.AsSpan(0, read)) is not null)
                return await BuildAsync(route, new(actual, title),
                    $"<figure><img src=\"{Encode(Route("image", actual).AbsoluteUri)}\" alt=\"{Encode(title)}\"></figure>", token);
        }
        var size = response.Content.Headers.ContentLength is { } length ? $"<p>{length:N0} bytes</p>" : "";
        return await BuildAsync(route, new(actual, title),
            $"<h1>{Encode(title)}</h1>{size}<p><a href=\"{Encode(Route("download", actual).AbsoluteUri)}\">Download</a></p>", token);
    }

    internal static async Task<string> ErrorMessageAsync(HttpResponseMessage response, CancellationToken token)
    {
        var reason = $"{(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();
        var status = $"HTTP {reason}";
        var media = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        if (media is not (null or "text/plain" or "text/markdown" or "text/html" or "application/problem+json" or "application/json"))
            return status;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var text = await BonBonDocument.ReadTextAsync(response.Content, 32_768, timeout.Token);
            if (media == "text/html")
            {
                var doc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(text);
                foreach (var element in doc.QuerySelectorAll("script,style,noscript"))
                    element.Remove();
                text = doc.Body?.TextContent.Trim() is { Length: > 0 } body ? body : doc.Title ?? "";
            }
            else if (media is "application/problem+json" or "application/json")
            {
                using var json = System.Text.Json.JsonDocument.Parse(text);
                text = "";
                foreach (var key in new[] { "detail", "message", "error", "title" })
                    if (json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                        json.RootElement.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        text = value.GetString()!;
                        break;
                    }
            }
            text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.StartsWith(reason, StringComparison.OrdinalIgnoreCase))
                text = text[reason.Length..].TrimStart(' ', '-', ':');
            if (text.Length > 320)
                text = text[..320] + "…";
            return text.Length == 0 ? status : $"{status} — {text}";
        }
        catch (Exception error) when (error is IOException or HttpRequestException or System.Text.Json.JsonException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return status;
        }
    }

    private (string Html, BonBonPageInfo Info) RenderWithHandler(Uri route, Uri requested, Uri actual,
        HttpResponseMessage response, string media, string extension, string source, string fallback, BonBonPageInfo info, CancellationToken token)
    {
        var settings = profile.Settings();
        var type = settings.ExtensionsForTypes.GetValueOrDefault(media) ?? extension.TrimStart('.').ToLowerInvariant();
        var headers = response.Headers.Concat(response.Content.Headers).GroupBy(header => header.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => string.Join(", ", group.SelectMany(header => header.Value)), StringComparer.OrdinalIgnoreCase);
        var result = BonBonHandlers.Render(profile.Folder, source, requested, actual, media, type, headers, token);
        if (result?.Error is { } error)
            info = info with { Warning = error };
        if (result?.Html is not { } html)
            return (fallback, info);

        html = BonBonDocument.Rewrite(html, actual, route, null, link => Route("follow", link).AbsoluteUri,
            link => Route("image", link).AbsoluteUri);
        return (BonBonSyntax.HandlerListing(html, token), info with { Title = result.Title ?? info.Title });
    }

    private async Task<HttpResponseMessage> MarkdownPageAsync(Uri route, Uri actual, Uri canonical, string title,
        string source, CancellationToken token)
    {
        var (body, fields) = BonBonDocument.SplitFrontMatter(source);
        title = fields.GetValueOrDefault("title", title);
        var siteTask = sites.GetAsync(canonical, token);
        var markdownHtml = BonBonDocument.MarkdownHtml(body, fields);
        var site = await siteTask;
        var (previous, next) = site.Neighbors(canonical);
        previous = BonBonDocument.Resolve(canonical, fields.GetValueOrDefault("urlPrev")) ?? previous;
        next = BonBonDocument.Resolve(canonical, fields.GetValueOrDefault("urlNext")) ?? next;
        var html = BonBonDocument.Rewrite(markdownHtml, canonical, route,
            BonBonDocument.Resolve(canonical, fields.GetValueOrDefault("link")),
            address => site.MapMirror(address) is { } mapped ? Route("follow", mapped, address).AbsoluteUri : Route("follow", address).AbsoluteUri,
            address => Route("image", address).AbsoluteUri);
        var editor = BonBonDocument.Resolve(canonical, fields.GetValueOrDefault("urlForEditing"));
        var settings = profile.Settings();
        if (editor is not null && (!settings.EditorIdentities.TryGetValue(editor.IdnHost, out var name) ||
            !string.Equals(name, fields.GetValueOrDefault("screenname"), StringComparison.Ordinal)))
            editor = null;
        var info = new BonBonPageInfo(actual, title, previous, next, site.Search, site.UpdateSocket, editor, site.Contents);
        return await BuildAsync(route, info, html, token, fields);
    }

    private async Task<HttpResponseMessage> BuildAsync(Uri route, BonBonPageInfo info, string body, CancellationToken token,
        IReadOnlyDictionary<string, string>? metadata = null, string pageClass = "page")
    {
        var css = BonBonSyntax.Css + "\n" + await profile.ReadCssAsync(token);
        if (Uri.TryCreate(profile.Settings().UrlUserCss, UriKind.Absolute, out var custom) && BonBonDocument.WebUri(custom) is not null)
        {
            try
            {
                using var response = await web.GetAsync(custom, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.IsSuccessStatusCode)
                    css += "\n" + await BonBonDocument.ReadTextAsync(response.Content, 1_048_576, token);
            }
            catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !token.IsCancellationRequested) { }
        }
        css = css.Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase);
        var tags = new StringBuilder();
        if (metadata is not null)
        {
            foreach (var name in new[] { "description", "author", "pubDate", "image" })
            {
                if (metadata.TryGetValue(name, out var value))
                    tags.Append($"<meta name=\"{name}\" content=\"{Encode(value)}\">");
            }
        }
        var key = BonBonSite.WithoutFragment(route).AbsoluteUri;
        info = info with { StyleRevision = profile.StyleRevision };
        lock (pageGate)
        {
            if (pages.TryAdd(key, info))
                pageOrder.Enqueue(key);
            else
                pages[key] = info;
            while (pageOrder.Count > 150)
                pages.TryRemove(pageOrder.Dequeue(), out _);
            Interlocked.Increment(ref pageRevision);
        }
        var responseMessage = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"<!doctype html><meta charset=utf-8><title>{Encode(info.Title)}</title>{tags}<style>{css}</style><div class=\"{pageClass}\">{body}</div>",
                Encoding.UTF8, "text/html")
        };
        responseMessage.Headers.TryAddWithoutValidation("Content-Security-Policy", "default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'");
        responseMessage.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        return responseMessage;
    }

    private async Task<HttpResponseMessage> ImageAsync(Uri address, CancellationToken token)
    {
        using var response = await web.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            return new HttpResponseMessage(response.StatusCode);

        var bytes = await BonBonDocument.ReadBytesAsync(response.Content, 20_971_520, token);
        return BonBonDocument.ImageType(bytes) is { } media ? Image(bytes, media) : new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType);
    }

    private static HttpResponseMessage Image(byte[] bytes, string media) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(bytes) { Headers = { ContentType = new MediaTypeHeaderValue(media) } }
    };

    private static HttpResponseMessage Empty() => new(HttpStatusCode.NoContent);
    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lifetime.Cancel();
            lifetime.Dispose();
            web.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed record BonBonPageInfo(Uri Url, string Title, Uri? Previous = null, Uri? Next = null, Uri? Search = null,
    Uri? UpdateSocket = null, Uri? Editor = null, IReadOnlyList<ContentsLink>? Contents = null, int StyleRevision = 0,
    string? Warning = null);
internal enum BonBonActionKind { Error, OpenExternal, Download, OpenTab }
internal sealed record BonBonAction(BonBonActionKind Kind, Uri? Url, string? Message = null);
