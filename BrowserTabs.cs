using Goo;
using Goo.Widgets;

namespace Halawa;

internal sealed class BrowserTabs : Cell, IAsyncDisposable
{
    private readonly List<Tab> tabs = [];
    private readonly List<Task> closed = [];
    private Tab active;
    private int nextId;

    public BrowserTabs(string? startupAddress)
    {
        active = Create(startupAddress, markdown: false);
        tabs.Add(active);
    }

    private Tab Create(string? address, bool markdown) => new(++nextId, new BrowserWindow(address, this, markdown));

    protected override void Mounted() => Host.PreviewKeyPressed += Shortcut;
    protected override void Unmounting() => Host.PreviewKeyPressed -= Shortcut;

    protected override Blob Build() => new Container
    {
        Width = Length.Percent(100),
        Height = Length.Percent(100),
        Children =
        [
            new Container
            {
                Key = "tabs",
                Class = "browser-toolbar",
                FlexDirection = FlexDirection.Row,
                Padding = 4,
                Gap = 4,
                ScrollbarX = Scrollbar.Default,
                Children = [.. tabs.Select(TabButton), TabAction("+", "New tab", () => Add(null, false))]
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
        var shown = title.Length > 32 ? title[..31] + "…" : title;
        var tabButton = (Button)TabAction(shown, title, () => Activate(tab), ReferenceEquals(tab, active));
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
            FlexDirection = FlexDirection.Row,
            FlexShrink = 0,
            Children =
            [
                tabButton,
                TabAction("×", "Close tab", () => Close(tab))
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
        if (from == to)
            return;

        tabs.RemoveAt(from);
        tabs.Insert(to, tab);
        Rebuild();
    }

    private static Blob TabAction(string label, string name, Action action, bool selected = false) => new ActionButton
    {
        Content = label,
        AccessibilityName = name,
        Variant = selected ? ButtonVariant.Subtle : ButtonVariant.Ghost,
        Style = new Style { Padding = Edges.Horizontal(8), FlexShrink = 0 },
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
        else
            return false;

        return true;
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
