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
    public async Task WildcardVaryBypassesStorageAndCookiesArePartitioned()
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
        using var same = new HttpRequestMessage(HttpMethod.Get, "https://example.test/page");
        same.Headers.Add("Cookie", "session=private");
        using var cached = await client.SendAsync(same);
        await Assert.That(await cached.Content.ReadAsStringAsync()).IsEqualTo("3");
        await Assert.That(await Get(client)).IsEqualTo("4");
    }

    [Test]
    public async Task DiskCacheSurvivesRestartAndKeepsCredentialVariantsSeparate()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var server = new Server((request, count) => {
                var response = Reply(request.Headers.Authorization?.Parameter ?? "anonymous", "max-age=600");
                response.Headers.Vary.Add("Authorization");
                return response;
            });
            async Task<string> Fetch(HttpClient client, string? token) {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/private");
                if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await client.SendAsync(request);
                return await response.Content.ReadAsStringAsync();
            }
            using (var first = new HttpClient(new BrowserHttpCache(folder.FullName).Wrap(server), disposeHandler: false))
            {
                await Assert.That(await Fetch(first, "alpha-secret")).IsEqualTo("alpha-secret");
                await Assert.That(await Fetch(first, "beta-secret")).IsEqualTo("beta-secret");
            }
            using (var reopened = new HttpClient(new BrowserHttpCache(folder.FullName).Wrap(server), disposeHandler: false))
            {
                await Assert.That(await Fetch(reopened, "alpha-secret")).IsEqualTo("alpha-secret");
                await Assert.That(await Fetch(reopened, "beta-secret")).IsEqualTo("beta-secret");
            }
            await Assert.That(server.Count).IsEqualTo(2);
            var metadata = string.Join("", Directory.GetFiles(folder.FullName, "*.meta").Select(File.ReadAllText));
            await Assert.That(metadata.Contains("alpha-secret")).IsFalse();
            await Assert.That(metadata.Contains("beta-secret")).IsFalse();
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public async Task LastModifiedProvidesHeuristicFreshness()
    {
        var server = new Server((_, count) => {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(count.ToString()) };
            response.Headers.Date = DateTimeOffset.UtcNow;
            response.Content.Headers.LastModified = DateTimeOffset.UtcNow.AddDays(-1);
            return response;
        });
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        await Assert.That(await Get(client)).IsEqualTo("1");
        await Assert.That(await Get(client)).IsEqualTo("1");
    }

    [Test]
    public async Task SetCookieIsNotReplayedFromCache()
    {
        var server = new Server((_, _) => {
            var response = Reply("body", "max-age=600");
            response.Headers.TryAddWithoutValidation("Set-Cookie", "session=secret; Path=/");
            return response;
        });
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        using var first = await client.GetAsync("https://example.test/page");
        await Assert.That(first.Headers.Contains("Set-Cookie")).IsTrue();
        using var second = await client.GetAsync("https://example.test/page");
        await Assert.That(second.Headers.Contains("Set-Cookie")).IsFalse();
        await Assert.That(server.Count).IsEqualTo(1);
    }

    [Test]
    public async Task CacheableErrorKeepsItsStatus()
    {
        var server = new Server((_, _) => {
            var response = Reply("missing", "max-age=600");
            response.StatusCode = HttpStatusCode.NotFound;
            return response;
        });
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        using var first = await client.GetAsync("https://example.test/missing");
        using var second = await client.GetAsync("https://example.test/missing");
        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(await second.Content.ReadAsStringAsync()).IsEqualTo("missing");
        await Assert.That(server.Count).IsEqualTo(1);
    }

    [Test]
    public async Task DiskCacheDoesNotPersistNoStoreOrIncompleteReads()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var server = new Server((request, count) => Reply(count.ToString(),
                request.RequestUri!.AbsolutePath == "/secret" ? "no-store" : "max-age=600"));
            using (var client = new HttpClient(new BrowserHttpCache(folder.FullName).Wrap(server)))
            {
                await Assert.That(await Get(client, "https://example.test/secret")).IsEqualTo("1");
                using var partial = await client.GetAsync("https://example.test/incomplete", HttpCompletionOption.ResponseHeadersRead);
            }
            using (var reopened = new HttpClient(new BrowserHttpCache(folder.FullName).Wrap(server)))
            {
                await Assert.That(await Get(reopened, "https://example.test/secret")).IsEqualTo("3");
                await Assert.That(await Get(reopened, "https://example.test/incomplete")).IsEqualTo("4");
            }
            await Assert.That(Directory.GetFiles(folder.FullName, "*.tmp").Length).IsEqualTo(0);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public async Task DiskCacheStreamsLargeResponses()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var data = new byte[5 * 1024 * 1024];
            Random.Shared.NextBytes(data);
            var server = new Server((_, _) => {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
                response.Headers.CacheControl = CacheControlHeaderValue.Parse("max-age=600");
                return response;
            });
            using var client = new HttpClient(new BrowserHttpCache(folder.FullName).Wrap(server));
            await Assert.That((await client.GetByteArrayAsync("https://example.test/large")).SequenceEqual(data)).IsTrue();
            await Assert.That((await client.GetByteArrayAsync("https://example.test/large")).SequenceEqual(data)).IsTrue();
            await Assert.That(server.Count).IsEqualTo(1);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public async Task FullResponseCanServeSingleRangesAndHonorsIfRange()
    {
        var server = new Server((_, _) => Reply("0123456789", "max-age=600", "\"v1\""));
        using var client = new HttpClient(new BrowserHttpCache().Wrap(server));
        await Assert.That(await Get(client)).IsEqualTo("0123456789");
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/page");
        request.Headers.Range = new RangeHeaderValue(2, 5);
        request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse("\"v1\""));
        using var partial = await client.SendAsync(request);
        await Assert.That(partial.StatusCode).IsEqualTo(HttpStatusCode.PartialContent);
        await Assert.That(await partial.Content.ReadAsStringAsync()).IsEqualTo("2345");
        await Assert.That(partial.Content.Headers.ContentRange?.ToString()).IsEqualTo("bytes 2-5/10");
        using var mismatch = new HttpRequestMessage(HttpMethod.Get, "https://example.test/page");
        mismatch.Headers.Range = new RangeHeaderValue(2, 5);
        mismatch.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse("\"other\""));
        using var result = await client.SendAsync(mismatch);
        await Assert.That(await result.Content.ReadAsStringAsync()).IsEqualTo("0123456789");
        await Assert.That(server.Count).IsEqualTo(2);
    }

    [Test]
    public async Task PartialResponseOnlyAnswersCoveredRangesAcrossRestart()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var server = new Server((request, _) => {
                var response = Reply("23456", "max-age=600", "\"v1\"");
                response.StatusCode = HttpStatusCode.PartialContent;
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(2, 6, 10);
                return response;
            });
            async Task<(HttpStatusCode, string)> Fetch(HttpClient client, long from, long to) {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/page");
                request.Headers.Range = new RangeHeaderValue(from, to);
                using var response = await client.SendAsync(request);
                return (response.StatusCode, await response.Content.ReadAsStringAsync());
            }
            using (var first = new HttpClient(new BrowserHttpCache(folder.FullName).Wrap(server)))
                await Assert.That(await Fetch(first, 2, 6)).IsEqualTo((HttpStatusCode.PartialContent, "23456"));
            using (var reopened = new HttpClient(new BrowserHttpCache(folder.FullName).Wrap(server)))
            {
                await Assert.That(await Fetch(reopened, 3, 4)).IsEqualTo((HttpStatusCode.PartialContent, "34"));
                await Assert.That(server.Count).IsEqualTo(1);
                await Fetch(reopened, 0, 1);
                await Assert.That(server.Count).IsEqualTo(2);
            }
        }
        finally { folder.Delete(recursive: true); }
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
