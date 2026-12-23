using System.Text.Json;
using System.Text.Json.Serialization;

namespace Halawa;

internal sealed class BonBonProfile
{
    public static BonBonProfile Shared { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Halawa", "BonBon"));

    private static readonly IReadOnlyDictionary<string, string> Styles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["reader"] = "body{font:18px/1.65 system-ui,sans-serif;background:#fbfcfd;color:#202933}",
        ["book"] = "body{font:20px/1.7 Georgia,serif;background:#faf5e7;color:#352c21}.page{max-width:38rem}",
        ["classic"] = "body{font:18px/1.55 'Times New Roman',serif;background:#fff;color:#171717}a{text-decoration:underline}",
        ["mono"] = "body{font:16px/1.6 Consolas,monospace;background:#f2f4f2;color:#172a22}",
        ["newsprint"] = "body{font:18px/1.55 Georgia,serif;background:#f6f2e9;color:#242019}h1,h2{border-bottom:1px solid #bdb4a5}"
    };

    private const string CommonCss = """
        body{margin:0}.page{box-sizing:border-box;max-width:44rem;margin:auto;padding:2rem 1rem 4rem;overflow-wrap:anywhere}
        a{color:#1458a6}a:visited{color:#67468a}img{max-width:100%;height:auto}
        figure{margin:1.5rem 0;text-align:center}figcaption{font-size:.9em}p>img:first-child{float:right;max-width:42%;margin:0 0 1em 1em}
        pre{overflow:auto;padding:1rem;background:#e9edf1}code{font-family:Consolas,monospace}
        blockquote{border-inline-start:3px solid #9daaba;margin-inline:0;padding-inline-start:1rem}
        table{border-collapse:collapse}th,td{border:1px solid #aab3bc;padding:.3em .6em}.pdf-page{max-width:none}.pdf-page figure img{width:100%;max-width:65rem}
        """;

    private readonly Lock fileGate = new();
    private bool initialized;
    private int styleRevision;
    private int bookmarkRevision;
    public int StyleRevision => Volatile.Read(ref styleRevision);
    public int BookmarkRevision => Volatile.Read(ref bookmarkRevision);
    public string Folder { get; }
    private string StyleFolder => Path.Combine(Folder, "stylesheets");
    private string SettingsFile => Path.Combine(Folder, "config.json");

    public BonBonProfile(string folder) => Folder = folder;

    public void Initialize()
    {
        lock (fileGate)
        {
            if (initialized)
                return;

            Directory.CreateDirectory(StyleFolder);
            BonBonHandlers.Initialize(Folder);
            foreach (var (name, css) in Styles)
            {
                var path = Path.Combine(StyleFolder, name + ".css");
                if (!File.Exists(path))
                    File.WriteAllText(path, CommonCss + Environment.NewLine + css);
            }
            if (!File.Exists(SettingsFile))
                WriteSettings(new BonBonSettings());
            initialized = true;
        }
    }

    public BonBonSettings Settings()
    {
        Initialize();
        lock (fileGate)
            return ReadSettings();
    }

    public IReadOnlyList<string> Stylesheets()
    {
        Initialize();
        return Directory.EnumerateFiles(StyleFolder, "*.css").Select(Path.GetFileNameWithoutExtension)
            .OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public void SelectStylesheet(string name)
    {
        if (!Stylesheets().Contains(name, StringComparer.OrdinalIgnoreCase))
            return;
        lock (fileGate)
        {
            WriteSettings(ReadSettings() with { Stylesheet = name });
            Interlocked.Increment(ref styleRevision);
        }
    }

    public async Task<string> ReadCssAsync(CancellationToken token)
    {
        var name = Settings().Stylesheet;
        var available = Stylesheets().FirstOrDefault(style => style.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (available is null)
            return CommonCss + Styles["reader"];
        return await File.ReadAllTextAsync(Path.Combine(StyleFolder, available + ".css"), token);
    }

    public void SetIdentity(string editorDomain, string name)
    {
        Initialize();
        lock (fileGate)
        {
            var settings = ReadSettings();
            settings.EditorIdentities[editorDomain] = name;
            WriteSettings(settings);
        }
    }

    public void SaveBookmark(string url, string title)
    {
        UpdateBookmarks(nodes =>
        {
            var existing = EnumerateBookmarks(nodes).FirstOrDefault(node => node.Url == url);
            if (existing is not null) existing.Title = title;
            else nodes.Add(new BookmarkNode { Title = title, Url = url });
            return true;
        });
    }

    private static IEnumerable<BookmarkNode> EnumerateBookmarks(IEnumerable<BookmarkNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in EnumerateBookmarks(node.Children)) yield return child;
        }
    }

    private static List<BookmarkNode> MigrateBookmarks(BonBonSettings settings)
    {
        if (settings.BookmarkTree is not null) return settings.BookmarkTree;
        var nodes = new List<BookmarkNode> { BookmarkOutline.Bar() };
        foreach (var (url, title) in settings.Bookmarks)
            nodes.Add(new BookmarkNode
            {
                Id = "legacy-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url))),
                Url = url, Title = title
            });
        return nodes;
    }

    public (List<BookmarkNode> Nodes, int Revision) BookmarkSnapshot()
    {
        Initialize();
        lock (fileGate)
            return (MigrateBookmarks(ReadSettings()), bookmarkRevision);
    }

    public List<BookmarkNode> Bookmarks() => BookmarkSnapshot().Nodes;

    public bool UpdateBookmarks(Func<List<BookmarkNode>, bool> change)
    {
        Initialize();
        lock (fileGate)
        {
            var settings = ReadSettings();
            var nodes = MigrateBookmarks(settings);
            if (!change(nodes)) return false;
            WriteSettings(settings with { BookmarkTree = nodes });
            Interlocked.Increment(ref bookmarkRevision);
            return true;
        }
    }

    private BonBonSettings ReadSettings() =>
        JsonSerializer.Deserialize(File.ReadAllText(SettingsFile), ProfileJsonContext.Default.BonBonSettings) ?? new();

    private void WriteSettings(BonBonSettings settings)
    {
        var temporary = SettingsFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, ProfileJsonContext.Default.BonBonSettings));
        File.Move(temporary, SettingsFile, overwrite: true);
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true)]
[JsonSerializable(typeof(BonBonSettings))]
internal partial class ProfileJsonContext : JsonSerializerContext;

internal sealed record BonBonSettings
{
    public string Stylesheet { get; init; } = "reader";
    public string? UrlUserCss { get; init; }
    public string? UrlHomePage { get; init; } = "https://dave.writersweb.org/";
    public string? UrlForNewPost { get; init; } = "https://chat.bonbon.md/";
    public string? BlogsDomain { get; init; } = "bonbon.md";
    public Dictionary<string, string> EditorIdentities { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> ExtensionsForTypes { get; init; } = new()
    {
        ["application/json"] = "json", ["text/javascript"] = "js", ["application/javascript"] = "js"
    };
    public Dictionary<string, string> Bookmarks { get; init; } = new();
    public List<BookmarkNode>? BookmarkTree { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalSettings { get; init; }

    [JsonIgnore]
    public Uri? HomeAddress => Uri.TryCreate(UrlHomePage, UriKind.Absolute, out var url) ? BonBonDocument.WebUri(url) : null;
}
