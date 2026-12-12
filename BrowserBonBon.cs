using System.Diagnostics;
using Goo;
using Starling.Engine;
using AxNode = Starling.Engine.Accessibility.AccessibilityNode;
using AxRole = Starling.Engine.Accessibility.AccessibilityRole;

namespace Halawa;

internal sealed partial class BrowserWindow
{
    private bool BonBonMode;
    private BonBonPanel bonBonPanel;
    private IReadOnlyList<string> stylesheetNames = [];
    private string siteSearch = "";
    private (Uri Socket, Uri Address)? watchedPage;
    private readonly List<ContentsLink> history = [];
    private IReadOnlyDictionary<string, string> bookmarks = new Dictionary<string, string>();
    private readonly ElementHandle findField = new();
    private Uri? selectedLink;
    private string findText = "";
    private string findStatus = "";
    private int findIndex = -1;

    private Blob BonBonButton() => BonBonCommand("BonBon", ToggleBonBon, BonBonMode);

    private static Blob BonBonCommand(string title, Action action, bool selected = false, bool disabled = false) =>
        new Goo.Widgets.ActionButton
        {
            Content = title,
            OnClick = action,
            Disabled = disabled,
            Variant = selected ? Goo.Widgets.ButtonVariant.Subtle : Goo.Widgets.ButtonVariant.Ghost,
            Style = new Style { FlexShrink = 0, Padding = Edges.Horizontal(8) }
        }.Build();

    private bool TryBonBonAddress(string input)
    {
        if (input.StartsWith("bon://", StringComparison.OrdinalIgnoreCase))
        {
            if (HandleEditorReturn(input))
                return true;
            if (Uri.TryCreate("https://" + input[6..], UriKind.Absolute, out var address) && BonBonDocument.WebUri(address) is not null)
                OpenAddress(address, markdown: true);
            else
                ShowError("Enter a valid BonBon address.");
            return true;
        }
        if (BonBonMode && info?.BonBon?.Search is not null && input.IndexOfAny(['.', '/', ':']) < 0)
        {
            SearchSite(input);
            return true;
        }
        return false;
    }

    private void ToggleBonBon()
    {
        BonBonMode = !BonBonMode;
        bonBonPanel = BonBonPanel.None;
        if (Uri.TryCreate(info?.Url, UriKind.Absolute, out var url))
            OpenAddress(url, BonBonMode);
    }

    private IEnumerable<Blob> BonBonControls()
    {
        if (!BonBonMode)
            yield break;

        var document = info?.BonBon;
        yield return new Container
        {
            Key = "bonbon-toolbar",
            Class = "browser-toolbar",
            FlexDirection = FlexDirection.Row,
            FlexWrap = FlexWrap.Wrap,
            Gap = 4,
            Padding = 4,
            Children =
            [
                BonBonCommand("Previous page", () => OpenBonBon(document?.Previous), disabled: document?.Previous is null),
                BonBonCommand("Next page", () => OpenBonBon(document?.Next), disabled: document?.Next is null),
                BonBonCommand("Contents", () => TogglePanel(BonBonPanel.Contents), bonBonPanel == BonBonPanel.Contents,
                    document?.Contents is not { Count: > 0 }),
                BonBonCommand("Site search", () => TogglePanel(BonBonPanel.Search), bonBonPanel == BonBonPanel.Search,
                    document?.Search is null),
                BonBonCommand("Styles", OpenStyles, bonBonPanel == BonBonPanel.Styles),
                BonBonCommand("Bookmarks", OpenBookmarks, bonBonPanel == BonBonPanel.Bookmarks),
                BonBonCommand("History", () => TogglePanel(BonBonPanel.History), bonBonPanel == BonBonPanel.History),
                BonBonCommand("Source", () => OpenAddress(document!.Url, true, source: true), disabled: document is null),
                BonBonCommand("New post", () => LaunchEditor(null)),
                .. document?.Editor is not null ? new[] { BonBonCommand("Edit this Page", () => LaunchEditor(document.Editor)) } : [],
                BonBonCommand("Data folder", OpenDataFolder),
                BonBonCommand("Enable bon:// links", EnableBonBonProtocol)
            ]
        };

        if (bonBonPanel != BonBonPanel.None)
            yield return new Container
            {
                Key = "bonbon-panel",
                Class = "browser-toolbar",
                MaxHeight = 180,
                ScrollbarY = Scrollbar.Default,
                Children = PanelContents(document)
            };
    }

    private IList<Blob> PanelContents(BonBonPageInfo? document) => bonBonPanel switch
    {
        BonBonPanel.Contents => document?.Contents is { } contents
            ? contents.Take(500).Select(entry => BonBonCommand(entry.Title, () => OpenBonBon(entry.Url))).ToList() : [],
        BonBonPanel.Search =>
        [new Goo.Widgets.TextField
        {
            Value = siteSearch,
            Placeholder = "Search this site",
            AccessibilityName = "Site search",
            OnChange = (Action<string>)(value => siteSearch = value),
            OnSubmit = (Action<string>)SearchSite
        }.Build()],
        BonBonPanel.Styles => stylesheetNames.Select(style => BonBonCommand(style, () => ChooseStylesheet(style))).ToList(),
        BonBonPanel.Bookmarks => [BonBonCommand("Add bookmark", SaveBookmark, disabled: document is null), .. BookmarkButtons()],
        BonBonPanel.History => history.Select(entry => BonBonCommand(entry.Title, () => OpenBonBon(entry.Url))).ToList(),
        BonBonPanel.Find =>
        [new Goo.Widgets.TextField
        {
            Handle = findField,
            Value = findText,
            Placeholder = "Find in page",
            AccessibilityName = "Find in page",
            OnChange = (Action<string>)(value =>
            {
                findText = value;
                findStatus = "";
                findIndex = -1;
            }),
            OnSubmit = (Action<string>)(_ => FindMatch(1))
        }.Build(), new Text { Content = findStatus }],
        BonBonPanel.Context when document is not null =>
        [.. selectedLink is { } link ? new[]
        {
            BonBonCommand("Open link in new tab", () => tabs?.Add(link.AbsoluteUri, markdown: true), disabled: tabs is null),
            BonBonCommand("Copy link address", () => Host.Clipboard.WriteText(link.AbsoluteUri))
        } : [], BonBonCommand("View page source", () => OpenAddress(document.Url, true, source: true))],
        _ => []
    };

    private bool BonBonShortcut(Key key, KeyModifiers modifiers)
    {
        if (!BonBonMode)
            return false;

        if (key == Key.D && modifiers == KeyModifiers.Ctrl && info?.BonBon is not null)
            SaveBookmark();
        else if (key == Key.F && modifiers == KeyModifiers.Ctrl && info?.BonBon is not null)
        {
            bonBonPanel = BonBonPanel.Find;
            findField.SelectText(0, findText.Length);
        }
        else if (bonBonPanel == BonBonPanel.Find && key == Key.Enter && modifiers == KeyModifiers.Shift)
            FindMatch(-1);
        else if (bonBonPanel != BonBonPanel.None && key == Key.Escape && !Loading)
        {
            bonBonPanel = BonBonPanel.None;
            viewport.Focus();
        }
        else
            return false;

        Rebuild();
        return true;
    }

    private void FindMatch(int direction)
    {
        var query = findText.Trim();
        var index = findIndex;
        if (query.Length == 0)
            return;

        page?.Send(async (session, token) =>
        {
            var root = await session.GetAccessibilityTreeAsync(token);
            var matches = FindTextNodes(root, query)
                .Select(node => (node.Bounds.X, node.Bounds.Y)).Distinct().OrderBy(point => point.Y).ToArray();
            var match = matches.Length == 0 ? -1 : index < 0 ? direction > 0 ? 0 : matches.Length - 1
                : (index + direction + matches.Length) % matches.Length;
            if (match >= 0)
                await session.ScrollToAsync(0, Math.Max(0, matches[match].Y - 24), token);

            Post(() =>
            {
                if (query != findText.Trim() || bonBonPanel != BonBonPanel.Find)
                    return;
                findIndex = match;
                findStatus = match < 0 ? "No matches" : $"{match + 1} of {matches.Length}";
            });
        });
    }

    private async Task<Uri?> LinkAtAsync(PageSession session, Point point, CancellationToken token)
    {
        var state = await session.GetStateAsync(token);
        point = new Point(point.X + state.ScrollX, point.Y + state.ScrollY);
        var root = await session.GetAccessibilityTreeAsync(token);
        bool Contains(AxNode node) => point.X >= node.Bounds.X && point.Y >= node.Bounds.Y &&
            point.X <= node.Bounds.X + node.Bounds.Width && point.Y <= node.Bounds.Y + node.Bounds.Height;
        var all = AccessibilityNodes(root).ToArray();
        var link = all.Where(node => node.Role == AxRole.Link && Contains(node)).MinBy(node => node.Bounds.Width * node.Bounds.Height);
        if (link is null && state.Cursor == PageCursor.Pointer)
        {
            var block = all.Where(node => node.Role is AxRole.Heading or AxRole.Paragraph or AxRole.ListItem && Contains(node))
                .MinBy(node => node.Bounds.Width * node.Bounds.Height);
            var links = block is null ? [] : AccessibilityNodes(block).Where(node => node.Role == AxRole.Link).Take(2).ToArray();
            if (links.Length == 1)
                link = links[0];
        }
        return page?.BonBon.ResolveLink(link?.Element?.GetAttribute("href"));
    }

    private static IEnumerable<AxNode> AccessibilityNodes(AxNode root)
    {
        yield return root;
        foreach (var child in root.Children)
            foreach (var node in AccessibilityNodes(child))
                yield return node;
    }

    private static IEnumerable<AxNode> FindTextNodes(AxNode node, string text)
    {
        if (node.Role is AxRole.Heading or AxRole.Paragraph or AxRole.ListItem or AxRole.Link &&
            node.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
        {
            yield return node;
            yield break;
        }
        foreach (var child in node.Children)
            foreach (var match in FindTextNodes(child, text))
                yield return match;
    }

    private void OpenBonBon(Uri? url)
    {
        if (url is null)
            return;
        bonBonPanel = BonBonPanel.None;
        OpenAddress(url, markdown: true);
    }

    private void TogglePanel(BonBonPanel panel) => bonBonPanel = bonBonPanel == panel ? BonBonPanel.None : panel;

    private void SearchSite(string query)
    {
        if (info?.BonBon?.Search is { } search && !string.IsNullOrWhiteSpace(query))
            OpenBonBon(BonBonEditor.AddQuery(search, "q", query.Trim()));
    }

    private void UpdateBonBon(PageInfo next)
    {
        if (next.Url != info?.Url || (next.BonBon is null) != (info?.BonBon is null))
        {
            BonBonMode = next.BonBon is not null;
            bonBonPanel = BonBonPanel.None;
            if (next.BonBon is { } document)
                AddHistory(document);
        }

        (Uri Socket, Uri Address)? newWatch = next.BonBon is { UpdateSocket: { } socket } pageInfo ? (socket, pageInfo.Url) : null;
        if (newWatch == watchedPage)
            return;
        watchedPage = newWatch;
        var cancellation = Latest("bonbon-watch");
        if (newWatch is { } watch)
            Run(_ => BonBonSite.WatchAsync(watch.Socket, watch.Address, () => Post(() =>
            {
                if (!cancellation.IsCancellationRequested && !Loading)
                    ReloadOrStop();
            }), cancellation));
    }

    private void AddHistory(BonBonPageInfo document)
    {
        history.RemoveAll(entry => entry.Url == document.Url);
        history.Insert(0, new ContentsLink(document.Url, document.Title));
        if (history.Count > 100)
            history.RemoveAt(100);
    }

    private IEnumerable<Blob> BookmarkButtons() => bookmarks.Where(entry => Uri.TryCreate(entry.Key, UriKind.Absolute, out var uri) &&
            BonBonDocument.WebUri(uri) is not null)
        .Select(entry => BonBonCommand(entry.Value, () => OpenBonBon(new Uri(entry.Key))));

    private void OpenBookmarks()
    {
        TogglePanel(BonBonPanel.Bookmarks);
        if (bonBonPanel == BonBonPanel.Bookmarks)
            RefreshBookmarks();
    }

    private void RefreshBookmarks() => RunBackground(_ =>
    {
        var saved = BonBonProfile.Shared.Settings().Bookmarks;
        Post(() => bookmarks = saved);
    });

    private void SaveBookmark()
    {
        if (info?.BonBon is not { } document)
            return;
        RunBackground(_ =>
        {
            BonBonProfile.Shared.SaveBookmark(document.Url.AbsoluteUri, document.Title);
            var saved = BonBonProfile.Shared.Settings().Bookmarks;
            Post(() => bookmarks = saved);
        });
    }

    private void EnableBonBonProtocol() => RunBackground(_ =>
    {
        try { BonBonEditor.RegisterProtocol(); }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or IOException)
        { Post(() => ShowError(error.Message)); }
    });

    private void LaunchEditor(Uri? editingUrl)
    {
        var returnPage = info?.BonBon?.Url ?? new Uri("https://dave.writersweb.org/");
        RunBackground(_ =>
        {
            try
            {
                var url = editingUrl ?? BonBonDocument.Resolve(returnPage, BonBonProfile.Shared.Settings().UrlForNewPost);
                if (url is null)
                {
                    Post(() => ShowError("Set urlForNewPost in the BonBon config.json to choose an editor."));
                    return;
                }
                BonBonEditor.Launch(BonBonProfile.Shared, url, returnPage, editingUrl is null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { Post(() => ShowError(error.Message)); }
        });
    }

    private bool HandleEditorReturn(string input)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out var url) || !BonBonEditor.HasReturnToken(url))
            return false;
        RunBackground(_ =>
        {
            var result = BonBonEditor.Consume(BonBonProfile.Shared, url);
            Post(() =>
            {
                if (result is not null)
                    ShowEditorPost(result);
                else
                    ShowError("This editor return link is invalid, expired, or already used.");
            });
        });
        return true;
    }

    private void ShowEditorPost(EditorReturn result)
    {
        if (result.Markdown is not null)
        {
            var target = page!.BonBon.OpenPreview(result);
            RunNavigation((session, token) => session.NavigateAsync(target, token));
        }
        else
            OpenBonBon(result.Page);

        Run(async token =>
        {
            if (!result.NewPost && result.Markdown is not null)
                await Task.Delay(TimeSpan.FromSeconds(3), token);
            var published = await page!.BonBon.FindPublishedPostAsync(result, token);
            if (published is not null && (result.NewPost || result.Markdown is not null) &&
                info?.BonBon?.Url == result.Page && !Loading)
                OpenBonBon(published);
        }, latest: "editor-post");
    }

    private bool ExpectedBonBonResult(string message) => page?.BonBon.IsEmptyNavigation(message) == true;

    private void ApplyBonBonAction(BonBonAction action)
    {
        switch (action.Kind)
        {
            case BonBonActionKind.Error:
                ShowError(action.Message ?? "BonBon could not open this page.");
                break;
            case BonBonActionKind.OpenExternal when action.Url is { } external:
                OpenExternal(external);
                break;
            case BonBonActionKind.Download when action.Url is { } download:
                Run(token => SaveDownloadAsync(download, token));
                break;
            case BonBonActionKind.OpenTab when action.Url is { } tabUrl:
                tabs?.Add(tabUrl.AbsoluteUri, markdown: true);
                break;
        }
    }

    private void OpenExternal(Uri uri)
    {
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception error) { ShowError(error.Message); }
    }

    private async Task SaveDownloadAsync(Uri uri, CancellationToken token)
    {
        var name = Uri.UnescapeDataString(uri.Segments.LastOrDefault()?.Trim('/') ?? "download");
        name = string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            name = "download";
        var result = await Host.ShowFileDialogAsync(FileDialogKind.SaveFile,
            new FileDialogOptions(initialPath: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), name)), token);
        if (result.Status != FileDialogStatus.Success || result.Paths.Count == 0)
            return;

        try { await page!.BonBon.SaveAsync(uri, result.Paths[0], token); }
        catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException) { ShowError(error.Message); }
    }

    private void OpenStyles()
    {
        if (bonBonPanel == BonBonPanel.Styles)
        {
            bonBonPanel = BonBonPanel.None;
            return;
        }
        RunBackground(_ =>
        {
            var styles = BonBonProfile.Shared.Stylesheets();
            Post(() =>
            {
                stylesheetNames = styles;
                bonBonPanel = BonBonPanel.Styles;
            });
        });
    }

    private void ChooseStylesheet(string name) => RunBackground(_ =>
    {
        BonBonProfile.Shared.SelectStylesheet(name);
        Post(() =>
        {
            bonBonPanel = BonBonPanel.None;
            if (!Loading && info?.BonBon is not null)
                ReloadOrStop();
        });
    });

    private void OpenDataFolder() => RunBackground(_ =>
    {
        BonBonProfile.Shared.Initialize();
        Process.Start(new ProcessStartInfo(BonBonProfile.Shared.Folder) { UseShellExecute = true });
    });

    private enum BonBonPanel { None, Contents, Search, Styles, Bookmarks, History, Find, Context }
}
