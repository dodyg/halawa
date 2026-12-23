using System.Diagnostics;
using Halawa;
using Starling.Common;
using Starling.Engine;

var address = args.FirstOrDefault(arg => !arg.StartsWith("--")) ?? "https://dave.writersweb.org/scripting/";
var prefetch = !args.Contains("--no-prefetch");
Console.WriteLine($"URL: {address}; metadata prefetch: {prefetch}");
for (var run = 1; run <= 5; run++)
{
    using var transport = new BonBonTransport(BonBonProfile.Shared, action => Console.Error.WriteLine($"Action: {action}"));
    await using var page = new PageSession(new RenderOptions(new ViewportSize(1200, 800)) { HttpTransport = transport });
    var clock = Stopwatch.StartNew();
    var result = await page.NavigateAsync(address, CancellationToken.None);
    var initial = clock.ElapsedMilliseconds;
    if (result.IsOk && result.Value.Navigation is NavigationResult.Download { Response: var download } &&
        BonBonDocument.IsMarkdown(BonBonDocument.MediaType(download.MimeType), "") &&
        Uri.TryCreate(download.Url, UriKind.Absolute, out var url) && BonBonDocument.WebUri(url) is not null)
    {
        if (prefetch)
            transport.PrepareSite(url);
        result = await page.NavigateAsync(transport.Open(url), CancellationToken.None);
    }
    if (!result.IsOk)
        throw new InvalidOperationException($"Navigation failed: {result.Error}");
    var navigation = clock.ElapsedMilliseconds;
    using var frame = await page.BitmapOutput.AcquireAsync(CancellationToken.None);
    Console.WriteLine($"{run}: initial={initial} ms, navigation={navigation} ms, first frame={clock.ElapsedMilliseconds} ms ({frame.View.Width}x{frame.View.Height})");
}
