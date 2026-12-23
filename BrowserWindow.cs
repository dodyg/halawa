using Goo;
using Goo.Widgets;
using Starling.Common;
using Starling.Engine;

namespace Halawa;

internal sealed partial class BrowserWindow(string? startupAddress, BrowserTabs? tabs = null, bool markdown = false) : Cell, IAsyncDisposable
{
    private readonly ElementHandle addressField = new();
    private readonly ElementHandle viewport = new();
    private BrowserPage? page;
    private Task worker = Task.CompletedTask;
    private WindowTimer? frameTimer;
    private PageInfo? info;
    private string address = "";
    private string? error;
    private string? notice;
    private WindowTimer? noticeTimer;
    private WindowTimer? linkPreviewTimer;
    private string? linkPreview;
    private int linkPreviewVersion;
    private bool editingAddress;
    private CancellationTokenSource? navigation;
    private bool pointerOverPage;
    private bool hasRequestedPage;
    private bool focusPageOnCommit;
    private bool bonBonNavigationFailed;
    private bool IsActive => tabs?.IsActive(this) ?? true;
    public string TabTitle { get; private set; } = "New tab";

    protected override void Mounted()
    {
        page = new BrowserPage(next => Post(() => ApplyPageInfo(next)), message => Post(() => ShowError(message)),
            action => Post(() => ApplyBonBonAction(action)));
        Run(token => worker = page.RunAsync(token));
        Host.Input.PreviewKeyPressed += BrowserShortcut;
        Host.FocusChanged += WindowFocusChanged;
        RefreshBookmarks();
        Rebuild();
        BonBonMode = markdown;
        if (startupAddress is not null)
            Navigate(startupAddress);
        else if (IsActive)
            addressField.Focus();
    }

    protected override void Unmounting()
    {
        Host.Input.PreviewKeyPressed -= BrowserShortcut;
        Host.FocusChanged -= WindowFocusChanged;
        StopFrameTimer();
        ClearLinkPreview();
    }

    public void ActivationChanged(bool active)
    {
        if (page is null)
            return;
        if (active && seenBookmarkRevision != BonBonProfile.Shared.BookmarkRevision)
            RefreshBookmarks();
        if (!active)
        {
            ClearLinkPreview();
            StopFrameTimer();
            SetPageFocus(false);
        }
        else if (hasRequestedPage)
        {
            frameTimer ??= Every(TimeSpan.FromMilliseconds(33), Tick);
            if (!Loading && info?.BonBon is { } document && document.StyleRevision != BonBonProfile.Shared.StyleRevision)
                ReloadOrStop();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await worker.ConfigureAwait(false);
        page?.Image.Dispose();
        navigation?.Dispose();
    }

    private bool Loading => navigation is not null || info?.Loading == true;

    protected override Blob Build() => new Container
    {
        Width = Length.Percent(100),
        Height = Length.Percent(100),
        Class = "browser-surface",
        Children = [Toolbar(), .. BookmarkBar(), .. BonBonControls(), .. StatusContent(), new Container
        {
            FlexDirection = FlexDirection.Row,
            FlexGrow = 1,
            FlexBasis = 0,
            MinHeight = 0,
            OverflowY = Overflow.Hidden,
            Children = [Viewport(), .. CalendarBesidePage ? PanelContents(info?.BonBon) : []]
        }, AboutDialog()]
    };

    private IEnumerable<Blob> StatusContent()
    {
        if (error is not null)
            yield return ErrorBar(error);
        else if (notice is not null)
            yield return new Text
            {
                Key = "notice", Content = notice, Class = "browser-help",
                Accessibility = new Accessibility { Role = AccessibilityRole.Status, Live = AccessibilityLive.Polite }
            };
    }

    private void ShowNotice(string message)
    {
        notice = message;
        noticeTimer?.Dispose();
        noticeTimer = After(TimeSpan.FromSeconds(3), () => notice = null);
    }

    private Container Toolbar() => new()
    {
        Key = "toolbar",
        FlexDirection = FlexDirection.Row,
        AlignItems = AlignItems.Center,
        Class = "browser-toolbar",
        Accessibility = new Accessibility { Name = "Browser navigation", Busy = Loading },
        Children =
        [
            Button("←", "Back", Back, navigation is not null || info?.CanGoBack != true),
            Button("→", "Forward", Forward, navigation is not null || info?.CanGoForward != true),
            Button(Loading ? "×" : "↻", Loading ? "Stop loading" : "Reload", ReloadOrStop,
                !Loading && info?.Url is null),
            .. HasBookmarkBar ? new[] { PageDragHandle() } : [],
            new TextField
            {
                Handle = addressField,
                Value = address,
                Placeholder = "Enter a web address…",
                AccessibilityName = "Address",
                InputOptions = new TextInputOptions(InputPurpose.Url, EnterAction.Go),
                Style = new Style { FlexGrow = 1, MinWidth = 0 },
                OnChange = (Action<string>)EditAddress,
                OnSubmit = (Action<string>)Navigate
            }.Build(),
            Button("Go", "Go to address", () => Navigate(address), Loading || string.IsNullOrWhiteSpace(address), ButtonVariant.Primary),
            BonBonButton(),
            BookmarksMenu(),
            BrowserMenu()
        ]
    };

    private static Blob Button(string text, string name, Action action, bool disabled = false,
        ButtonVariant variant = ButtonVariant.Ghost) => new ActionButton
    {
        Content = text,
        AccessibilityName = name,
        Variant = variant,
        Disabled = disabled,
        OnClick = action,
        Style = new Style
        {
            Width = variant == ButtonVariant.Primary ? 48 : 36,
            FlexShrink = 0,
            Padding = 0,
            JustifyContent = JustifyContent.Center,
            AlignItems = AlignItems.Center
        }
    }.Build();

    private Container ErrorBar(string message) => new()
    {
        Key = "error",
        Class = "browser-error",
        FlexDirection = FlexDirection.Row,
        AlignItems = AlignItems.Center,
        Children =
        [
            new Text
            {
                Content = message,
                Class = "browser-error-text",
                FlexGrow = 1,
                MinWidth = 0,
                TextMaxLines = 3,
                TextTrimming = TextTrimming.Ellipsis,
                Accessibility = new Accessibility { Role = AccessibilityRole.Alert, Live = AccessibilityLive.Polite }
            },
            Button("×", "Dismiss message", () => error = null)
        ]
    };

    private Container Viewport() => new()
    {
        Key = "viewport",
        Handle = viewport,
        FlexGrow = 1,
        MinWidth = 0,
        FlexBasis = 0,
        MinHeight = 0,
        Focusable = true,
        TabStop = info?.Url is not null,
        AccessibilityName = "Web page",
        Class = "browser-surface",
        Cursor = pointerOverPage ? WebCursor(info?.Cursor) : Cursor.Default,
        DragSource = HasBookmarkBar && (hoveredLink is not null || draggedLink is not null) ? new DragSource(_ =>
        {
            var item = draggedLink ?? hoveredLink;
            return item is null ? null! : new DragData(item, DragEffect.Copy);
        }, _ => Post(() => { draggedLink = null; Rebuild(); })) : null,
        OnFocus = (Action<FocusEvent>)(_ => SetPageFocus(Host.IsFocused)),
        OnBlur = (Action<FocusEvent>)(_ => SetPageFocus(false)),
        OnPointerEnter = _ => SetPointerOverPage(true),
        OnPointerLeave = _ => SetPointerOverPage(false),
        OnPointerMove = e =>
        {
            if (CanInteract)
            {
                page!.Move(e.Position);
                ScheduleLinkPreview(e.Position);
            }
        },
        OnPointerDown = (Action<PointerEvent>)PointerDown,
        OnPointerUp = (Action<PointerEvent>)PointerUp,
        OnPointerCancel = (Action<PointerEvent>)(_ =>
        {
            if (info?.Url is not null)
                page!.Send((session, token) => session.CancelPointerAsync(token));
        }),
        OnWheel = Wheel,
        OnKeyDown = PageKey,
        Ime = new TextIme { OnInput = text =>
        {
            if (CanInteract)
                page!.Send(async (session, token) =>
                {
                    try { await session.TypeTextAsync(text, token); }
                    // Starling delivers the key events even when the page has no focused text field.
                    catch (NoTextControlFocusedException) { }
                });
        } },
        Children = info?.Url is null ? [StartPage()] :
        [new Goo.Image { Source = page!.Image, Fit = ContentFit.Fill, Width = Length.Percent(100), Height = Length.Percent(100) },
            .. linkPreview is null ? [] : new[] { new Container
            {
                Key = "link-preview", Position = PositionType.Absolute, Left = 0, Bottom = 0, MaxWidth = Length.Percent(80),
                HitTestSelf = false, Class = "browser-link-preview", ZIndex = 1,
                Children = [new Text { Content = linkPreview, Class = "browser-link-preview-text", TextMaxLines = 1,
                    TextTrimming = TextTrimming.Ellipsis }]
            } }]
    };

    private Container StartPage() => new()
    {
        Width = Length.Percent(100),
        Height = Length.Percent(100),
        JustifyContent = JustifyContent.Center,
        AlignItems = AlignItems.Center,
        Class = "browser-start",
        Children =
        [
            new Text { Content = "Halawa", Class = "browser-start-title", TextAlign = TextAlign.Center },
            new Text
            {
                Content = Loading ? "Loading…" : "Enter a web address or press Ctrl+L.",
                Class = "browser-start-caption",
                TextAlign = TextAlign.Center,
                Accessibility = new Accessibility { Role = AccessibilityRole.Status, Live = AccessibilityLive.Polite }
            }
        ]
    };

    private void Tick()
    {
        SkipRebuild();
        if (seenBookmarkRevision != BonBonProfile.Shared.BookmarkRevision)
        {
            RefreshBookmarks();
            Rebuild();
        }
        UpdateViewport();
    }

    private void UpdateViewport()
    {
        var bounds = viewport.BorderBox;
        if (bounds.Width >= 1 && bounds.Height >= 1)
            page!.Frame(new ViewportSize((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height)), Host.PixelScale);
    }

    private void StopFrameTimer()
    {
        frameTimer?.Dispose();
        frameTimer = null;
    }

    private void ApplyPageInfo(PageInfo next)
    {
        UpdateBonBon(next);
        if (next.Url is not null)
        {
            var changedAddress = next.Url != info?.Url;
            if (changedAddress)
            {
                ClearLinkPreview();
                error = null;
            }
            if (next.BonBon?.Warning is { } warning)
                error = warning;
            if (changedAddress && !editingAddress)
                address = next.Url;
        }

        info = next;
        var title = string.IsNullOrWhiteSpace(next.Title) ? next.Url ?? "New tab" : next.Title;
        if (TabTitle != title)
        {
            TabTitle = title;
            if (tabs is not null)
                tabs.UpdateTitle(this);
            else
                Host.Title = title == "New tab" ? "Halawa" : $"{title} — Halawa";
        }
    }

    private void EditAddress(string text)
    {
        address = text;
        editingAddress = true;
    }

    private void Navigate(string text)
    {
        if (Loading)
            return;
        var input = text.Trim();
        if (input.Length == 0)
            return;

        if (TryBonBonAddress(input))
            return;

        var candidate = input.Contains("://", StringComparison.Ordinal) ? input : $"https://{input}";
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var url) ||
            url.Scheme is not ("http" or "https") || url.Host.Length == 0 || url.UserInfo.Length != 0)
        {
            ShowError("Enter a web address such as https://example.com/.");
            addressField.Focus();
            return;
        }

        var markdown = BonBonMode || BonBonDocument.IsMarkdownExtension(Path.GetExtension(url.AbsolutePath.AsSpan()));
        OpenAddress(url, markdown);
    }

    private void OpenAddress(Uri url, bool markdown, bool source = false)
    {
        var target = markdown ? page!.BonBon.Open(url, source) : url.AbsoluteUri;
        if (RunNavigation((session, token) => session.NavigateAsync(target, token)))
        {
            address = url.AbsoluteUri;
            focusPageOnCommit = addressField.IsFocused;
        }
    }

    private void Back()
    {
        if (info?.CanGoBack == true)
            RunNavigation((session, token) => session.BackAsync(token));
    }

    private void Forward()
    {
        if (info?.CanGoForward == true)
            RunNavigation((session, token) => session.ForwardAsync(token));
    }

    private void ReloadOrStop()
    {
        if (Loading)
        {
            StopLoading();
            return;
        }
        if (info?.Url is not null)
        {
            var preserveScroll = info.BonBon is not null;
            RunNavigation(async (session, token) =>
            {
                var old = preserveScroll ? await session.GetStateAsync(token) : null;
                Result<PageState, RenderError> result;
                page!.BonBon.RevalidatePage = true;
                try { result = await session.ReloadAsync(token); }
                finally { page!.BonBon.RevalidatePage = false; }
                if (old is not null && result.IsOk && (old.ScrollX != 0 || old.ScrollY != 0))
                    await session.ScrollToAsync(old.ScrollX, old.ScrollY, token);
                return result;
            });
        }
    }

    private bool RunNavigation(Func<PageSession, CancellationToken, Task<Result<PageState, RenderError>>> navigate)
    {
        if (navigation is not null || page is null)
            return false;

        ClearLinkPreview();
        UpdateViewport();
        var request = new CancellationTokenSource();
        var accepted = page.Send(async (session, token) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, token);
            var loaded = false;
            string? committed = null;
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                var result = await navigate(session, linked.Token);
                result = await page.FollowMarkdownAsync(session, result, linked.Token);
                loaded = result.IsOk;
                if (loaded)
                    committed = page.BonBon.Address(result.Value.Url)?.AbsoluteUri;
                if (result.IsErr && !ExpectedBonBonResult(result.Error.Message))
                    Post(() => ShowError(result.Error.Message));
            }
            finally
            {
                Post(() =>
                {
                    navigation = null;
                    request.Dispose();
                    // Starling can return the previous page as a successful result for a 204.
                    if (loaded && committed is not null && !editingAddress && !bonBonNavigationFailed)
                        address = committed;
                    if (focusPageOnCommit && loaded && !bonBonNavigationFailed && IsActive && addressField.IsFocused && !editingAddress)
                        viewport.Focus();
                    focusPageOnCommit = false;
                    if (!loaded && info?.Url is null)
                        StopFrameTimer();
                });
            }
        });
        if (!accepted)
        {
            request.Dispose();
            return false;
        }

        error = null;
        notice = null;
        editingAddress = false;
        bonBonNavigationFailed = false;
        navigation = request;
        hasRequestedPage = true;
        if (IsActive)
            frameTimer ??= Every(TimeSpan.FromMilliseconds(33), Tick);
        Rebuild();
        return true;
    }

    private void StopLoading()
    {
        if (page?.Stop() != true)
            navigation?.Cancel();
    }

    private void ShowError(string message)
    {
        if (error == message)
            return;

        error = message;
        Rebuild();
    }

    private bool BrowserShortcut(Key key, KeyModifiers modifiers)
    {
        if (!IsActive)
            return false;

        if (BonBonShortcut(key, modifiers))
            return true;
        if (key == Key.H && modifiers == (KeyModifiers.Ctrl | KeyModifiers.Shift))
            GoHome();
        else if (key == Key.L && modifiers == KeyModifiers.Ctrl)
        {
            addressField.Focus();
            addressField.SelectText(0, address.Length);
        }
        else if (key == Key.F5 || (key == Key.R && modifiers == KeyModifiers.Ctrl))
            ReloadOrStop();
        else if (key == Key.Left && modifiers == KeyModifiers.Alt)
            Back();
        else if (key == Key.Right && modifiers == KeyModifiers.Alt)
            Forward();
        else if (key == Key.Escape && Loading)
            StopLoading();
        else if (key == Key.Escape && page?.Stop() == true)
            return true;
        else
            return false;

        return true;
    }

    private bool CanInteract => info?.Url is not null && navigation is null;

    private void SetPointerOverPage(bool value)
    {
        pointerOverPage = value;
        if (!value)
            ClearLinkPreview();
        Rebuild();
    }

    private void ClearLinkPreview()
    {
        linkPreviewVersion++;
        linkPreviewTimer?.Dispose();
        linkPreviewTimer = null;
        linkPreview = null;
        hoveredLink = null;
    }

    private void ScheduleLinkPreview(Point point)
    {
        var version = ++linkPreviewVersion;
        linkPreviewTimer?.Dispose();
        if (linkPreview is not null)
        {
            linkPreview = null;
            hoveredLink = null;
            Rebuild();
        }
        linkPreviewTimer = After(TimeSpan.FromMilliseconds(120), () =>
        {
            linkPreviewTimer = null;
            if (!pointerOverPage || !CanInteract || !IsActive || page is null)
                return;
            page.Send(async (session, token) =>
            {
                var target = await LinkDetailsAtAsync(session, page.BonBon, point, token);
                Post(() =>
                {
                    if (version != linkPreviewVersion || !pointerOverPage || !CanInteract || !IsActive)
                        return;
                    hoveredLink = target;
                    linkPreview = target?.Url.AbsoluteUri;
                    Rebuild();
                });
            });
        });
    }

    private void SetPageFocus(bool focused) => page?.Send((session, token) =>
        session.SetFocusAsync(focused ? PageFocus.Focused : PageFocus.Unfocused, token));

    private void WindowFocusChanged(bool focused) => SetPageFocus(focused && viewport.IsFocused);

    private void PointerDown(PointerEvent e)
    {
        if (!CanInteract || ToMouseButton(e.Button) is not { } button)
            return;

        draggedLink = button == MouseButton.Primary && HasBookmarkBar ? hoveredLink : null;
        ClearLinkPreview();
        Rebuild();
        if (draggedLink is null)
            e.Capture();
        viewport.Focus();
        var (point, modifiers) = (e.Position, e.Modifiers);
        var newTab = tabs is not null && info?.BonBon is not null && button == MouseButton.Primary && modifiers.HasCtrl;
        page!.Send((session, token) => session.MouseDownAsync(point.X, point.Y, button,
            modifiers.HasShift, modifiers.HasCtrl && !newTab, modifiers.HasAlt, modifiers.HasSuper, token));
    }

    private void PointerUp(PointerEvent e)
    {
        if (!CanInteract || ToMouseButton(e.Button) is not { } button)
            return;

        if (draggedLink is not null)
        {
            draggedLink = null;
            Rebuild();
        }
        var (point, modifiers) = (e.Position, e.Modifiers);
        var newTab = tabs is not null && info?.BonBon is not null && button == MouseButton.Primary && modifiers.HasCtrl;
        var context = info?.BonBon is not null && button == MouseButton.Secondary;
        page!.Send(async (session, token) =>
        {
            if (context)
            {
                await session.CancelPointerAsync(token);
                var target = await LinkAtAsync(session, page.BonBon, point, token);
                Post(() =>
                {
                    selectedLink = target;
                    bonBonPanel = BonBonPanel.Context;
                });
                return;
            }
            page.BonBon.FollowInNewTab = newTab;
            try
            {
                var result = await session.MouseUpAsync(point.X, point.Y, button,
                    modifiers.HasShift, modifiers.HasCtrl && !newTab, modifiers.HasAlt, modifiers.HasSuper, token);
                result = await page.FollowMarkdownAsync(session, result, token);
                if (result.IsErr && !ExpectedBonBonResult(result.Error.Message))
                    Post(() => ShowError(result.Error.Message));
            }
            finally { page.BonBon.FollowInNewTab = false; }
        });
    }

    private void Wheel(WheelEvent e)
    {
        if (!CanInteract)
            return;

        ClearLinkPreview();
        Rebuild();
        e.PreventDefault();
        var (point, delta) = (e.Position, e.Delta);
        var horizontal = e.Modifiers.HasShift && delta.X == 0;
        page!.Send((session, token) => session.ScrollAsync(point.X, point.Y,
            (horizontal ? -delta.Y : delta.X) * 80, horizontal ? 0 : -delta.Y * 80, token));
    }

    private bool PageKey(KeyEvent e)
    {
        if (!CanInteract || e.IsComposing)
            return false;

        if (linkPreview is not null)
        {
            ClearLinkPreview();
            Rebuild();
        }
        var modifiers = e.Modifiers;
        if (modifiers == KeyModifiers.Ctrl && e.Key is Key.C or Key.X or Key.V)
            return ClipboardKey(e.Key);

        var key = e.Key switch
        {
            Key.Left => "ArrowLeft",
            Key.Right => "ArrowRight",
            Key.Up => "ArrowUp",
            Key.Down => "ArrowDown",
            Key.KeypadEnter => "Enter",
            Key.Enter or Key.Tab or Key.Backspace or Key.Delete or Key.Escape or Key.Home or Key.End or
                Key.PageUp or Key.PageDown or Key.Insert or Key.F4 => e.Key.ToString(),
            Key.Space when modifiers.HasCtrl || modifiers.HasAlt || modifiers.HasShift => " ",
            >= Key.A and <= Key.Z when modifiers.HasCtrl || modifiers.HasAlt || modifiers.HasSuper =>
                modifiers.HasShift ? e.Key.ToString() : e.Key.ToString().ToLowerInvariant(),
            _ => null
        };
        return key is not null && page!.Send(async (session, token) =>
        {
            var state = await session.PressKeyAsync(key, modifiers.HasShift, modifiers.HasCtrl, modifiers.HasAlt, modifiers.HasSuper, token);
            await page.FollowMarkdownAsync(session, state, token);
        });
    }

    private bool ClipboardKey(Key key)
    {
        if (key == Key.V)
        {
            var readText = Host.Clipboard.ReadTextAsync();
            return page!.Send(async (session, token) =>
            {
                if (await readText is { } text)
                    session.Clipboard.WriteText(text);
                else
                    session.Clipboard.Write([]);

                await session.PressKeyAsync("v", ctrl: true, ct: token);
            });
        }

        var character = key == Key.C ? "c" : "x";
        return page!.Send(async (session, token) =>
        {
            var version = session.Clipboard.ChangeCount;
            await session.PressKeyAsync(character, ctrl: true, ct: token);
            if (version != session.Clipboard.ChangeCount && session.Clipboard.ReadText() is { } copied)
                Post(() => _ = Host.Clipboard.WriteTextAsync(copied));
        });
    }

    private static MouseButton? ToMouseButton(PointerButton button) => button switch
    {
        PointerButton.Primary => MouseButton.Primary,
        PointerButton.Middle => MouseButton.Auxiliary,
        PointerButton.Secondary => MouseButton.Secondary,
        _ => null
    };

    private static Cursor WebCursor(PageCursor? cursor) => cursor switch
    {
        PageCursor.Pointer => Cursor.Pointer,
        PageCursor.Text or PageCursor.VerticalText => Cursor.Text,
        PageCursor.Crosshair or PageCursor.Cell => Cursor.Crosshair,
        PageCursor.Move or PageCursor.AllScroll => Cursor.Move,
        PageCursor.NotAllowed or PageCursor.NoDrop => Cursor.NotAllowed,
        PageCursor.Wait => Cursor.Wait,
        PageCursor.Progress => Cursor.Progress,
        PageCursor.ColResize or PageCursor.EwResize => Cursor.ResizeHorizontal,
        PageCursor.RowResize or PageCursor.NsResize => Cursor.ResizeVertical,
        PageCursor.NwseResize => Cursor.ResizeNorthwestSoutheast,
        PageCursor.NeswResize => Cursor.ResizeNortheastSouthwest,
        PageCursor.NResize => Cursor.ResizeNorth,
        PageCursor.EResize => Cursor.ResizeEast,
        PageCursor.SResize => Cursor.ResizeSouth,
        PageCursor.WResize => Cursor.ResizeWest,
        PageCursor.NeResize => Cursor.ResizeNortheast,
        PageCursor.NwResize => Cursor.ResizeNorthwest,
        PageCursor.SeResize => Cursor.ResizeSoutheast,
        PageCursor.SwResize => Cursor.ResizeSouthwest,
        _ => Cursor.Default
    };
}
