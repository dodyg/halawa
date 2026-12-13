using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Jint;
using Jint.Constraints;
using Jint.Runtime;

namespace Halawa;

internal static class BonBonSyntax
{
    // Bound both work and the number of elements handed to the renderer. Large files
    // remain available as plain text, rather than delaying navigation.
    internal const int MaxSourceChars = 32 * 1024;
    private const int MaxResultChars = 512 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);
    private static readonly Lazy<string> Script = new(() =>
    {
        using var stream = typeof(BonBonSyntax).Assembly.GetManifestResourceStream("Halawa.Highlight.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    // Precede the user's stylesheet, so its colors can override these defaults.
    internal const string Css = """
        .hljs-comment,.hljs-quote{color:#52636e;font-style:italic}
        .hljs-keyword,.hljs-selector-tag,.hljs-subst{color:#8c2462}
        .hljs-string,.hljs-attr,.hljs-template-tag,.hljs-template-variable,.hljs-addition{color:#126330}
        .hljs-number,.hljs-literal,.hljs-variable,.hljs-attribute,.hljs-type{color:#81480b}
        .hljs-title,.hljs-section,.hljs-name,.hljs-selector-id,.hljs-selector-class{color:#164e92}
        .hljs-built_in,.hljs-builtin-name,.hljs-symbol,.hljs-bullet,.hljs-link,.hljs-meta{color:#665099}
        .hljs-deletion{color:#a12222}.hljs-emphasis{font-style:italic}.hljs-strong{font-weight:bold}
        """;

    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["html"] = "xml", ["htm"] = "xml", ["xml"] = "xml", ["opml"] = "xml", ["svg"] = "xml",
        ["json"] = "json", ["js"] = "javascript", ["mjs"] = "javascript", ["javascript"] = "javascript",
        ["css"] = "css", ["yaml"] = "yaml", ["yml"] = "yaml", ["py"] = "python", ["python"] = "python",
        ["sh"] = "bash", ["bash"] = "bash", ["c"] = "c", ["h"] = "c", ["cpp"] = "cpp", ["c++"] = "cpp",
        ["cs"] = "csharp", ["csharp"] = "csharp", ["php"] = "php", ["rb"] = "ruby", ["ruby"] = "ruby",
        ["go"] = "go", ["rs"] = "rust", ["rust"] = "rust", ["java"] = "java", ["ts"] = "typescript",
        ["tsx"] = "typescript", ["typescript"] = "typescript", ["sql"] = "sql", ["ini"] = "ini", ["toml"] = "ini"
    };

    internal static string? Language(string extension, string media)
    {
        if (Languages.TryGetValue(extension.TrimStart('.'), out var language))
            return language;
        if (media is "text/html" or "application/xhtml+xml" or "application/xml" or "text/xml" || media.EndsWith("+xml", StringComparison.OrdinalIgnoreCase))
            return "xml";
        if (media is "application/json" or "text/json" || media.EndsWith("+json", StringComparison.OrdinalIgnoreCase))
            return "json";
        if (media is "application/javascript" or "application/x-javascript" or "text/javascript")
            return "javascript";
        if (media == "text/css")
            return "css";
        return null;
    }

    internal static string Source(string text, string? language, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var colored = Highlight(text, language, token);
        return colored is null ? BonBonDocument.Source(text) : $"<pre><code class=\"hljs\">{colored}</code></pre>";
    }

    internal static string HandlerListing(string html, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!html.Contains("language-", StringComparison.Ordinal))
            return html;
        var body = new HtmlParser().ParseDocument(html).Body;
        if (body is null || body.Children.Length != 1 || body.Children[0].LocalName != "pre" ||
            body.ChildNodes.Any(node => node.NodeType == NodeType.Text && !string.IsNullOrWhiteSpace(node.TextContent)))
            return html;
        var pre = body.Children[0];
        var code = pre.QuerySelector("code[class]");
        var name = code?.ClassList.FirstOrDefault(value => value.StartsWith("language-", StringComparison.Ordinal));
        if (name is null || !Languages.TryGetValue(name["language-".Length..], out var language))
            return html;
        var colored = Highlight(pre.TextContent, language, token);
        return colored is null ? html : $"<pre><code class=\"hljs\">{colored}</code></pre>";
    }

    private static string? Highlight(string text, string? language, CancellationToken token)
    {
        if (language is null || text.Length > MaxSourceChars)
            return null;
        token.ThrowIfCancellationRequested();
        try
        {
            var deadline = new OperationDeadlineConstraint();
            deadline.Begin(Timeout, token);
            using var engine = new Engine(options =>
            {
                options.Constraint(deadline);
                options.DisableStringCompilation();
                options.LimitMemory(128 * 1024 * 1024);
                options.MaxStatements(10_000_000);
                options.RegexTimeoutInterval(TimeSpan.FromMilliseconds(200));
            });
            engine.Execute(Script.Value);
            var highlight = engine.Evaluate("(text, language) => hljs.highlight(text, {language, ignoreIllegals:true}).value");
            var result = engine.Call(highlight, text, language).AsString();
            deadline.Check();
            return result.Length <= MaxResultChars ? result : null;
        }
        catch (Exception error) when (error is JintException or Acornima.ParseErrorException or TimeoutException or RegexMatchTimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
