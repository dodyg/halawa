using Goo;
using Goo.Widgets;
using MenuItem = Goo.Widgets.MenuItem;

namespace Halawa;

internal sealed partial class BrowserWindow
{
    private List<BookmarkNode> bookmarkNodes = [];
    private int seenBookmarkRevision = -1;
    private string? selectedBookmark;
    private List<string> expandedBookmarks = [];
    private string bookmarkTitle = "";
    private string bookmarkUrl = "";
    private readonly ElementHandle bookmarkTitleField = new();
    private BookmarkDrag? draggedLink;
    private BookmarkDrag? hoveredLink;
    private sealed record BookmarkDrag(Uri Url, string Title);

    private void RefreshBookmarks()
    {
        try
        {
            (bookmarkNodes, seenBookmarkRevision) = BonBonProfile.Shared.BookmarkSnapshot();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            seenBookmarkRevision = BonBonProfile.Shared.BookmarkRevision;
            ShowError($"Could not read bookmarks: {error.Message}");
        }
    }

    private bool ChangeBookmarks(Func<List<BookmarkNode>, bool> change, string? notice = null)
    {
        try
        {
            if (!BonBonProfile.Shared.UpdateBookmarks(change)) return false;
            RefreshBookmarks();
            if (notice is not null) ShowNotice(notice);
            Rebuild();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { ShowError($"Could not save bookmarks: {error.Message}"); return false; }
    }

    private BookmarkDrag? CurrentBookmark() => Uri.TryCreate(info?.Url, UriKind.Absolute, out var url) &&
        BonBonDocument.WebUri(url) is not null ? new(url, string.IsNullOrWhiteSpace(info?.Title) ? url.AbsoluteUri : info.Title) : null;

    private void SaveBookmark()
    {
        if (CurrentBookmark() is not { } item) return;
        ChangeBookmarks(nodes =>
        {
            var existing = AllBookmarks(nodes).FirstOrDefault(node => node.Url == item.Url.AbsoluteUri);
            if (existing is not null) existing.Title = item.Title;
            else nodes.Add(new BookmarkNode { Title = item.Title, Url = item.Url.AbsoluteUri });
            return true;
        }, "Bookmark saved");
    }

    private static IEnumerable<BookmarkNode> AllBookmarks(IEnumerable<BookmarkNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in AllBookmarks(node.Children)) yield return child;
        }
    }

    private void OpenBookmarks()
    {
        RefreshBookmarks();
        bonBonPanel = BonBonPanel.Bookmarks;
        selectedBookmark = null;
        Rebuild();
    }

    private MenuItem BookmarkMenuItem(BookmarkNode node)
    {
        if (node.IsSeparator) return new MenuItem { Id = node.Id, Separator = true };
        if (node.IsFolder)
            return new MenuItem { Id = node.Id, Label = node.Title, Disabled = node.Children.Count == 0,
                Children = node.Children.Select(BookmarkMenuItem).ToArray() };
        return MenuAction(node.Id, node.Title, () => OpenBookmark(node.Url), BonBonDocument.WebUri(
            Uri.TryCreate(node.Url, UriKind.Absolute, out var url) ? url : null) is null);
    }

    private void OpenBookmark(string? text)
    {
        if (Uri.TryCreate(text, UriKind.Absolute, out var url) && BonBonDocument.WebUri(url) is not null)
        {
            bonBonPanel = BonBonPanel.None;
            Navigate(url.AbsoluteUri);
        }
    }

    private Blob BookmarksMenu()
    {
        var items = new List<MenuItem>
        {
            MenuAction("bookmark-add", "Add Bookmark", SaveBookmark, CurrentBookmark() is null, "Ctrl+D"),
            MenuAction("bookmark-add-bar", "Add Current Page to Bookmarks Bar",
                () => { if (CurrentBookmark() is { } item) AddToBookmarkBar(item); }, CurrentBookmark() is null),
            MenuAction("bookmark-edit", "Edit Bookmarks", OpenBookmarks)
        };
        if (bookmarkNodes.Count != 0)
        {
            items.Add(new MenuItem { Id = "bookmark-menu-separator", Separator = true });
            items.AddRange(bookmarkNodes.Select(BookmarkMenuItem));
        }
        return new MenuButton
        {
            Trigger = new Text { Content = "Bookmarks" }, AccessibilityName = "Bookmarks",
            Items = items, Variant = ButtonVariant.Ghost, Placement = PortalPlacement.BottomEnd,
            Style = new Style { FlexShrink = 0, Padding = Edges.Horizontal(8) }
        }.Build();
    }

    private bool HasBookmarkBar => BookmarkOutline.Find(bookmarkNodes, BookmarkOutline.BarId)?.Children.Count > 0;

    private IEnumerable<Blob> BookmarkBar()
    {
        var bar = BookmarkOutline.Find(bookmarkNodes, BookmarkOutline.BarId);
        if (bar is null || bar.Children.Count == 0)
            yield break;
        var children = new List<Blob>();
        foreach (var node in bar.Children)
        {
            if (node.IsSeparator)
                children.Add(new Text { Content = "│", Class = "browser-help" });
            else if (node.IsFolder)
                children.Add(new MenuButton
                {
                    Trigger = new Text { Content = node.Title, TextMaxLines = 1, TextTrimming = TextTrimming.Ellipsis },
                    AccessibilityName = node.Title, Items = node.Children.Select(BookmarkMenuItem).ToArray(),
                    Disabled = node.Children.Count == 0, Variant = ButtonVariant.Ghost,
                    Style = new Style { FlexShrink = 0, MaxWidth = 180, Padding = Edges.Horizontal(8) }
                }.Build());
            else
                children.Add(BonBonCommand(node.Title, () => OpenBookmark(node.Url), disabled:
                    !Uri.TryCreate(node.Url, UriKind.Absolute, out var target) || BonBonDocument.WebUri(target) is null));
        }
        yield return new Container
        {
            Key = "bookmarks-bar", Class = "browser-toolbar", FlexDirection = FlexDirection.Row,
            AlignItems = AlignItems.Center, MinHeight = 32, FlexShrink = 0, OverflowX = Overflow.Scroll,
            Accessibility = new Accessibility { Name = "Bookmarks bar" },
            DropTarget = new DropTarget(e => e.Data.Value is BookmarkDrag ? DragEffect.Copy : DragEffect.None,
                e => { if (e.Kind == DragEventKind.Drop && e.Data.Value is BookmarkDrag item) AddToBookmarkBar(item); }),
            Children = children
        };
    }

    private void AddToBookmarkBar(BookmarkDrag item) => ChangeBookmarks(nodes =>
    {
        var bar = BookmarkOutline.Find(nodes, BookmarkOutline.BarId);
        if (bar is null) { bar = BookmarkOutline.Bar(); nodes.Insert(0, bar); }
        var existing = bar.Children.FirstOrDefault(node => node.Url == item.Url.AbsoluteUri);
        if (existing is not null) existing.Title = item.Title;
        else bar.Children.Add(new BookmarkNode { Title = item.Title, Url = item.Url.AbsoluteUri });
        return true;
    }, "Added to bookmarks bar");

    private TreeNode BookmarkTreeNode(BookmarkNode node) => new()
    {
        Id = node.Id,
        Label = node.IsSeparator ? "────────" : node.Title,
        Children = node.Children.Select(BookmarkTreeNode).ToArray(),
        HasChildren = node.IsFolder,
        Leading = new Text { Content = node.IsFolder ? "▸" : node.IsSeparator ? "" : "↗" }
    };

    private void SelectBookmark(string id)
    {
        selectedBookmark = id;
        var node = BookmarkOutline.Find(bookmarkNodes, id);
        bookmarkTitle = node?.Title ?? "";
        bookmarkUrl = node?.Url ?? "";
    }

    private IList<Blob> BookmarkEditor()
    {
        var selected = BookmarkOutline.Find(bookmarkNodes, selectedBookmark);
        var root = new List<Blob>
        {
            new Container
            {
                FlexDirection = FlexDirection.Row, FlexWrap = FlexWrap.Wrap, Gap = 4,
                Children = [BonBonCommand("Add page", () => AddBookmarkNode("page"), disabled: CurrentBookmark() is null),
                    BonBonCommand("New folder", () => AddBookmarkNode("folder")),
                    BonBonCommand("Add separator", () => AddBookmarkNode("separator")),
                    .. BookmarkOutline.IsBookmarkOnBar(bookmarkNodes, selectedBookmark)
                        ? new[] { BonBonCommand("Remove from bar", RemoveBookmarkFromBar) } : [],
                    BonBonCommand("Delete", DeleteBookmark, disabled: selected is null || selected.Id == BookmarkOutline.BarId)]
            },
            new TreeView
            {
                Key = "bookmark-tree", Nodes = bookmarkNodes.Select(BookmarkTreeNode).ToArray(),
                AccessibilityName = "Bookmark outline", SelectedId = selectedBookmark,
                ExpandedIds = expandedBookmarks,
                OnExpandedIdsChange = (Action<IReadOnlyList<string>>)(ids => expandedBookmarks = ids.ToList()),
                OnSelect = (Action<string>)SelectBookmark,
                OnInvoke = (Action<string>)(id => { var node = BookmarkOutline.Find(bookmarkNodes, id); if (node?.Url is not null) OpenBookmark(node.Url); }),
                OnRename = (Action<string>)(id => { SelectBookmark(id); After(TimeSpan.Zero, () => bookmarkTitleField.Focus()); }),
                OnDrop = (Action<TreeDropRequest>)(drop =>
                {
                    if (drop.SourceIds is { Count: 1 } && drop.TargetId is not null)
                    {
                        var moved = ChangeBookmarks(nodes => BookmarkOutline.Move(nodes, drop.SourceIds[0], drop.TargetId, drop.Position));
                        if (moved && drop.Position == TreeDropPosition.Into && !expandedBookmarks.Contains(drop.TargetId))
                            expandedBookmarks.Add(drop.TargetId);
                    }
                }),
                Style = new Style { Height = Math.Clamp(Host.Size.Height * .23, 100, 220) }
            }.Build()
        };
        if (selected is not null && !selected.IsSeparator && selected.Id != BookmarkOutline.BarId)
        {
            root.Add(new Container
            {
                FlexDirection = FlexDirection.Row, AlignItems = AlignItems.Center, Gap = 4,
                Children =
                [
                    new TextField { Handle = bookmarkTitleField, Value = bookmarkTitle, Placeholder = "Title",
                        AccessibilityName = "Bookmark title", OnChange = (Action<string>)(value => bookmarkTitle = value),
                        Style = new Style { FlexGrow = 1, MinWidth = 0 } }.Build(),
                    .. selected.Url is null ? [] : new[] { new TextField { Value = bookmarkUrl, Placeholder = "https://…",
                        AccessibilityName = "Bookmark address", OnChange = (Action<string>)(value => bookmarkUrl = value),
                        InputOptions = new TextInputOptions(InputPurpose.Url, EnterAction.Done),
                        Style = new Style { FlexGrow = 2, MinWidth = 0 } }.Build() },
                    BonBonCommand("Save", SaveBookmarkEdit)
                ]
            });
        }
        return root;
    }

    private void AddBookmarkNode(string kind)
    {
        var item = CurrentBookmark();
        if (kind == "page" && item is null) return;
        var node = kind switch
        {
            "page" => new BookmarkNode { Title = item!.Title, Url = item.Url.AbsoluteUri },
            "folder" => new BookmarkNode { Title = "New folder" },
            _ => new BookmarkNode { Title = "-" }
        };
        if (BookmarkOutline.Find(bookmarkNodes, selectedBookmark) is { IsFolder: true } parent &&
            !expandedBookmarks.Contains(parent.Id))
            expandedBookmarks.Add(parent.Id);
        if (ChangeBookmarks(nodes => { BookmarkOutline.Destination(nodes, selectedBookmark).Add(node); return true; }))
        {
            SelectBookmark(node.Id);
            Rebuild();
        }
    }

    private void DeleteBookmark()
    {
        var id = selectedBookmark;
        if (id is null || id == BookmarkOutline.BarId) return;
        ChangeBookmarks(nodes =>
        {
            if (BookmarkOutline.Location(nodes, id) is not { } location) return false;
            location.List.RemoveAt(location.Index);
            return true;
        });
        selectedBookmark = null;
    }

    private void RemoveBookmarkFromBar()
    {
        var id = selectedBookmark;
        ChangeBookmarks(nodes => BookmarkOutline.RemoveBookmarkFromBar(nodes, id), "Moved to bookmarks");
    }

    private void SaveBookmarkEdit()
    {
        var id = selectedBookmark;
        var title = bookmarkTitle.Trim();
        if (id is null || id == BookmarkOutline.BarId || title.Length == 0 || title == "-")
        { ShowError("Enter a bookmark or folder title."); return; }
        var node = BookmarkOutline.Find(bookmarkNodes, id);
        if (node?.Url is not null && (!Uri.TryCreate(bookmarkUrl.Trim(), UriKind.Absolute, out var url) || BonBonDocument.WebUri(url) is null))
        { ShowError("Enter a valid HTTP or HTTPS bookmark address."); return; }
        ChangeBookmarks(nodes =>
        {
            var current = BookmarkOutline.Find(nodes, id);
            if (current is null || current.IsSeparator) return false;
            current.Title = title;
            if (current.Url is not null) current.Url = bookmarkUrl.Trim();
            return true;
        }, "Bookmark updated");
    }

    private Blob PageDragHandle() => new Container
    {
        Accessibility = new Accessibility { Name = "Drag current page to bookmarks bar" },
        DragSource = CurrentBookmark() is { } item ? new DragSource(_ => new DragData(item, DragEffect.Copy), null) : null,
        Padding = Edges.Horizontal(5),
        Children = [new Text { Content = "↗", Class = "browser-help" }]
    };
}
