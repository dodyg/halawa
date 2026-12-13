using System.Buffers;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Halawa;

internal static partial class BonBonDocument
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseAutoLinks().Build();
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".css", ".js", ".mjs", ".json", ".xml", ".opml", ".yaml", ".yml", ".py", ".sh", ".c", ".h",
        ".cpp", ".cs", ".php", ".rb", ".go", ".rs", ".java", ".ts", ".tsx", ".sql", ".ini", ".toml", ".csv", ".log"
    };

    [GeneratedRegex(@"\{\{\s*page\.([\w:.-]+)\s*\}\}")]
    private static partial Regex Macro();

    [GeneratedRegex(@"[\\`*_{}\[\]<>!|]")]
    private static partial Regex MarkdownPunctuation();

    public static (string Body, IReadOnlyDictionary<string, string> Fields) SplitFrontMatter(string source)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!source.AsSpan().TrimStart('\uFEFF').StartsWith("---", StringComparison.Ordinal))
            return (source, fields);

        using var lines = new StringReader(source.TrimStart('\uFEFF'));
        if (lines.ReadLine()?.TrimEnd() != "---")
            return (source, fields);

        var yaml = new StringBuilder();
        while (lines.ReadLine() is { } line && yaml.Length <= 65_536)
        {
            if (line.TrimEnd() != "---")
            {
                yaml.AppendLine(line);
                continue;
            }

            try
            {
                var stream = new YamlStream();
                stream.Load(new StringReader(yaml.ToString()));
                if (stream.Documents.FirstOrDefault()?.RootNode is YamlMappingNode mapping)
                {
                    foreach (var (key, value) in mapping.Children)
                    {
                        if (key is YamlScalarNode { Value: { } name } && value is YamlScalarNode { Value: { } text })
                            fields[name] = text;
                    }
                }
                return (lines.ReadToEnd(), fields);
            }
            catch (YamlException) { return (source, fields); }
        }
        return (source, fields);
    }

    public static string MarkdownHtml(string source, IReadOnlyDictionary<string, string> fields)
    {
        source = Macro().Replace(source, match => fields.TryGetValue(match.Groups[1].Value, out var value)
            ? MarkdownPunctuation().Replace(value, punctuation => "\\" + punctuation.Value)
            : match.Value);

        var document = Markdown.Parse(source, Pipeline);
        foreach (var block in document.Descendants<HtmlBlock>().ToArray())
            block.Parent?.Remove(block);
        foreach (var inline in document.Descendants<HtmlInline>().ToArray())
            inline.Remove();

        return document.ToHtml(Pipeline);
    }

    internal static string HeadingSlug(ReadOnlySpan<char> text)
    {
        // Keep one separator per word boundary, even around punctuation-only words.
        Span<char> slug = text.Length <= 256 ? stackalloc char[text.Length] : new char[text.Length];
        var written = 0;
        var separator = false;
        foreach (var character in text.Trim())
        {
            if (char.IsWhiteSpace(character))
            {
                separator = true;
                continue;
            }
            if (separator)
            {
                slug[written++] = '-';
                separator = false;
            }
            var lower = char.ToLowerInvariant(character);
            if (char.IsLetterOrDigit(lower) || lower is '-' or '_')
                slug[written++] = lower;
        }
        return new string(slug[..written]);
    }

    public static string Rewrite(string html, Uri actual, Uri route, Uri? titleLink,
        Func<Uri, string> linkAddress, Func<Uri, string> imageAddress)
    {
        var document = new HtmlParser().ParseDocument(html);
        var body = document.Body!;
        foreach (var heading in body.QuerySelectorAll("h1,h2,h3,h4,h5,h6"))
        {
            var slug = HeadingSlug(heading.TextContent);
            if (slug.Length > 0 && document.GetElementById(slug) is null)
                heading.Id = slug;
        }
        if (titleLink is not null && body.QuerySelector("h1") is { } title && title.QuerySelector("a") is null)
        {
            var link = document.CreateElement("a");
            link.SetAttribute("href", titleLink.AbsoluteUri);
            foreach (var node in title.ChildNodes.ToArray())
                link.AppendChild(node);
            title.AppendChild(link);
        }

        foreach (var link in body.QuerySelectorAll("a[href]"))
        {
            var href = link.GetAttribute("href")!;
            if (href.StartsWith('#'))
                link.SetAttribute("href", new Uri(route, href).AbsoluteUri);
            else if (Resolve(actual, href) is { } address)
                link.SetAttribute("href", linkAddress(address));
            else
                link.RemoveAttribute("href");
        }
        foreach (var image in body.QuerySelectorAll("img[src]"))
        {
            var alt = image.GetAttribute("alt") ?? "";
            if (Resolve(actual, image.GetAttribute("src")) is not { } address)
            {
                image.Replace(document.CreateTextNode(alt));
                continue;
            }
            image.SetAttribute("src", imageAddress(address));
            var paragraph = image.ParentElement;
            if (paragraph?.LocalName != "p" || paragraph.Children.Length != 1 || paragraph.TextContent.Trim().Length != 0)
                continue;

            var figure = document.CreateElement("figure");
            figure.AppendChild(image);
            if (alt.Length > 0)
            {
                var caption = document.CreateElement("figcaption");
                caption.TextContent = alt;
                figure.AppendChild(caption);
            }
            paragraph.Replace(figure);
        }
        return body.InnerHtml;
    }

    public static Uri? Alternate(string html, Uri actual)
    {
        var document = new HtmlParser().ParseDocument(html);
        foreach (var link in document.Head!.QuerySelectorAll("link[rel~=alternate][href]"))
        {
            if (MediaType(link.GetAttribute("type")).Equals("text/markdown", StringComparison.OrdinalIgnoreCase) &&
                Resolve(actual, link.GetAttribute("href")) is { } address)
                return address;
        }
        return null;
    }

    public static Uri? Resolve(Uri baseUri, string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;
        if (address.StartsWith("bon://", StringComparison.OrdinalIgnoreCase))
            address = "https://" + address[6..];
        return Uri.TryCreate(baseUri, address, out var result) ? WebUri(result) : null;
    }

    public static Uri? WebUri(Uri? uri) => uri is { IsAbsoluteUri: true, Scheme: "http" or "https", UserInfo.Length: 0 } ? uri : null;
    public static ReadOnlySpan<char> MediaType(string? contentType)
    {
        var value = contentType.AsSpan();
        var end = value.IndexOf(';');
        return (end < 0 ? value : value[..end]).Trim();
    }

    public static bool IsMarkdown(ReadOnlySpan<char> media, ReadOnlySpan<char> extension) =>
        media.Equals("text/markdown", StringComparison.OrdinalIgnoreCase) ||
        media.Equals("text/x-markdown", StringComparison.OrdinalIgnoreCase) ||
        (media is "text/plain" or "application/octet-stream" or "binary/octet-stream" or "") && IsMarkdownExtension(extension);
    public static bool IsMarkdownExtension(ReadOnlySpan<char> extension) => extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
    public static bool IsHtml(string media, ReadOnlySpan<char> extension) => media is "text/html" or "application/xhtml+xml" ||
        (media is "text/plain" or "application/octet-stream" or "") &&
        (extension.Equals(".html", StringComparison.OrdinalIgnoreCase) || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase));
    public static bool IsText(string media, string extension) => media.StartsWith("text/", StringComparison.Ordinal) ||
        media.EndsWith("+xml", StringComparison.Ordinal) || media.EndsWith("+json", StringComparison.Ordinal) ||
        media is "application/xml" or "application/json" or "application/javascript" or "application/x-javascript" || TextExtensions.Contains(extension);

    public static string Source(string value) => $"<pre><code>{WebUtility.HtmlEncode(value)}</code></pre>";

    public static async Task<string> ReadTextAsync(HttpContent content, int limit, CancellationToken token)
    {
        var bytes = await ReadBufferAsync(content, limit, token);
        Encoding encoding;
        try { encoding = Encoding.GetEncoding(content.Headers.ContentType?.CharSet?.Trim('"') ?? "utf-8"); }
        catch (ArgumentException) { encoding = Encoding.UTF8; }
        token.ThrowIfCancellationRequested();
        // A BOM may override the declared charset. Keep StreamReader's detection
        // for those inputs and decode ordinary UTF-8 directly into the result.
        var data = bytes.AsSpan();
        if (encoding.CodePage == Encoding.UTF8.CodePage &&
            data is not ([0xEF, 0xBB, 0xBF, ..] or [0xFE, 0xFF, ..] or [0xFF, 0xFE, ..] or [0, 0, 0xFE, 0xFF, ..]))
            return encoding.GetString(data);

        using var reader = new StreamReader(new ReadOnlyMemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(token);
    }

    public static async Task<byte[]> ReadBytesAsync(HttpContent content, int limit, CancellationToken token)
    {
        var output = await ReadBufferAsync(content, limit, token);
        return output.Count == output.Array!.Length ? output.Array : output.ToArray();
    }

    private static async Task<ArraySegment<byte>> ReadBufferAsync(HttpContent content, int limit, CancellationToken token)
    {
        var length = content.Headers.ContentLength;
        if (length > limit)
            throw new IOException("This document is too large to display.");

        await using var stream = await content.ReadAsStreamAsync(token);
        // Read directly into the result for known lengths. Always probe for
        // additional data because custom content can report an inaccurate size.
        var bytes = GC.AllocateUninitializedArray<byte>((int)(length ?? 0));
        var used = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, token);
        if (used < bytes.Length)
            return new(bytes, 0, used);

        var buffer = ArrayPool<byte>.Shared.Rent(16_384);
        try
        {
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), token)) != 0)
            {
                if (count > limit - used)
                    throw new IOException("This document is too large to display.");
                if (used + count > bytes.Length)
                    Array.Resize(ref bytes, Math.Clamp(bytes.Length * 2, used + count, limit));
                buffer.AsSpan(0, count).CopyTo(bytes.AsSpan(used));
                used += count;
            }
            return new(bytes, 0, used);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public static string? ImageType(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [137, 80, 78, 71, 13, 10, 26, 10, ..]) return "image/png";
        if (bytes is [255, 216, 255, ..]) return "image/jpeg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return "image/gif";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return "image/webp";
        return null;
    }
}
