using System.Collections.Concurrent;
using System.Net;
using System.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class BonBonTests
{
    private sealed class SiteHandler : HttpMessageHandler
    {
        public readonly ConcurrentDictionary<string, int> Requests = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.AddOrUpdate(path, 1, (_, count) => count + 1);
            var content = path switch
            {
                "/.well-known/bonbon.json" => """{"urlSearch":"/root-search"}""",
                "/blog/.well-known/bonbon.json" => """
                    {"urlSearch":"/search","urlUpdateSocket":"wss://updates.example/","urlMirrorOf":"https://mirror.example/news/"}
                    """,
                "/blog/2026/local/.well-known/bonbon.json" => """{"urlSearch":"/local-search"}""",
                "/blog/.well-known/toc.opml" => """
                    <opml><body><outline type="include" url="/dates.opml"/></body></opml>
                    """,
                "/dates.opml" => """
                    <opml><body><outline type="calendarYear" name="2026">
                    <outline type="calendarMonth" name="02">
                      <outline type="calendarDay" name="28" url="/blog/2026/02/28.md"/>
                      <outline type="calendarDay" name="29" url="/bad-date.md"/>
                    </outline></outline></body></opml>
                    """,
                _ => null
            };
            return Task.FromResult(new HttpResponseMessage(content == null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(content ?? "")
            });
        }
    }

    [Test]
    public async Task NestedPageInheritsCollectionSettingsAndMirrorBase()
    {
        var handler = new SiteHandler();
        using var http = new HttpClient(handler);
        var site = new BonBonSite(http, CancellationToken.None);
        var page = new Uri("https://site.example/blog/2026/02/28.md");
        var info = await site.GetAsync(page, CancellationToken.None);
        await Assert.That(info.Search?.AbsolutePath).IsEqualTo("/search");
        await Assert.That(info.UpdateSocket?.Host).IsEqualTo("updates.example");
        await Assert.That(info.MapMirror(new Uri("https://mirror.example/news/2026/02/28.md"))).IsEqualTo(page);
        await Assert.That(info.Contents[0].Date).IsEqualTo(new DateOnly(2026, 2, 28));
        await Assert.That(info.Contents[1].Date).IsNull();
        await Assert.That(info.Neighbors(page).Next?.AbsolutePath).IsEqualTo("/bad-date.md");

        var local = await site.GetAsync(new Uri("https://site.example/blog/2026/local/post.md"), CancellationToken.None);
        await Assert.That(local.Search?.AbsolutePath).IsEqualTo("/local-search");
        await Assert.That(local.UpdateSocket).IsEqualTo(info.UpdateSocket);
        await Assert.That(handler.Requests["/blog/.well-known/bonbon.json"]).IsEqualTo(2);
        await Assert.That(handler.Requests["/dates.opml"]).IsEqualTo(2);
    }

    [Test]
    public async Task MetadataProbesAreBoundedForDeepPaths()
    {
        var handler = new SiteHandler();
        using var http = new HttpClient(handler);
        var site = new BonBonSite(http, CancellationToken.None);
        var path = string.Concat(Enumerable.Repeat("sub/", 100));
        var info = await site.GetAsync(new Uri($"https://site.example/blog/{path}post.md"), CancellationToken.None);
        await Assert.That(info.Search?.AbsolutePath).IsEqualTo("/search");
        await Assert.That(handler.Requests.Count).IsLessThanOrEqualTo(21);
    }

    [Test]
    [Arguments("text/plain", "Page\n  moved", "Page moved")]
    [Arguments("text/html", "<h1>404 Not Found</h1> <p>Page moved</p>", "Page moved")]
    [Arguments("text/html", "<p>Page moved</p><script>ignored</script>", "Page moved")]
    [Arguments("application/problem+json", "{\"detail\":\"Page moved\"}", "Page moved")]
    [Arguments("application/json", "{", "")]
    [Arguments("application/octet-stream", "binary", "")]
    public async Task ErrorIncludesOnlyReadableDetails(string media, string body, string detail)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent(body, Encoding.UTF8, media)
        };
        var message = await BonBonTransport.ErrorMessageAsync(response, CancellationToken.None);
        await Assert.That(message).IsEqualTo("HTTP 404 Not Found" + (detail.Length == 0 ? "" : " — " + detail));
    }

    [Test]
    public async Task HomePageDefaultsAndRespectsProfileConfiguration()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var profile = new BonBonProfile(folder.FullName);
            await Assert.That(profile.Settings().HomeAddress?.AbsoluteUri).IsEqualTo("https://dave.writersweb.org/");
            File.WriteAllText(Path.Combine(folder.FullName, "config.json"), """
                {"urlHomePage":"https://example.test/home.md","stylesheet":"reader"}
                """);
            await Assert.That(profile.Settings().HomeAddress?.AbsoluteUri).IsEqualTo("https://example.test/home.md");
            profile.SelectStylesheet("book");
            await Assert.That(new BonBonProfile(folder.FullName).Settings().HomeAddress?.AbsoluteUri).IsEqualTo("https://example.test/home.md");
            File.WriteAllText(Path.Combine(folder.FullName, "config.json"), """{"urlHomePage":"javascript:alert(1)"}""");
            await Assert.That(profile.Settings().HomeAddress).IsNull();
            File.WriteAllText(Path.Combine(folder.FullName, "config.json"), """{"urlHomePage":"https://user:pass@example.test/"}""");
            await Assert.That(profile.Settings().HomeAddress).IsNull();
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public async Task NewProfileUsesReaderAndPreservesExistingStyles()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var profile = new BonBonProfile(folder.FullName);
            await Assert.That(profile.Settings().Stylesheet).IsEqualTo("reader");
            var config = File.ReadAllText(Path.Combine(folder.FullName, "config.json"));
            await Assert.That(config).Contains("\"stylesheet\": \"reader\"");
            await Assert.That(profile.Stylesheets().Count).IsEqualTo(5);
            var basic = Path.Combine(folder.FullName, "stylesheets", "basic.css");
            File.WriteAllText(basic, "body{color:green}");
            profile.SelectStylesheet("basic");
            var reopened = new BonBonProfile(folder.FullName);
            await Assert.That(await reopened.ReadCssAsync(CancellationToken.None)).IsEqualTo("body{color:green}");
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public async Task EditorReadsExistingReturnTokens()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var tokens = folder.CreateSubdirectory("editor-returns");
            var id = Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(tokens.FullName, id + ".json"), $$"""
                {"Domain":"editor.example","Page":"https://example.com/post","NewPost":true,"Created":"{{DateTimeOffset.UtcNow:O}}"}
                """);
            var result = BonBonEditor.Consume(new BonBonProfile(folder.FullName), new Uri($"bon://example.com/?returnToken={id}"));
            await Assert.That(result?.Page.AbsoluteUri).IsEqualTo("https://example.com/post");
            await Assert.That(result?.NewPost).IsTrue();
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public async Task HandlerReceivesOriginalOptionNamesAndHeaderKeys()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var handler = folder.CreateSubdirectory("handlers/user/demo");
            File.WriteAllText(Path.Combine(handler.FullName, "config.json"), """{"label":"test"}""");
            File.WriteAllText(Path.Combine(handler.FullName, "handler.js"), """
                function handler(o, callback) {
                    callback(null, { htmltext: "ok", title: [o.pagetext, o.url, o.urlActual, o.contentType,
                        o.extension, o.headers["X-Test"], o.config.label, typeof o.version].join("|") });
                }
                """);
            var result = BonBonHandlers.Render(folder.FullName, "text", new Uri("https://example.com/a"),
                new Uri("https://example.com/b"), "text/plain", "demo",
                new Dictionary<string, string> { ["X-Test"] = "value" }, CancellationToken.None);
            await Assert.That(result?.Title).IsEqualTo("text|https://example.com/a|https://example.com/b|text/plain|demo|value|test|string");
        }
        finally { folder.Delete(recursive: true); }
    }
}
