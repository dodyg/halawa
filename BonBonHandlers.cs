using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Jint;
using Jint.Constraints;
using Jint.Runtime;

namespace Halawa;

internal static partial class BonBonHandlers
{
    internal sealed record Result(string? Html, string? Title, string? Error);

    private sealed record HandlerOptions(
        [property: JsonPropertyName("pagetext")] string PageText,
        string Url, string UrlActual, string ContentType, string Extension,
        IReadOnlyDictionary<string, string> Headers, JsonElement Config, string Version);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(HandlerOptions))]
    private partial class HandlerJsonContext : JsonSerializerContext;

    private const int MaxScriptBytes = 128 * 1024;
    private const int MaxConfigBytes = 64 * 1024;
    private const int MaxMetadataChars = 64 * 1024;
    private const int MaxPageChars = 1024 * 1024;
    private const int MaxHtmlChars = 2 * 1024 * 1024;
    private const int MaxHtmlDepth = 128;
    private const int MaxHtmlTokens = 100_000;
    private const int MaxLabelChars = 4096;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> InitializedFolders = new(StringComparer.Ordinal);
    private static readonly string Version = typeof(BonBonHandlers).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    private const string EscapeHtml = """
        // Copy this folder to handlers/user to customize it.
        function escapeHtml(text) {
            return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
        }
        """;

    private static readonly string JavaScriptHandler = EscapeHtml + "\n" + """
        function handler(options, callback) {
            callback(undefined, {
                htmltext: '<pre><code class="language-javascript">' + escapeHtml(options.pagetext) + '</code></pre>'
            });
        }
        """;

    private static readonly string JsonHandler = EscapeHtml + "\n" + """
        function handler(options, callback) {
            let value;
            try {
                value = JSON.parse(options.pagetext);
            } catch (error) {
                callback({ message: "The file isn't valid JSON: " + error.message });
                return;
            }
            const spaces = typeof options.config?.ctSpaces === "number" ? options.config.ctSpaces : 4;
            const listing = escapeHtml(JSON.stringify(value, null, spaces));
            callback(undefined, { htmltext: '<pre><code class="language-json">' + listing + '</code></pre>' });
        }
        """;

    // Run property access and length checks inside Jint's constraints. The host only reads
    // its own array of bounded strings, even when a handler provides getters or proxies.
    private const string CreateRunner = """
        (json, htmlLimit, labelLimit) => {
            delete globalThis.Atomics;
            delete globalThis.SharedArrayBuffer;
            const options = JSON.parse(json);
            function message(error) {
                const text = typeof error === "string" ? error : error?.message;
                return typeof text === "string" && text.length && text.length <= labelLimit
                    ? text : "The page handler reported an error.";
            }
            return () => {
                if (typeof handler !== "function")
                    return () => [null, null, "handler.js has no function named handler."];

                let reply;
                let called = false;
                try {
                    handler(options, (error, data) => {
                        if (called) return;
                        called = true;
                        if (error) {
                            reply = [null, null, message(error)];
                            return;
                        }
                        const html = data?.htmltext;
                        if (typeof html !== "string" || html.length > htmlLimit) {
                            reply = [null, null, typeof html === "string"
                                ? "The page handler's HTML exceeds the size limit."
                                : "The page handler did not return string htmltext."];
                            return;
                        }
                        const title = data.title;
                        reply = [html, typeof title === "string" && title.length <= labelLimit ? title : null, null];
                    });
                } catch (error) {
                    reply ??= [null, null, message(error)];
                }
                return () => reply ?? [null, null, "The page handler did not complete its callback."];
            };
        }
        """;

    private static readonly HashSet<string> AllowedElements = new(StringComparer.Ordinal)
    {
        "a", "abbr", "address", "article", "aside", "b", "bdi", "bdo", "blockquote", "br",
        "caption", "cite", "code", "col", "colgroup", "dd", "del", "details", "dfn", "div",
        "dl", "dt", "em", "figcaption", "figure", "footer", "h1", "h2", "h3", "h4", "h5",
        "h6", "header", "hr", "i", "img", "ins", "kbd", "li", "main", "mark", "nav", "ol",
        "p", "pre", "q", "rp", "rt", "ruby", "s", "samp", "section", "small", "span", "strong",
        "sub", "summary", "sup", "table", "tbody", "td", "tfoot", "th", "thead", "time", "tr",
        "u", "ul", "var", "wbr"
    };

    private static readonly HashSet<string> DiscardSubtrees = new(StringComparer.Ordinal)
    {
        "applet", "audio", "button", "embed", "form", "frame", "frameset", "iframe", "noembed",
        "noframes", "noscript", "object", "plaintext", "script", "select", "style", "template",
        "textarea", "video", "xmp"
    };

    // Call at startup to make the examples available before the first navigation.
    internal static void Initialize(string dataFolder)
    {
        string root = Path.GetFullPath(Path.Combine(dataFolder, "handlers"));
        lock (InitializedFolders)
        {
            if (InitializedFolders.Contains(root))
                return;

            Directory.CreateDirectory(Path.Combine(root, "user"));
            string jsonFolder = Path.Combine(root, "system", "json");
            string jsFolder = Path.Combine(root, "system", "js");
            Directory.CreateDirectory(jsonFolder);
            Directory.CreateDirectory(jsFolder);
            WriteBundledFile(Path.Combine(jsonFolder, "handler.js"), JsonHandler);
            WriteBundledFile(Path.Combine(jsonFolder, "config.json"), """{ "ctSpaces": 4 }""");
            WriteBundledFile(Path.Combine(jsFolder, "handler.js"), JavaScriptHandler);
            InitializedFolders.Add(root);
        }
    }

    internal static Result? Render(
        string dataFolder,
        string pageText,
        Uri requestedUrl,
        Uri actualUrl,
        string contentType,
        string extension,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (extension.StartsWith('.'))
            extension = extension[1..];
        if (extension.Length is 0 or > 64 || !extension.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return null;
        extension = extension.ToLowerInvariant();

        try
        {
            Initialize(dataFolder);
            string root = Path.Combine(dataFolder, "handlers");
            string folder = Path.Combine(root, "user", extension);
            string? script = ReadOptionalFile(Path.Combine(folder, "handler.js"), MaxScriptBytes);
            if (script is null && extension is ("json" or "js"))
            {
                folder = Path.Combine(root, "system", extension);
                script = ReadOptionalFile(Path.Combine(folder, "handler.js"), MaxScriptBytes);
            }
            if (script is null)
                return null;
            if (pageText.Length > MaxPageChars || !MetadataFits(requestedUrl, actualUrl, contentType, headers))
                return Failure("The page handler's input exceeds the size limit.");

            string config = ReadOptionalFile(Path.Combine(folder, "config.json"), MaxConfigBytes) ?? "{}";
            using var configDocument = JsonDocument.Parse(config);
            var handlerOptions = new HandlerOptions(pageText, requestedUrl.AbsoluteUri, actualUrl.AbsoluteUri,
                contentType, extension, headers, configDocument.RootElement, Version);
            string optionsJson = JsonSerializer.Serialize(handlerOptions, HandlerJsonContext.Default.HandlerOptions);

            var deadline = new OperationDeadlineConstraint();
            deadline.Begin(Timeout, token);
            using var engine = new Engine(options =>
            {
                options.Constraint(deadline);
                options.DisableStringCompilation();
                options.LimitMemory(64 * 1024 * 1024);
                options.MaxStatements(1_000_000);
                options.LimitRecursion(64);
                options.MaxArraySize(1_000_000);
                options.MaxJsonParseDepth(128);
                options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(250));
                options.Constraints.StackOverflowGuard = true;
                options.Constraints.PromiseTimeout = Timeout;
                options.AgentCanSuspend = false;
            });
            var runner = engine.Call(engine.Evaluate(CreateRunner), optionsJson, MaxHtmlChars, MaxLabelChars);
            engine.Execute(script, "handler.js");
            var readReply = engine.Call(runner);
            // A script entry drains pending Promise callbacks under the engine's constraints.
            engine.Execute(";");
            var answer = engine.Call(readReply).AsArray();
            deadline.Check();
            var html = answer.Get("0");
            var title = answer.Get("1");
            var error = answer.Get("2");
            return html.IsString()
                ? new(Sanitize(html.AsString(), deadline), title.IsString() ? title.AsString() : null, null)
                : Failure(error.AsString());
        }
        catch (TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return Failure("The page handler exceeded its 5-second time limit.");
        }
        catch (JsonException ex)
        {
            token.ThrowIfCancellationRequested();
            return Failure("The handler's config.json is invalid: " + ex.Message);
        }
        catch (Exception ex) when (ex is JintException or Acornima.ParseErrorException
            or IOException or UnauthorizedAccessException or DecoderFallbackException
            or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            token.ThrowIfCancellationRequested();
            string message = ex.Message;
            return Failure(message.Length <= MaxLabelChars ? message : message[..MaxLabelChars]);
        }
    }

    private static Result Failure(string message) => new(null, null, message);

    private static bool MetadataFits(Uri requestedUrl, Uri actualUrl, string contentType,
        IReadOnlyDictionary<string, string> headers)
    {
        long length = (long)requestedUrl.AbsoluteUri.Length + actualUrl.AbsoluteUri.Length + contentType.Length;
        foreach (var (name, value) in headers)
        {
            length += (long)name.Length + value.Length + 1;
            if (length > MaxMetadataChars)
                return false;
        }
        return length <= MaxMetadataChars;
    }

    private static void WriteBundledFile(string path, string text)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text, Utf8);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string? ReadOptionalFile(string path, int maxBytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            long length = stream.Length;
            if (length > maxBytes)
                throw new IOException($"{Path.GetFileName(path)} exceeds the page handler size limit.");
            byte[] bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
                throw new IOException($"{Path.GetFileName(path)} changed while being read.");
            return Utf8.GetString(bytes.AsSpan().StartsWith("\uFEFF"u8) ? bytes.AsSpan(3) : bytes);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string Sanitize(string html, OperationDeadlineConstraint deadline)
    {
        int tokens = 0;
        var parser = new HtmlParser(new HtmlParserOptions
        {
            MaximumDepth = MaxHtmlDepth,
            DisableElementPositionTracking = true,
            OnToken = (_, _) =>
            {
                deadline.Check();
                if (++tokens > MaxHtmlTokens)
                    throw new IOException("The page handler's HTML contains too many tokens.");
            }
        });
        var document = parser.ParseDocument(string.Empty);
        var output = new StringBuilder();
        foreach (var node in parser.ParseFragment(html, document.Body!))
            AppendSafeNode(node, output, deadline, 0);
        deadline.Check();
        return output.ToString();
    }

    private static void AppendSafeNode(INode node, StringBuilder output, OperationDeadlineConstraint deadline, int depth)
    {
        deadline.Check();
        if (depth > MaxHtmlDepth)
            throw new IOException("The page handler's HTML is nested too deeply.");

        if (node is IText text)
            output.Append(WebUtility.HtmlEncode(text.Data));

        if (node is IElement element && element.NamespaceUri == "http://www.w3.org/1999/xhtml")
        {
            string tag = element.LocalName;
            if (DiscardSubtrees.Contains(tag))
                return;

            bool allowed = AllowedElements.Contains(tag);
            if (allowed)
            {
                output.Append('<').Append(tag);
                foreach (var attribute in element.Attributes)
                {
                    if (attribute.NamespaceUri is null && IsAllowedAttribute(tag, attribute.LocalName, attribute.Value))
                        output.Append(' ').Append(attribute.LocalName).Append("=\"")
                            .Append(WebUtility.HtmlEncode(attribute.Value)).Append('"');
                }
                output.Append('>');
                if (tag == "pre" && element.FirstChild is IText first && first.Data.StartsWith('\n'))
                    output.Append('\n');
            }
            for (var child = element.FirstChild; child is not null; child = child.NextSibling)
                AppendSafeNode(child, output, deadline, depth + 1);
            if (allowed && tag is not ("br" or "col" or "hr" or "img" or "wbr"))
                output.Append("</").Append(tag).Append('>');
        }

        if (output.Length > MaxHtmlChars)
            throw new IOException("The sanitized page handler HTML exceeds the size limit.");
    }

    private static bool IsAllowedAttribute(string tag, string name, string value) => name switch
    {
        "title" or "lang" or "dir" => true,
        "class" => tag == "code" && value.StartsWith("language-", StringComparison.Ordinal)
            && value.Length > "language-".Length
            && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+' or '#'),
        "id" => value.Length <= MaxLabelChars && !value.Any(char.IsWhiteSpace),
        "href" => tag == "a" && SafeUrl(value, allowContactLinks: true),
        "src" => tag == "img" && SafeUrl(value, allowContactLinks: false),
        "alt" or "width" or "height" => tag == "img",
        "colspan" or "rowspan" => tag is "td" or "th",
        "scope" => tag == "th",
        "span" => tag is "col" or "colgroup",
        "start" or "reversed" => tag == "ol",
        "value" => tag == "li",
        "open" => tag == "details",
        "datetime" => tag is "time" or "del" or "ins",
        _ => false
    };

    private static bool SafeUrl(string value, bool allowContactLinks)
    {
        ReadOnlySpan<char> url = value.AsSpan().Trim(" \t\r\n\f");
        foreach (char c in url)
        {
            if (char.IsControl(c) || c == '\\')
                return false;
        }
        int separator = url.IndexOfAny(":/?#");
        if (separator < 0 || url[separator] != ':')
            return true;
        var scheme = url[..separator];
        return scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
            || allowContactLinks && (scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase)
                || scheme.Equals("tel", StringComparison.OrdinalIgnoreCase));
    }
}
