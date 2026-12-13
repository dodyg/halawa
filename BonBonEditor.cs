using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Halawa;

internal static partial class BonBonEditor
{
    private static readonly Lock ReturnGate = new();

    public static Uri AddQuery(Uri url, string name, string value)
    {
        var builder = new UriBuilder(url);
        var parameter = Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value);
        builder.Query = builder.Query.Length > 1 ? builder.Query[1..] + "&" + parameter : parameter;
        return builder.Uri;
    }

    public static bool HasReturnToken(Uri url) => Query(url).ContainsKey("returnToken");

    public static void RegisterProtocol()
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Could not locate Halawa.");
        var entry = Assembly.GetEntryAssembly()?.Location;
        var command = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"\"{executable}\" \"{entry}\" \"%1\"" : $"\"{executable}\" \"%1\"";
        using var registered = Registry.ClassesRoot.OpenSubKey(@"bon\shell\open\command");
        if (registered?.GetValue("") is string existing && existing != command &&
            !existing.Contains("Halawa", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Another app is registered for bon:// links.");

        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\bon");
        key.SetValue("", "URL:BonBon page");
        key.SetValue("URL Protocol", "");
        using var open = key.CreateSubKey(@"shell\open\command");
        open.SetValue("", command);
    }

    public static void Launch(BonBonProfile profile, Uri editor, Uri returnPage, bool isNew)
    {
        RegisterProtocol();
        profile.Initialize();
        var id = Guid.NewGuid().ToString("N");
        var path = TokenPath(profile, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var trip = new EditorTrip(editor.IdnHost, returnPage, isNew, DateTimeOffset.UtcNow);
        File.WriteAllText(path, JsonSerializer.Serialize(trip, EditorJsonContext.Default.EditorTrip));
        var returnUrl = new UriBuilder(returnPage) { Scheme = "bon", Port = returnPage.IsDefaultPort ? -1 : returnPage.Port }.Uri;
        var link = AddQuery(editor, "urlForReturn", AddQuery(returnUrl, "returnToken", id).AbsoluteUri);
        Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true });
    }

    public static EditorReturn? Consume(BonBonProfile profile, Uri returned)
    {
        var query = Query(returned);
        if (!Guid.TryParseExact(query.GetValueOrDefault("returnToken"), "N", out var id))
            return null;

        var path = TokenPath(profile, id.ToString("N"));
        EditorTrip? trip;
        lock (ReturnGate)
        {
            try
            {
                File.Move(path, path + ".used");
                try { trip = JsonSerializer.Deserialize(File.ReadAllText(path + ".used"), EditorJsonContext.Default.EditorTrip); }
                finally { File.Delete(path + ".used"); }
            }
            catch (IOException) { return null; }
        }
        if (trip is null || DateTimeOffset.UtcNow - trip.Created > TimeSpan.FromHours(24))
            return null;

        var name = query.GetValueOrDefault("screenname");
        if (!string.IsNullOrWhiteSpace(name) && name.Length <= 256)
            profile.SetIdentity(trip.Domain, name);

        var page = trip.Page;
        if (trip.NewPost && trip.Domain == "chat.bonbon.md" && !string.IsNullOrEmpty(name) && profile.Settings().BlogsDomain is { } domain)
        {
            var label = string.Concat(name.ToLowerInvariant().Select(character => char.IsAsciiLetterOrDigit(character) ? character : '-')).Trim('-');
            if (label.Length is > 0 and <= 63 && Uri.TryCreate($"https://{label}.{domain}/", UriKind.Absolute, out var blog))
                page = blog;
        }
        var feed = ReadFeed(query.GetValueOrDefault("feedItem"));
        return new EditorReturn(page, trip.NewPost, feed?.Markdown, feed?.Title, feed?.PubDate, feed?.Guid);
    }

    private static EditorFeed? ReadFeed(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > 524_288)
            return null;
        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            string? Field(string key) => document.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
            return new EditorFeed(Field("source:markdown") ?? Field("markdowntext") ?? Field("markdown"), Field("title"), Field("pubDate"), Field("guid"));
        }
        catch (JsonException) { return null; }
    }

    private static Dictionary<string, string> Query(Uri uri)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var query = uri.Query.AsSpan().TrimStart('?');
        foreach (var range in query.Split('&'))
        {
            var parameter = query[range];
            if (parameter.IsEmpty)
                continue;

            var separator = parameter.IndexOf('=');
            if (separator < 0)
                result.TryAdd(Decode(parameter), "");
            else
                result.TryAdd(Decode(parameter[..separator]), Decode(parameter[(separator + 1)..]));
        }

        static string Decode(ReadOnlySpan<char> value) => value.Contains('+')
            ? Uri.UnescapeDataString(value.ToString().Replace('+', ' '))
            : Uri.UnescapeDataString(value);

        return result;
    }

    private static string TokenPath(BonBonProfile profile, string id) => Path.Combine(profile.Folder, "editor-returns", id + ".json");
    private sealed record EditorTrip(string Domain, Uri Page, bool NewPost, DateTimeOffset Created);

    [JsonSerializable(typeof(EditorTrip))]
    private partial class EditorJsonContext : JsonSerializerContext;

    private sealed record EditorFeed(string? Markdown, string? Title, string? PubDate, string? Guid);
}

internal sealed record EditorReturn(Uri Page, bool NewPost, string? Markdown, string? Title, string? PubDate, string? Guid);
