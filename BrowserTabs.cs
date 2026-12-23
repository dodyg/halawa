using Goo;
using Goo.Widgets;

namespace Halawa;

internal sealed class BrowserTabs : Cell, IAsyncDisposable
{
    private readonly List<Tab> tabs = [];
    private readonly List<Task> closed = [];
    public Appearance Appearance { get; set; } = Appearance.Load(Appearance.SettingsPath);
    private Tab active;
    private Tab? tabToReveal;
    private int nextId;
    private NativeWindowWorkarounds? nativeWindowWorkarounds;

    public BrowserTabs(string? startupAddress)
    {
        active = Create(startupAddress, markdown: false);
        tabs.Add(active);
    }

    private Tab Create(string? address, bool markdown)
    {
        var tab = new Tab(++nextId, new BrowserWindow(address, this, markdown));
        tab.Handle.MetricsChanged += metrics =>
        {
            if (metrics.IsMounted && metrics.BorderBox.Width > 0 && ReferenceEquals(tabToReveal, tab))
                Post(RevealActiveTab);
        };
        return tab;
    }

    protected override void Mounted()
    {
        nativeWindowWorkarounds = NativeWindowWorkarounds.Install(Host.NativeHandle.Handle);
        Host.Input.PreviewKeyPressed += Shortcut;
    }

    protected override void Unmounting()
    {
        nativeWindowWorkarounds?.Dispose();
        Host.Input.PreviewKeyPressed -= Shortcut;
    }

    protected override Blob Build() => new Container
    {
        Width = Length.Percent(100),
        Height = Length.Percent(100),
        Children =
        [
            new Container
            {
                Key = "tabs",
                Class = "browser-tab-strip",
                FlexDirection = FlexDirection.Row,
                Accessibility = new Accessibility { Name = "Browser tabs" },
                Children =
                [
                    new Container
                    {
                        FlexDirection = FlexDirection.Row,
                        FlexGrow = 1,
                        MinWidth = 0,
                        Gap = 4,
                        OverflowX = Overflow.Scroll,
                        OverflowY = Overflow.Hidden,
                        ScrollbarX = Scrollbar.Default,
                        Accessibility = new Accessibility { Role = AccessibilityRole.TabList, Name = "Open tabs" },
                        Children = tabs.Select(TabButton).ToList()
                    },
                    TabAction("+", "New tab", () => Add(null, false))
                ]
            },
            .. tabs.Select(tab => (Blob)new Container
            {
                Key = $"tab-{tab.Id}",
                Display = ReferenceEquals(tab, active) ? Display.Flex : Display.None,
                FlexGrow = 1,
                MinHeight = 0,
                Children = [Cell.Mount<BrowserWindow>(() => tab.View, $"view-{tab.Id}")]
            })
        ]
    };

    private Blob TabButton(Tab tab)
    {
        var title = tab.View.TabTitle;
        var selected = ReferenceEquals(tab, active);
        var tabButton = (Button)TabAction(title, title, () => Activate(tab), isTab: true);
        tabButton.Accessibility = new Accessibility { Role = AccessibilityRole.Tab, Name = title, Selected = selected };
        tabButton.PointerDragAxis = LayoutAxis.Horizontal;
        tabButton.OnPointerDrag = gesture =>
        {
            if (gesture.Phase == GesturePhase.Changed)
                Reorder(tab, gesture.WindowPosition.X);
        };
        return new Container
        {
            Key = $"button-{tab.Id}",
            Handle = tab.Handle,
            Class = selected ? "browser-active-tab" : null,
            FlexDirection = FlexDirection.Row,
            FlexShrink = 0,
            Children =
            [
                tabButton,
                TabAction("×", $"Close {title}", () => Close(tab))
            ]
        };
    }

    private void Reorder(Tab tab, double x)
    {
        var from = tabs.IndexOf(tab);
        var to = tabs.FindIndex(candidate => x < candidate.Handle.BorderBox.X + candidate.Handle.BorderBox.Width / 2);
        if (to < 0)
            to = tabs.Count;
        if (from < to)
            to--;
        if (from < 0 || from == to)
            return;

        tabs.RemoveAt(from);
        tabs.Insert(to, tab);
        Rebuild();
    }

    private static Blob TabAction(string label, string name, Action action, bool isTab = false) => new ActionButton
    {
        Content = label,
        AccessibilityName = name,
        Variant = ButtonVariant.Ghost,
        Style = new Style
        {
            Width = isTab ? 148 : 34,
            MinHeight = Theme.Read()?.GetMetric("control-height", 32) ?? 32,
            Padding = isTab ? Edges.Horizontal(9) : Edges.Horizontal(0),
            FlexShrink = 0,
            JustifyContent = isTab ? JustifyContent.Start : JustifyContent.Center
        },
        OnClick = action
    }.Build();

    public bool IsActive(BrowserWindow view) => ReferenceEquals(active.View, view);

    public void Add(string? address, bool markdown)
    {
        var tab = Create(address, markdown);
        tabs.Add(tab);
        Activate(tab);
    }

    private void Activate(Tab tab)
    {
        if (ReferenceEquals(tab, active))
            return;
        var previous = active;
        active = tab;
        previous.View.ActivationChanged(false);
        tab.View.ActivationChanged(true);
        UpdateTitle(tab.View);
        QueueTabReveal();
    }

    private void Close(Tab tab)
    {
        var index = tabs.IndexOf(tab);
        tabs.RemoveAt(index);
        if (tabs.Count == 0)
            tabs.Add(Create(null, false));
        if (ReferenceEquals(tab, active))
            Activate(tabs[Math.Min(index, tabs.Count - 1)]);

        // Disposal awaits the worker. Goo cancels it as the removed tab unmounts.
        closed.RemoveAll(task => task.IsCompletedSuccessfully);
        closed.Add(tab.View.DisposeAsync().AsTask());
        Rebuild();
    }

    public void UpdateTitle(BrowserWindow view)
    {
        if (IsActive(view))
            Host.Title = view.TabTitle == "New tab" ? "Halawa" : $"{view.TabTitle} — Halawa";
        Rebuild();
    }

    private bool Shortcut(Key key, KeyModifiers modifiers)
    {
        if (key == Key.T && modifiers == KeyModifiers.Ctrl)
            Add(null, false);
        else if (key == Key.W && modifiers == KeyModifiers.Ctrl)
            Close(active);
        else if (key == Key.Tab && (modifiers == KeyModifiers.Ctrl || modifiers == (KeyModifiers.Ctrl | KeyModifiers.Shift)))
        {
            var offset = modifiers.HasShift ? -1 : 1;
            Activate(tabs[(tabs.IndexOf(active) + offset + tabs.Count) % tabs.Count]);
        }
        else if (modifiers == (KeyModifiers.Ctrl | KeyModifiers.Shift) && key is Key.PageUp or Key.PageDown)
        {
            var from = tabs.IndexOf(active);
            var to = Math.Clamp(from + (key == Key.PageUp ? -1 : 1), 0, tabs.Count - 1);
            (tabs[from], tabs[to]) = (tabs[to], tabs[from]);
            Rebuild();
            QueueTabReveal();
        }
        else
            return false;

        return true;
    }

    private void QueueTabReveal()
    {
        tabToReveal = active;
        After(TimeSpan.Zero, RevealActiveTab);
    }

    private void RevealActiveTab()
    {
        if (ReferenceEquals(tabToReveal, active) && active.Handle.BorderBox.Width > 0)
        {
            tabToReveal = null;
            active.Handle.ScrollIntoView();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var tab in tabs)
            await tab.View.DisposeAsync();
        await Task.WhenAll(closed);
    }

    private sealed record Tab(int Id, BrowserWindow View)
    {
        public ElementHandle Handle { get; } = new();
    }
}
