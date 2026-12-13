using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Halawa;

internal sealed class BonBonSite(HttpClient http, CancellationToken lifetime)
{
    private readonly ConcurrentDictionary<Uri, Lazy<Task<SiteInfo>>> sites = new();

    public async Task<SiteInfo> GetAsync(Uri page, CancellationToken token)
    {
        var origin = new Uri(page.GetLeftPart(UriPartial.Authority));
        // Bound discovery for arbitrarily deep URLs. Keep the collection root and
        // the nearest folders, then apply overrides from broadest to narrowest.
        var folders = new Stack<Uri>();
        for (var folder = new Uri(page, "."); folder != origin && folders.Count < 8; folder = new Uri(folder, "../"))
            folders.Push(folder);
        if (folders.Count == 8)
        {
            var collection = new Uri(origin, "./" + page.Segments[1]);
            if (collection != folders.Peek())
                folders.Push(collection);
        }
        folders.Push(origin);
        var levels = await Task.WhenAll(folders.Select(folder => GetFolderAsync(folder, token)));
        return levels.Aggregate((parent, local) => local with
        {
            Contents = local.Contents.Count > 0 ? local.Contents : parent.Contents,
            Search = local.Search ?? parent.Search,
            UpdateSocket = local.UpdateSocket ?? parent.UpdateSocket,
            Mirror = local.Mirror ?? parent.Mirror,
            Base = local.Mirror is null ? parent.Base : local.Base
        });
    }

    private Task<SiteInfo> GetFolderAsync(Uri folder, CancellationToken token) => sites.GetOrAdd(folder,
        CreateFolderLoad).Value.WaitAsync(token);

    private Lazy<Task<SiteInfo>> CreateFolderLoad(Uri folder)
    {
        Lazy<Task<SiteInfo>> entry = null!;
        entry = new Lazy<Task<SiteInfo>>(async () =>
        {
            try { return (await LoadAsync(folder, lifetime)).Site; }
            finally
            {
                // Coalesce concurrent discovery only. HTTP freshness belongs to the transport.
                sites.TryRemove(KeyValuePair.Create(folder, entry));
            }
        });
        return entry;
    }

    private async Task<(SiteInfo Site, bool Retry)> LoadAsync(Uri folder, CancellationToken token)
    {
        var metadataUrl = new Uri(folder, ".well-known/bonbon.json");
        var tocUrl = new Uri(folder, ".well-known/toc.opml");
        var json = ReadConfigAsync(metadataUrl, token);
        var contents = ReadOutlineAsync(tocUrl, [], 0, token);
        await Task.WhenAll(json, contents);
        var settings = await json;
        var outline = await contents;
        return (new SiteInfo(folder, outline.Links, settings.Search, settings.Socket, settings.Mirror), settings.Retry || outline.Retry);
    }

    private async Task<(Uri? Search, Uri? Socket, Uri? Mirror, bool Retry)> ReadConfigAsync(Uri url, CancellationToken token)
    {
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
                return (null, null, null, IsTransient(response.StatusCode));

            using var data = JsonDocument.Parse(await BonBonDocument.ReadTextAsync(response.Content, 262_144, token));
            if (data.RootElement.ValueKind != JsonValueKind.Object)
                return default;

            Uri? Value(string name) => data.RootElement.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String && Uri.TryCreate(url, value.GetString(), out var parsed) ? parsed : null;

            var socket = Value("urlUpdateSocket");
            return (BonBonDocument.WebUri(Value("urlSearch")), socket?.Scheme is "ws" or "wss" && socket.UserInfo.Length == 0 ? socket : null,
                BonBonDocument.WebUri(Value("urlMirrorOf")), false);
        }
        catch (JsonException) { return default; }
        catch (Exception error) when (IsTransient(error, token)) { return (null, null, null, true); }
    }

    private async Task<(IReadOnlyList<ContentsLink> Links, bool Retry)> ReadOutlineAsync(Uri url, HashSet<Uri> visited, int depth,
        CancellationToken token)
    {
        if (depth > 8 || visited.Count >= 48 || !visited.Add(url))
            return ([], false);

        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
                return ([], IsTransient(response.StatusCode));

            var source = await BonBonDocument.ReadTextAsync(response.Content, 1_048_576, token);
            using var reader = XmlReader.Create(new StringReader(source), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var document = XDocument.Load(reader);
            var actual = response.RequestMessage?.RequestUri ?? url;
            var links = new List<ContentsLink>();
            var retry = false;
            foreach (var node in document.Descendants().Where(node => node.Name.LocalName == "outline"))
            {
                var address = (string?)node.Attribute("url") ?? (string?)node.Attribute("htmlUrl");
                if (!Uri.TryCreate(actual, address, out var target) || BonBonDocument.WebUri(target) is null)
                    continue;

                if ((string?)node.Attribute("type") is "include")
                {
                    var included = await ReadOutlineAsync(target, visited, depth + 1, token);
                    links.AddRange(included.Links);
                    retry |= included.Retry;
                }
                else
                    links.Add(new ContentsLink(target, (string?)node.Attribute("text") ?? target.AbsolutePath, CalendarDate(node)));
            }
            return (links, retry);
        }
        catch (XmlException) { return ([], false); }
        catch (Exception error) when (IsTransient(error, token)) { return ([], true); }
    }

    private static DateOnly? CalendarDate(XElement node)
    {
        if ((string?)node.Attribute("type") != "calendarDay")
            return null;
        var month = node.Ancestors().FirstOrDefault(parent => (string?)parent.Attribute("type") == "calendarMonth");
        var year = month?.Ancestors().FirstOrDefault(parent => (string?)parent.Attribute("type") == "calendarYear");
        if (int.TryParse((string?)year?.Attribute("name"), out var y) && y is >= 1 and <= 9999 &&
            int.TryParse((string?)month?.Attribute("name"), out var m) && m is >= 1 and <= 12 &&
            int.TryParse((string?)node.Attribute("name"), out var d) && d >= 1 && d <= DateTime.DaysInMonth(y, m))
            return new DateOnly(y, m, d);
        return null;
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status is >= 500 and < 600;

    private static bool IsTransient(Exception error, CancellationToken token) =>
        error is HttpRequestException or IOException ||
        error is OperationCanceledException && !token.IsCancellationRequested;

    public static async Task WatchAsync(Uri socketUrl, Uri page, Action update, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                await socket.ConnectAsync(socketUrl, token).ConfigureAwait(false);
                await socket.SendAsync(Encoding.UTF8.GetBytes("watch " + WithoutFragment(page).AbsoluteUri), WebSocketMessageType.Text, true, token)
                    .ConfigureAwait(false);

                var buffer = new byte[8_192];
                using var message = new MemoryStream();
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close || message.Length + result.Count > 65_536)
                        break;

                    message.Write(buffer, 0, result.Count);
                    if (!result.EndOfMessage)
                        continue;

                    if (result.MessageType == WebSocketMessageType.Text && IsUpdate(message.GetBuffer().AsSpan(0, (int)message.Length), page))
                        update();
                    message.SetLength(0);
                }
            }
            catch (WebSocketException) when (!token.IsCancellationRequested) { }

            await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
        }
    }

    private static bool IsUpdate(ReadOnlySpan<byte> message, Uri page) =>
        (message.StartsWith("update\r"u8) || message.StartsWith("update "u8)) &&
        Uri.TryCreate(Encoding.UTF8.GetString(message[7..]).Trim(), UriKind.Absolute, out var url) && WithoutFragment(url) == WithoutFragment(page);

    public static Uri WithoutFragment(Uri uri) => uri.Fragment.Length == 0 ? uri : new UriBuilder(uri) { Fragment = "" }.Uri;
}

internal sealed record ContentsLink(Uri Url, string Title, DateOnly? Date = null);

internal sealed record SiteInfo(Uri Base, IReadOnlyList<ContentsLink> Contents, Uri? Search, Uri? UpdateSocket, Uri? Mirror)
{
    public (Uri? Previous, Uri? Next) Neighbors(Uri canonical)
    {
        canonical = BonBonSite.WithoutFragment(canonical);
        for (var index = 0; index < Contents.Count; index++)
        {
            if (BonBonSite.WithoutFragment(Contents[index].Url) != canonical)
                continue;

            return (index > 0 ? Contents[index - 1].Url : null, index + 1 < Contents.Count ? Contents[index + 1].Url : null);
        }
        return default;
    }

    public Uri? MapMirror(Uri link)
    {
        if (Mirror is null)
            return null;

        var baseUri = new Uri(Mirror.AbsoluteUri.TrimEnd('/') + "/");
        if (!baseUri.IsBaseOf(link))
            return null;
        return new Uri(Base, baseUri.MakeRelativeUri(link));
    }
}
