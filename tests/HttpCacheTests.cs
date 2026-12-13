using System.Net;
using System.Net.Http.Headers;
using Starling.Common;
using Starling.Engine;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class HttpCacheTests
{
    private sealed class Server(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request, ++Count));
    }
    private static HttpResponseMessage Reply(string content, string cacheControl, string? etag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
        response.Headers.Date = DateTimeOffset.UtcNow;
        response.Headers.CacheControl = CacheControlHeaderValue.Parse(cacheControl);
        if (etag is not null) response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        return response;
    }
    private static async Task<string> Get(HttpClient client, string url = "https://example.test/page") => await client.GetStringAsync(url);

    [Test]
    public async Task FreshResponsesAreReusedAndNoStoreIsNotStored()
    {
        var server = new Server((_, count) => Reply(count.ToString(), count == 1 ? "max-age=60" : "no-store"));
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        await Assert.That(await Get(client)).IsEqualTo("1");
        await Assert.That(await Get(client)).IsEqualTo("1");
        await Assert.That(await Get(client, "https://example.test/other")).IsEqualTo("2");
        await Assert.That(await Get(client, "https://example.test/other")).IsEqualTo("3");
        await Assert.That(server.Count).IsEqualTo(3);
    }

    [Test]
    public async Task StaleEtagRevalidatesAnd304RefreshesHeaders()
    {
        string? validator = null;
        var server = new Server((request, count) => {
            if (count == 1) return Reply("saved", "max-age=0", "\"v1\"");
            validator = request.Headers.IfNoneMatch.ToString();
            var response = new HttpResponseMessage(HttpStatusCode.NotModified);
            response.Headers.ETag = EntityTagHeaderValue.Parse("\"v1\"");
            response.Headers.Date = DateTimeOffset.UtcNow;
            response.Headers.CacheControl = CacheControlHeaderValue.Parse("max-age=60");
            return response;
        });
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        await Assert.That(await Get(client)).IsEqualTo("saved");
        await Assert.That(await Get(client)).IsEqualTo("saved");
        await Assert.That(validator).IsEqualTo("\"v1\"");
        await Assert.That(await Get(client)).IsEqualTo("saved");
        await Assert.That(server.Count).IsEqualTo(2);
    }

    [Test]
    public async Task LastModifiedAndNoCacheCauseRevalidation()
    {
        var modified = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset? sent = null;
        var server = new Server((request, count) => {
            if (count == 1) { var response = Reply("first", "no-cache"); response.Content.Headers.LastModified = modified; return response; }
            sent = request.Headers.IfModifiedSince;
            return Reply("changed", "max-age=60");
        });
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        await Assert.That(await Get(client)).IsEqualTo("first");
        await Assert.That(await Get(client)).IsEqualTo("changed");
        await Assert.That(sent).IsEqualTo(modified);
        await Assert.That(await Get(client)).IsEqualTo("changed");
        await Assert.That(server.Count).IsEqualTo(2);
    }

    [Test]
    public async Task VarySeparatesRepresentationsAndRequestNoCacheRevalidates()
    {
        var server = new Server((request, count) => {
            var response = Reply(request.Headers.AcceptLanguage.ToString() + count, "max-age=60", "\"tag\"");
            response.Headers.Vary.Add("Accept-Language");
            return response;
        });
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        async Task<string> Fetch(string language, bool revalidate = false) {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/page");
            request.Headers.AcceptLanguage.ParseAdd(language);
            if (revalidate) request.Headers.CacheControl = CacheControlHeaderValue.Parse("no-cache");
            using var response = await client.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }
        await Assert.That(await Fetch("en")).IsEqualTo("en1");
        await Assert.That(await Fetch("fr")).IsEqualTo("fr2");
        await Assert.That(await Fetch("en")).IsEqualTo("en1");
        await Assert.That(await Fetch("en", true)).IsEqualTo("en3");
        await Assert.That(await Fetch("fr")).IsEqualTo("fr2");
    }

    [Test]
    public async Task PartialReadsAndUnsafeMethodsDoNotReuseOldResponse()
    {
        var server = new Server((request, count) => Reply(count.ToString(), "max-age=60"));
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        using (var response = await client.GetAsync("https://example.test/page", HttpCompletionOption.ResponseHeadersRead)) { }
        await Assert.That(await Get(client)).IsEqualTo("2");
        using (await client.PostAsync("https://example.test/page", new StringContent("update"))) { }
        await Assert.That(await Get(client)).IsEqualTo("4");
    }

    [Test]
    public async Task AgeAndCallerDirectivesControlReuse()
    {
        var server = new Server((request, count) => {
            var response = Reply(count.ToString(), "max-age=60", "\"v1\"");
            if (count == 1) response.Headers.Age = TimeSpan.FromSeconds(90);
            return response;
        });
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        await Assert.That(await Get(client)).IsEqualTo("1");
        await Assert.That(await Get(client)).IsEqualTo("2");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/page");
        request.Headers.CacheControl = CacheControlHeaderValue.Parse("no-store");
        using var bypass = await client.SendAsync(request);
        await Assert.That(await bypass.Content.ReadAsStringAsync()).IsEqualTo("3");
        await Assert.That(await Get(client)).IsEqualTo("2");
    }

    [Test]
    public async Task WildcardVaryAndCookiesBypassStorage()
    {
        var server = new Server((request, count) => {
            var response = Reply(count.ToString(), "max-age=60");
            if (!request.Headers.Contains("Cookie")) response.Headers.Vary.Add("*");
            return response;
        });
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        await Assert.That(await Get(client)).IsEqualTo("1");
        await Assert.That(await Get(client)).IsEqualTo("2");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/page");
        request.Headers.Add("Cookie", "session=private");
        using var response = await client.SendAsync(request);
        await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("3");
        await Assert.That(await Get(client)).IsEqualTo("4");
    }

    [Test]
    public async Task EngineReloadRevalidatesFreshResponseWhenPolicyIsSet()
    {
        var validated = false;
        var server = new Server((request, count) => {
            if (count > 1)
            {
                validated = request.Headers.CacheControl?.NoCache == true && request.Headers.IfNoneMatch.ToString() == "\"v1\"";
                var unchanged = new HttpResponseMessage(HttpStatusCode.NotModified);
                unchanged.Headers.ETag = EntityTagHeaderValue.Parse("\"v1\"");
                return unchanged;
            }
            var response = Reply("<html><body>hello</body></html>", "max-age=600", "\"v1\"");
            response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("text/html; charset=utf-8");
            return response;
        });
        var policy = new BrowserCachePolicy();
        using var transport = new BrowserHttpCache().Wrap(server, policy);
        await using var page = new PageSession(new RenderOptions(new ViewportSize(800, 600)) { HttpTransport = transport });
        var first = await page.NavigateAsync("https://example.test/page", CancellationToken.None);
        policy.Revalidate = true;
        var reload = await page.ReloadAsync(CancellationToken.None);
        policy.Revalidate = false;
        await Assert.That(first.IsOk).IsTrue();
        await Assert.That(reload.IsOk).IsTrue();
        await Assert.That(validated).IsTrue();
        await Assert.That(server.Count).IsEqualTo(2);
    }
}
