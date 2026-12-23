using System.Net;
using System.Text;
using Goo;
using Starling.Common;
using Starling.Engine;
using AxRole = Starling.Engine.Accessibility.AccessibilityRole;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class LinkPreviewTests
{
    private sealed class Fixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent("<h1><a href='/next'>Next page</a></h1>", Encoding.UTF8, "text/html")
            });
    }

    [Test]
    public async Task ResolvesRelativeLinkFromRenderedPage()
    {
        using var fixture = new Fixture();
        using var transport = new BonBonTransport(BonBonProfile.Shared, _ => { });
        await using var page = new PageSession(new RenderOptions(new ViewportSize(800, 600)) { HttpTransport = fixture });
        var result = await page.NavigateAsync("https://example.test/start", CancellationToken.None);
        await Assert.That(result.IsOk).IsTrue();
        using var frame = await page.BitmapOutput.AcquireAsync(CancellationToken.None);
        var tree = await page.GetAccessibilityTreeAsync(CancellationToken.None);
        var heading = BrowserWindow.AccessibilityNodes(tree).First(node => node.Role == AxRole.Heading);
        var point = new Point(heading.Bounds.X + 5, heading.Bounds.Y + heading.Bounds.Height / 2);
        await page.MoveAsync(point.X, point.Y, CancellationToken.None);
        var target = await BrowserWindow.LinkAtAsync(page, transport, point, CancellationToken.None);
        await Assert.That(target?.AbsoluteUri).IsEqualTo("https://example.test/next");
    }
}
