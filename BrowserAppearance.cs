using Goo;
using Goo.Widgets;

namespace Halawa;

internal sealed partial class BrowserWindow
{
    private IList<Blob> AppearancePanel()
    {
        var current = tabs!.Appearance;
        var dark = Theme.Read()?.FrameTheme == SystemTheme.Dark;
        return
        [
            ChoiceRow("Mode", new[] { ThemeMode.System, ThemeMode.Light, ThemeMode.Dark }.Select(mode =>
                Choice(mode.ToString(), current.Mode == mode, () => Apply(current with { Mode = mode })))),
            ChoiceRow("Palette", BrowserTheme.Presets.Select(preset =>
                Choice(preset.Name, current.Preset == preset, () => Apply(current with { Preset = preset }),
                    Color.Hex((dark ? preset.Dark : preset.Light).Accent))))
        ];

        void Apply(Appearance next)
        {
            if (next == tabs.Appearance)
                return;
            var previous = tabs.Appearance;
            tabs.Appearance = next;
            if (previous.Preset != next.Preset)
                Host.Theme = next.Preset.Create();
            if (previous.Mode != next.Mode)
                Host.ThemeMode = next.Mode;
            if (!next.Save(Appearance.SettingsPath))
                ShowNotice("Appearance changed for this session only. Could not save settings.");
            Rebuild();
        }
    }

    private static Container ChoiceRow(string label, IEnumerable<Blob> choices) => new()
    {
        FlexDirection = FlexDirection.Row, AlignItems = AlignItems.Center, Gap = 4,
        Children =
        [
            new Text { Content = label, Class = "browser-help", Width = 68 },
            new Container
            {
                FlexGrow = 1, FlexBasis = 0, MinWidth = 0, Gap = 4,
                FlexDirection = FlexDirection.Row, FlexWrap = FlexWrap.Wrap, Children = choices.ToList()
            }
        ]
    };

    private static Blob Choice(string label, bool selected, Action action, Color? swatch = null) => new ActionButton
    {
        Content = label, Pressed = selected, OnClick = action,
        Variant = selected ? ButtonVariant.Primary : ButtonVariant.Ghost,
        Leading = swatch is { } color ? new Container
        {
            Width = 12, Height = 12, BorderRadius = 6,
            BackgroundColor = selected ? Theme.Read()!.GetColor("on-accent", Color.White) : color
        } : null,
        Style = new Style { FlexShrink = 0, Padding = Edges.Horizontal(10) }
    }.Build();
}
