using Goo.Widgets;
using System.Text.Json.Serialization;

namespace Halawa;

internal sealed class BookmarkNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string? Url { get; set; }
    public List<BookmarkNode> Children { get; set; } = [];
    [JsonIgnore] public bool IsFolder => Url is null && Title != "-";
    [JsonIgnore] public bool IsSeparator => Url is null && Title == "-";
}

internal static class BookmarkOutline
{
    public const string BarId = "bookmarks-bar";
    public static BookmarkNode Bar() => new() { Id = BarId, Title = "Bookmarks bar" };
    public static BookmarkNode? Find(IEnumerable<BookmarkNode> nodes, string? id)
    {
        foreach (var node in nodes)
        {
            if (node.Id == id) return node;
            if (Find(node.Children, id) is { } child) return child;
        }
        return null;
    }
    public static (List<BookmarkNode> List, int Index)? Location(List<BookmarkNode> nodes, string? id)
    {
        for (var index = 0; index < nodes.Count; index++)
        {
            if (nodes[index].Id == id) return (nodes, index);
            if (Location(nodes[index].Children, id) is { } child) return child;
        }
        return null;
    }
    public static List<BookmarkNode> Destination(List<BookmarkNode> nodes, string? selected)
    {
        if (Find(nodes, selected) is { IsFolder: true } folder) return folder.Children;
        return Location(nodes, selected)?.List ?? nodes;
    }
    public static bool IsBookmarkOnBar(IEnumerable<BookmarkNode> nodes, string? id) =>
        Find(nodes, BarId)?.Children.Any(node => node.Id == id && node.Url is not null) == true;

    public static bool RemoveBookmarkFromBar(List<BookmarkNode> nodes, string? id) =>
        id is not null && IsBookmarkOnBar(nodes, id) && Move(nodes, id, BarId, TreeDropPosition.After);

    public static bool Move(List<BookmarkNode> nodes, string sourceId, string targetId, TreeDropPosition position)
    {
        if (sourceId == BarId || sourceId == targetId || Location(nodes, sourceId) is not { } source ||
            Location(nodes, targetId) is not { } target) return false;
        var moving = source.List[source.Index];
        if (Find(moving.Children, targetId) is not null) return false;
        var targetNode = target.List[target.Index];
        if (position == TreeDropPosition.Into && !targetNode.IsFolder) return false;
        if (position is not (TreeDropPosition.Before or TreeDropPosition.After or TreeDropPosition.Into)) return false;
        source.List.RemoveAt(source.Index);
        if (position == TreeDropPosition.Into) targetNode.Children.Add(moving);
        else
        {
            var current = target.List.IndexOf(targetNode);
            target.List.Insert(current + (position == TreeDropPosition.After ? 1 : 0), moving);
        }
        return true;
    }
}
