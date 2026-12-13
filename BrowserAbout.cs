using Goo;
using Goo.Widgets;

namespace Halawa;

internal sealed partial class BrowserWindow
{
    private bool aboutOpen;
    private readonly ElementHandle aboutClose = new();

    // Keep this list in sync with Halawa.csproj and bundled third-party assets.
    private static readonly (string Name, string Repository)[] OpenSourceProjects =
    [
        ("AngleSharp", "AngleSharp/AngleSharp"),
        ("Goo", "obselate/goo"),
        ("Goo Widgets", "obselate/goo-widgets"),
        ("highlight.js", "highlightjs/highlight.js"),
        ("Jint", "sebastienros/jint"),
        ("Markdig", "xoofx/markdig"),
        ("Starling", "voltern-org/starling"),
        ("YamlDotNet", "aaubry/YamlDotNet")
    ];

    private void OpenAbout()
    {
        aboutOpen = true;
        Rebuild();
    }

    private void CloseAbout()
    {
        aboutOpen = false;
        Rebuild();
    }

    private Blob AboutDialog() => new Dialog
    {
        Key = "about-halawa",
        Open = aboutOpen,
        Title = "About Halawa",
        Preset = DialogPreset.Custom,
        InitialFocus = aboutClose,
        OnOpenChange = (Action<bool>)(open => { if (!open) CloseAbout(); }),
        Style = new Style
        {
            Width = Math.Min(620, Math.Max(280, Host.Size.Width - 32)),
            MaxHeight = Math.Max(220, Host.Size.Height - 32)
        },
        Content = new Container
        {
            Gap = 4,
            Children =
            [
                new Text { Content = "Halawa is built with these open source projects. Select a project to visit its GitHub repository.", Class = "browser-help" },
                .. OpenSourceProjects.Select(project => new ActionButton
                {
                    Content = $"{project.Name}  ↗",
                    AccessibilityName = $"Open {project.Name} on GitHub",
                    Variant = ButtonVariant.Ghost,
                    OnClick = (Action)(() => OpenExternal(new Uri("https://github.com/" + project.Repository))),
                    Style = new Style { Width = Length.Percent(100), JustifyContent = JustifyContent.Start, FlexShrink = 0 }
                }.Build())
            ]
        },
        Footer = new Container
        {
            FlexDirection = FlexDirection.Row,
            JustifyContent = JustifyContent.End,
            Children = [new ActionButton
            {
                Handle = aboutClose, Content = "Close", Variant = ButtonVariant.Primary, OnClick = (Action)CloseAbout
            }.Build()]
        }
    }.Build();
}
