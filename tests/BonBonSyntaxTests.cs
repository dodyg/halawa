using AngleSharp.Html.Parser;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class BonBonSyntaxTests
{
    [Test]
    [Arguments("sample.opml", "application/xml", "<opml><outline text=\"hello\" /></opml>", false)]
    [Arguments("sample.json", "application/json", "{\"message\":\"hello\"}", false)]
    [Arguments("sample.html", "text/html", "<html><body>hello</body></html>", true)]
    public async Task ReaderAndSourceRoutesProduceColoredPages(string path, string media, string source, bool viewSource)
    {
        var folder = Directory.CreateTempSubdirectory();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = Task.Run(async () =>
            {
                using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))) { }
                var bytes = Encoding.UTF8.GetBytes(source);
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {media}; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, timeout.Token);
                await stream.WriteAsync(bytes, timeout.Token);
            }, timeout.Token);
            using var transport = new BonBonTransport(new BonBonProfile(folder.FullName), _ => { });
            using var client = new HttpClient(transport, disposeHandler: false);
            var url = new Uri($"http://127.0.0.1:{port}/{path}");
            using var response = await client.GetAsync(transport.Open(url, viewSource), timeout.Token);
            var html = await response.Content.ReadAsStringAsync(timeout.Token);
            await server;
            var doc = new HtmlParser().ParseDocument(html);
            await Assert.That(doc.QuerySelector("pre code span") is not null).IsTrue();
            await Assert.That(doc.QuerySelector("pre code")!.TextContent.Contains("hello")).IsTrue();
            await Assert.That(response.Headers.Contains("Content-Security-Policy")).IsTrue();
            await Assert.That(html.Contains(".hljs-comment")).IsTrue();
        }
        finally
        {
            listener.Stop();
            folder.Delete(recursive: true);
        }
    }

    [Test]
    [Arguments(".opml", "text/plain", "<opml><outline text=\"hello\" /></opml>")]
    [Arguments(".json", "application/json", "{\"message\":\"hello\",\"n\":42}")]
    [Arguments(".js", "text/javascript", "const value = 42; // hello")]
    [Arguments(".html", "text/html", "</code><script>alert('x')</script> & text")]
    public async Task KnownSourceIsColoredWithoutChangingOrExecutingText(string extension, string media, string source)
    {
        var html = BonBonSyntax.Source(source, BonBonSyntax.Language(extension, media), CancellationToken.None);
        var body = new HtmlParser().ParseDocument(html).Body!;
        await Assert.That(body.QuerySelector(".hljs") is not null).IsTrue();
        await Assert.That(body.QuerySelector("span") is not null).IsTrue();
        await Assert.That(body.QuerySelector("script")).IsNull();
        await Assert.That(body.QuerySelector("code")!.TextContent).IsEqualTo(source);
    }

    [Test]
    public async Task HandlerListingsAreColoredOnlyWhenRecognized()
    {
        const string listing = "<pre><code class=\"language-json\">{&quot;x&quot;: 1}</code></pre>";
        var colored = BonBonSyntax.HandlerListing(listing, CancellationToken.None);
        var body = new HtmlParser().ParseDocument(colored).Body!;
        await Assert.That(body.QuerySelector("span") is not null).IsTrue();
        await Assert.That(body.TextContent).IsEqualTo("{\"x\": 1}");
        const string page = "<h1>Title</h1><pre><code class=\"language-json\">{}</code></pre>";
        await Assert.That(BonBonSyntax.HandlerListing(page, CancellationToken.None)).IsEqualTo(page);
        const string unknown = "<pre><code class=\"language-unknown\">hello</code></pre>";
        await Assert.That(BonBonSyntax.HandlerListing(unknown, CancellationToken.None)).IsEqualTo(unknown);
    }

    [Test]
    public async Task UnsupportedAndLargeFilesRemainPlainText()
    {
        const string source = "<script>alert(1)</script>";
        await Assert.That(BonBonSyntax.Source(source, null, CancellationToken.None)).IsEqualTo(BonBonDocument.Source(source));
        var large = new string('x', BonBonSyntax.MaxSourceChars + 1);
        await Assert.That(BonBonSyntax.Source(large, "javascript", CancellationToken.None)).IsEqualTo(BonBonDocument.Source(large));
        await Assert.That(BonBonSyntax.Language("", "application/activity+json")).IsEqualTo("json");
        await Assert.That(BonBonSyntax.Language(".txt", "text/plain")).IsNull();
    }
}
