using System.Net;
using System.Text;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Halawa;

internal sealed partial class BonBonTransport
{
    private readonly Lock pdfGate = new();
    private readonly Dictionary<Uri, byte[]> pdfs = new();

    private async Task<HttpResponseMessage> PdfAsync(Uri route, Uri address, string title, HttpContent content, CancellationToken token)
    {
        var bytes = await BonBonDocument.ReadBytesAsync(content, 52_428_800, token);
        try
        {
            using var stream = await PdfStreamAsync(bytes, token);
            var document = await PdfDocument.LoadFromStreamAsync(stream).AsTask(token);
            lock (pdfGate)
            {
                if (pdfs.Count == 3 && !pdfs.ContainsKey(address))
                    pdfs.Remove(pdfs.Keys.First());
                pdfs[address] = bytes;
            }
            var body = new StringBuilder($"<h1>{Encode(title)}</h1><p><a href=\"{Encode(Route("download", address).AbsoluteUri)}\">Download PDF</a></p>");
            var pageUrl = Route("pdf", address).AbsoluteUri;
            for (uint index = 0; index < document.PageCount; index++)
            {
                using var page = document.GetPage(index);
                var url = pageUrl + "?page=" + index;
                body.Append($"<figure><img src=\"{Encode(url)}\" loading=\"lazy\" width=\"{(int)page.Size.Width}\" height=\"{(int)page.Size.Height}\" alt=\"Page {index + 1}\"></figure>");
            }
            return await BuildAsync(route, new(address, title), body.ToString(), token, pageClass: "page pdf-page");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return await BuildAsync(route, new(address, title, Warning: $"The PDF could not be opened. {error.Message}"),
                $"<p><a href=\"{Encode(Route("download", address).AbsoluteUri)}\">Download PDF</a></p>", token);
        }
    }

    private async Task<HttpResponseMessage> PdfImageAsync(Uri route, Uri address, CancellationToken token)
    {
        if (!route.Query.StartsWith("?page=", StringComparison.Ordinal) || !uint.TryParse(route.Query.AsSpan(6), out var index))
            return new HttpResponseMessage(HttpStatusCode.NotFound);

        byte[]? bytes;
        lock (pdfGate)
            bytes = pdfs.GetValueOrDefault(address);
        if (bytes is null)
            return new HttpResponseMessage(HttpStatusCode.NotFound);

        try
        {
            using var stream = await PdfStreamAsync(bytes, token);
            var document = await PdfDocument.LoadFromStreamAsync(stream).AsTask(token);
            if (index >= document.PageCount)
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            using var page = document.GetPage(index);
            using var image = new InMemoryRandomAccessStream();
            var scale = Math.Min(1600 / page.Size.Width, 2400 / page.Size.Height);
            await page.RenderToStreamAsync(image, new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale)
            }).AsTask(token);
            image.Seek(0);
            using var data = new DataReader(image);
            var length = await data.LoadAsync((uint)image.Size).AsTask(token);
            var output = new byte[length];
            data.ReadBytes(output);
            return BonBonDocument.ImageType(output) is { } type ? Image(output, type) : new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new HttpResponseMessage(HttpStatusCode.UnsupportedMediaType);
        }
    }

    private static async Task<InMemoryRandomAccessStream> PdfStreamAsync(byte[] bytes, CancellationToken token)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            using var writer = new DataWriter(stream);
            writer.WriteBytes(bytes);
            await writer.StoreAsync().AsTask(token);
            writer.DetachStream();
            stream.Seek(0);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
