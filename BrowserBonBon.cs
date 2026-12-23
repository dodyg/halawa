using System.Diagnostics;
using Goo;
using Goo.Widgets;
using MenuItem = Goo.Widgets.MenuItem;
using Starling.Engine;
using AxNode = Starling.Engine.Accessibility.AccessibilityNode;
using AxRole = Starling.Engine.Accessibility.AccessibilityRole;

namespace Halawa;

internal sealed partial class BrowserWindow
{
    private bool BonBonMode;
    private BonBonPanel bonBonPanel;
    private readonly Dictionary<DateOnly, Uri> calendarDays = [];
    private DateOnly? selectedDay;
    private DateOnly calendarMonth;
    private IReadOnlyList<string> stylesheetNames = [];
    private string siteSearch = "";
    private string? currentStylesheet;
    private (Uri Socket, Uri Address)? watchedPage;
    private readonly List<ContentsLink> history = [];
    private readonly ElementHandle findField = new();
    private readonly ElementHandle siteSearchField = new();
    private Uri? selectedLink;
    private string findText = "";
    private string findStatus = "";
    private int findIndex = -1;

    private Blob BonBonButton() => new ActionButton
    {
        Content = "BonBon", AccessibilityName = "BonBon reading mode", Pressed = BonBonMode,
        Variant = BonBonMode ? ButtonVariant.Subtle : ButtonVariant.Ghost,
        OnClick = (Action)ToggleBonBon,
        Style = new Style { FlexShrink = 0, Padding = Edges.Horizontal(8) }
    }.Build();

    private Blob BrowserMenu()
    {
        var items = new List<MenuItem>
        {
            MenuAction("home", "Home", GoHome, Loading, "Ctrl+Shift+H"),
            MenuAction("find", "Find in Page", OpenFind, info?.Url is null, "Ctrl+F")
        };
        if (BonBonMode)
        {
            var document = info?.BonBon;
            items.AddRange([
                MenuAction("history", "History", () => TogglePanel(BonBonPanel.History)),
                MenuAction("source", "View Page Source", () => OpenAddress(document!.Url, true, source: true), document is null),
                new MenuItem { Id = "publishing-separator", Separator = true },
                MenuAction("new-post", "New Post", () => LaunchEditor(null)),
                .. document?.Editor is { } editor ? new[] { MenuAction("edit", "Edit This Page", () => LaunchEditor(editor)) } : [],
                MenuAction("data", "Open Data Folder", OpenDataFolder),
                MenuAction("protocol", "Enable BonBon Links", EnableBonBonProtocol)
            ]);
        }
        if (tabs is not null)
            items.Add(MenuAction("appearance", "Appearance", () => TogglePanel(BonBonPanel.Appearance)));
        items.Add(new MenuItem { Id = "about-separator", Separator = true });
        items.Add(MenuAction("about", "About Halawa", OpenAbout));
        return new MenuButton
        {
            Trigger = new Text { Content = "⋯", FontSize = 19 },
            AccessibilityName = "Browser menu", Items = items,
            Variant = ButtonVariant.Ghost, Placement = PortalPlacement.BottomEnd,
            Style = new Style { Width = 36, FlexShrink = 0, Padding = 0, JustifyContent = JustifyContent.Center }
        }.Build();
    }

    private static MenuItem MenuAction(string id, string title, Action action, bool disabled = false, string? shortcut = null) =>
        new(id, title, action, shortcut) { Disabled = disabled };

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

    private bool CalendarBesidePage => bonBonPanel == BonBonPanel.Calendar && Host.Size.Width >= 850;

    private IEnumerable<Blob> BonBonControls()
    {
        var document = info?.BonBon;
        if (BonBonMode && !ShortAppearancePanel)
        {
            yield return new Container
            {
                Key = "bonbon-toolbar",
                Class = "browser-toolbar",
                Accessibility = new Accessibility { Name = "BonBon page tools" },
                FlexDirection = FlexDirection.Row,
                FlexWrap = FlexWrap.Wrap,
                Padding = 4,
                Children =
                [
                    .. document?.Previous is null ? [] : new[] { BonBonCommand("Previous Page", () => OpenBonBon(document.Previous)) },
                    .. document?.Next is null ? [] : new[] { BonBonCommand("Next Page", () => OpenBonBon(document.Next)) },
                    .. document?.Contents is not { Count: > 0 } ? [] : new[]
                        { BonBonCommand("Contents", () => TogglePanel(BonBonPanel.Contents), bonBonPanel == BonBonPanel.Contents) },
                    .. calendarDays.Count == 0 ? [] : new[]
                        { BonBonCommand("Calendar", () => TogglePanel(BonBonPanel.Calendar), bonBonPanel == BonBonPanel.Calendar) },
                    .. document?.Search is null ? [] : new[] { BonBonCommand("Site Search", OpenSiteSearch, bonBonPanel == BonBonPanel.Search) },
                    BonBonCommand("Styles", OpenStyles, bonBonPanel == BonBonPanel.Styles)
                ]
            };
        }

        if (bonBonPanel != BonBonPanel.None && !CalendarBesidePage)
            yield return new Container
            {
                Key = "bonbon-panel",
                Class = "browser-panel",
                FlexShrink = bonBonPanel is BonBonPanel.Appearance or BonBonPanel.Bookmarks ? 1 : 0,
                MinHeight = 0,
                Children =
                [
                    new Container
                    {
                        FlexDirection = FlexDirection.Row,
                        AlignItems = AlignItems.Center,
                        Children =
                        [
                            new Text { Content = PanelTitle(), Class = "browser-panel-title", FlexGrow = 1 },
                            .. bonBonPanel == BonBonPanel.Appearance ? new[]
                            {
                                BonBonCommand("Reset defaults", () => ApplyAppearance(Appearance.Default),
                                    disabled: tabs!.Appearance == Appearance.Default)
                            } : [],
                            Button("×", "Close panel", ClosePanel)
                        ]
                    },
                    .. PanelContents(document)
                ]
            };
    }

    private IList<Blob> PanelContents(BonBonPageInfo? document) => bonBonPanel switch
    {
        BonBonPanel.Appearance => AppearancePanel(),
        BonBonPanel.Contents => [PageList(document?.Contents ?? [], "Contents", "This site has no table of contents.")],
        BonBonPanel.Calendar when calendarDays.Count > 0 => [new Goo.Widgets.Calendar
        {
            AccessibilityName = "Browse posts by date",
            Value = selectedDay,
            Month = calendarMonth,
            Minimum = calendarDays.Keys.Min(),
            Maximum = calendarDays.Keys.Max(),
            IsDateDisabled = day => !calendarDays.ContainsKey(day),
            OnMonthChange = (Action<DateOnly>)(month => calendarMonth = month),
            OnChange = (Action<DateOnly>)(day => OpenBonBon(calendarDays.GetValueOrDefault(day))),
            Style = new Style { Width = 300, FlexShrink = 0, AlignSelf = AlignSelf.Start }
        }.Build()],
        BonBonPanel.Search =>
        [new Goo.Widgets.TextField
        {
            Handle = siteSearchField,
            Value = siteSearch,
            Placeholder = "Search this site…",
            AccessibilityName = "Site search",
            InputOptions = new TextInputOptions(InputPurpose.Search, EnterAction.Search),
            OnChange = (Action<string>)(value => siteSearch = value),
            OnSubmit = (Action<string>)SearchSite
        }.Build()],
        BonBonPanel.Styles => [new Container
        {
            FlexDirection = FlexDirection.Row, FlexWrap = FlexWrap.Wrap, Gap = 4,
            Children = stylesheetNames.Select(style => BonBonCommand(style, () => ChooseStylesheet(style),
                string.Equals(style, currentStylesheet, StringComparison.OrdinalIgnoreCase))).ToList()
        }],
        BonBonPanel.Bookmarks => BookmarkEditor(),
        BonBonPanel.History =>
        [new Container
        {
            FlexDirection = FlexDirection.Row, FlexWrap = FlexWrap.Wrap, Gap = 4,
            Children = [BonBonCommand("Home", GoHome, disabled: Loading),
                BonBonCommand("Back", Back, disabled: Loading || info?.CanGoBack != true),
                BonBonCommand("Forward", Forward, disabled: Loading || info?.CanGoForward != true)]
        }, PageList(history, "History", "Pages you visit in BonBon mode appear here.")],
        BonBonPanel.Find =>
        [new Container
        {
            FlexDirection = FlexDirection.Row, AlignItems = AlignItems.Center, Gap = 4,
            Children =
            [
                new TextField
                {
                    Handle = findField,
                    Value = findText,
                    Placeholder = "Find text…",
                    AccessibilityName = "Find in page",
                    InputOptions = new TextInputOptions(InputPurpose.Search, EnterAction.Search),
                    Style = new Style { FlexGrow = 1, MinWidth = 0 },
                    OnChange = (Action<string>)(value =>
                    {
                        findText = value;
                        findStatus = "";
                        findIndex = -1;
                    }),
                    OnSubmit = (Action<string>)(_ => FindMatch(1))
                }.Build(),
                new Text { Content = findStatus, Class = "browser-help", Accessibility = new Accessibility
                    { Role = AccessibilityRole.Status, Live = AccessibilityLive.Polite } },
                Button("↑", "Previous match", () => FindMatch(-1), string.IsNullOrWhiteSpace(findText)),
                Button("↓", "Next match", () => FindMatch(1), string.IsNullOrWhiteSpace(findText))
            ]
        }],
        BonBonPanel.Context when document is not null =>
        [.. selectedLink is { } link ? new[]
        {
            BonBonCommand("Open link in new tab", () => tabs?.Add(link.AbsoluteUri, markdown: true), disabled: tabs is null),
            BonBonCommand("Copy link address", () => _ = Host.Clipboard.WriteTextAsync(link.AbsoluteUri))
        } : [], BonBonCommand("View page source", () => OpenAddress(document.Url, true, source: true))],
        _ => []
    };

    private string PanelTitle() => bonBonPanel switch
    {
        BonBonPanel.Find => "Find in Page",
        BonBonPanel.Search => "Site Search",
        BonBonPanel.Context => "Page Actions",
        _ => bonBonPanel.ToString()
    };

    private Blob PageList(IReadOnlyList<ContentsLink> entries, string name, string empty)
    {
        if (entries.Count == 0)
            return new Text { Content = empty, Class = "browser-help" };

        var items = entries.Select((entry, index) => new ListViewItem(
            index.ToString(System.Globalization.CultureInfo.InvariantCulture), entry.Title)).ToArray();
        void Open(string id) => OpenBonBon(entries[int.Parse(id, System.Globalization.CultureInfo.InvariantCulture)].Url);
        return new ListView
        {
            Items = items, AccessibilityName = name, RowHeight = 34,
            Style = new Style { Height = Math.Min(Math.Clamp(Host.Size.Height * .27, 68, 136), 34 * entries.Count) },
            OnSelect = (Action<string>)Open, OnInvoke = (Action<string>)Open
        }.Build();
    }

    private void OpenFind()
    {
        if (info?.Url is null)
            return;
        bonBonPanel = BonBonPanel.Find;
        findField.SelectText(0, findText.Length);
        Rebuild();
    }

    private void OpenSiteSearch()
    {
        TogglePanel(BonBonPanel.Search);
        if (bonBonPanel == BonBonPanel.Search)
            siteSearchField.SelectText(0, siteSearch.Length);
    }

    private void ClosePanel()
    {
        bonBonPanel = BonBonPanel.None;
        viewport.Focus();
        Rebuild();
    }

    private bool BonBonShortcut(Key key, KeyModifiers modifiers)
    {
        if (key == Key.D && modifiers == KeyModifiers.Ctrl && info?.Url is not null)
            SaveBookmark();
        else if (key == Key.F && modifiers == KeyModifiers.Ctrl && info?.Url is not null)
            OpenFind();
        else if (bonBonPanel == BonBonPanel.Find && key == Key.Enter && modifiers == KeyModifiers.Shift)
            FindMatch(-1);
        else if (bonBonPanel != BonBonPanel.None && key == Key.Escape && !Loading)
            ClosePanel();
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
            var matches = AccessibilityNodes(root, query)
                .Select(node => (node.Bounds.X, node.Bounds.Y)).Distinct().OrderBy(point => point.Y).ToArray();
            var count = matches.Length;
            var match = count == 0 ? -1 : index < 0 ? direction > 0 ? 0 : count - 1
                : (index + direction + count) % count;
            if (match >= 0)
                await session.ScrollToAsync(0, Math.Max(0, matches[match].Y - 24), token);

            Post(() =>
            {
                if (query != findText.Trim() || bonBonPanel != BonBonPanel.Find)
                    return;
                findIndex = match;
                findStatus = match < 0 ? "No matches" : $"{match + 1} of {count}";
            });
        });
    }

    internal static async Task<Uri?> LinkAtAsync(PageSession session, BonBonTransport transport, Point point, CancellationToken token) =>
        (await LinkDetailsAtAsync(session, transport, point, token))?.Url;

    private static async Task<BookmarkDrag?> LinkDetailsAtAsync(PageSession session, BonBonTransport transport, Point point, CancellationToken token)
    {
        var state = await session.GetStateAsync(token);
        point = new Point(point.X + state.ScrollX, point.Y + state.ScrollY);
        var root = await session.GetAccessibilityTreeAsync(token);
        bool Contains(AxNode node) => point.X >= node.Bounds.X && point.Y >= node.Bounds.Y &&
            point.X <= node.Bounds.X + node.Bounds.Width && point.Y <= node.Bounds.Y + node.Bounds.Height;
        static double Area(AxNode node) => node.Bounds.Width * node.Bounds.Height;

        AxNode? link = null;
        AxNode? block = null;
        foreach (var node in AccessibilityNodes(root))
        {
            if (node.Role == AxRole.Link && Contains(node) && (link is null || Area(node) < Area(link)))
                link = node;
            else if (link is null && state.Cursor == PageCursor.Pointer &&
                node.Role is AxRole.Heading or AxRole.Paragraph or AxRole.ListItem &&
                Contains(node) && (block is null || Area(node) < Area(block)))
                block = node;
        }
        if (link is null && block is not null)
        {
            foreach (var node in AccessibilityNodes(block))
            {
                if (node.Role != AxRole.Link)
                    continue;
                if (link is not null)
                    return null; // Multiple links make the block ambiguous.
                link = node;
            }
        }
        var href = link?.Element?.GetAttribute("href");
        if (href is null || !Uri.TryCreate(state.Url, UriKind.Absolute, out var pageUrl) || !Uri.TryCreate(pageUrl, href, out var resolved))
            return null;
        var target = transport.ResolveLink(resolved.AbsoluteUri);
        return target is null ? null : new BookmarkDrag(target, string.IsNullOrWhiteSpace(link?.Name) ? target.AbsoluteUri : link.Name);
    }

    internal static IEnumerable<AxNode> AccessibilityNodes(AxNode root, string? query = null)
    {
        var pending = new Stack<AxNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (query is null)
                yield return node;
            else if (node.Role is AxRole.Heading or AxRole.Paragraph or AxRole.ListItem or AxRole.Link &&
                node.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                yield return node;
                continue; // A matching parent already includes its descendants' text.
            }

            var children = node.Children;
            for (var i = children.Count - 1; i >= 0; i--)
                pending.Push(children[i]);
        }
    }

    private void OpenBonBon(Uri? url)
    {
        if (url is null)
            return;
        bonBonPanel = BonBonPanel.None;
        OpenAddress(url, markdown: true);
    }

    private void TogglePanel(BonBonPanel panel)
    {
        bonBonPanel = bonBonPanel == panel ? BonBonPanel.None : panel;
        Rebuild();
    }

    private void SearchSite(string query)
    {
        if (info?.BonBon?.Search is { } search && !string.IsNullOrWhiteSpace(query))
            OpenBonBon(BonBonEditor.AddQuery(search, "q", query.Trim()));
    }

    private void UpdateBonBon(PageInfo next)
    {
        if (next.BonBon != info?.BonBon)
        {
            calendarDays.Clear();
            selectedDay = null;
            if (next.BonBon is { Contents: { } contents } current)
            {
                foreach (var entry in contents)
                {
                    if (entry.Date is not { } day)
                        continue;
                    calendarDays.TryAdd(day, entry.Url);
                    if (entry.Url == current.Url)
                        selectedDay = day;
                }
                if (calendarDays.Count > 0)
                    calendarMonth = selectedDay ?? calendarDays.Keys.Max();
            }
        }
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

    private void GoHome()
    {
        if (Loading) return;
        RunBackground(_ =>
        {
            try
            {
                var home = BonBonProfile.Shared.Settings().HomeAddress;
                Post(() =>
                {
                    if (!IsActive || Loading) return;
                    if (home is null)
                        ShowError("Set urlHomePage in config.json to a valid HTTP or HTTPS address.");
                    else
                    {
                        bonBonPanel = BonBonPanel.None;
                        Navigate(home.AbsoluteUri);
                    }
                });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { Post(() => ShowError($"Could not read the home page setting: {error.Message}")); }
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
                bonBonNavigationFailed = true;
                if (!editingAddress && action.Url is { } attempted)
                    address = attempted.AbsoluteUri;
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
        if (result.Count == 0 || result[0].LocalPath is not { } path)
            return;

        try { await page!.BonBon.SaveAsync(uri, path, token); }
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
            var selected = BonBonProfile.Shared.Settings().Stylesheet;
            Post(() =>
            {
                stylesheetNames = styles;
                currentStylesheet = selected;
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

    private enum BonBonPanel { None, Contents, Calendar, Search, Styles, Bookmarks, History, Find, Context, Appearance }
}
